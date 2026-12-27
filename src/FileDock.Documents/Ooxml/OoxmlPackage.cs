using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace FileDock.Documents.Ooxml;

/// <summary>1 つのファイルで展開した大きさの記録（開き直しても続けて数えるので、入れ物とは別に持つ）。</summary>
internal sealed class ExtractionBudget(long maxEntryBytes, long maxTotalBytes)
{
    private readonly Dictionary<string, long> _used = new(StringComparer.OrdinalIgnoreCase);
    private long _total;

    public long MaxEntryBytes => maxEntryBytes;

    /// <summary>entry を先頭から read バイトまで展開した。上限を超えたら DocumentReadException。</summary>
    public void Report(string entry, long read)
    {
        if (read > maxEntryBytes) Fail();
        _used.TryGetValue(entry, out var before);
        if (read <= before) return;
        _used[entry] = read;
        _total += read - before;
        if (_total > maxTotalBytes) Fail();
    }

    private static void Fail() => throw new DocumentReadException("展開後の大きさが上限を超えるため表示できません");
}

/// <summary>OOXML（.xlsx・.docx・.pptx）の入れ物（zip）。部品の名前は「xl/workbook.xml」の形（先頭の / なし）。どのスレッドから使ってもよいが、同時には使わない。</summary>
internal sealed class OoxmlPackage : IDisposable
{
    // 木にして読む部品（書式・図の配置など）の大きさの上限
    private const long MaxTreeBytes = 64L * 1024 * 1024;

    private static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        // 制御文字の混ざったファイルでも読む（Excel 以外が書いたもの）
        CheckCharacters = false,
        CloseInput = true,
    };

    private readonly Stream _file;
    private readonly ZipArchive _zip;
    private readonly ExtractionBudget _budget;
    private readonly CancellationToken _cancellation;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public OoxmlPackage(string path, ExtractionBudget budget, CancellationToken cancellationToken) : this(OpenShared(path), budget, cancellationToken) { }

    /// <summary>stream は、この入れ物が閉じる。</summary>
    public OoxmlPackage(Stream stream, ExtractionBudget budget, CancellationToken cancellationToken)
    {
        _budget = budget;
        _cancellation = cancellationToken;
        _file = stream;
        try
        {
            Span<byte> head = stackalloc byte[8];
            var read = _file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            // パスワード付きの .xlsx は、暗号化した中身を古い Office の入れ物（OLE）に入れたもの
            if (read == 8 && head.SequenceEqual((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
                throw new DocumentReadException("パスワードで保護されているため表示できません");
            _file.Position = 0;
            _zip = new ZipArchive(_file, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in _zip.Entries) _entries.TryAdd(Normalize(entry.FullName), entry);
        }
        catch
        {
            _zip?.Dispose();
            _file.Dispose();
            throw;
        }
    }

    /// <summary>ほかのアプリが開いていても読む。開いている間の上書き・削除も妨げない。</summary>
    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);

    /// <summary>最初の部品（[Content_Types].xml ではなく、ルートの関係が officeDocument と言うもの）。</summary>
    public string? MainPart => Relations("").Values.FirstOrDefault(r => r.Type == "officeDocument").Part;

    public bool Has(string part) => _entries.ContainsKey(part);

    public Stream? Open(string part) => _entries.TryGetValue(part, out var entry) ? new LimitedStream(entry.Open(), part, _budget, _budget.MaxEntryBytes, _cancellation) : null;

    /// <summary>流し読み（大きな部品用）。</summary>
    public XmlReader? OpenXml(string part) => Open(part) is { } stream ? XmlReader.Create(stream, XmlSettings) : null;

    /// <summary>木にして読む（小さな部品用）。無ければ null。</summary>
    public XElement? LoadXml(string part)
    {
        if (!_entries.TryGetValue(part, out var entry)) return null;
        using var reader = XmlReader.Create(new LimitedStream(entry.Open(), part, _budget, MaxTreeBytes, _cancellation), XmlSettings);
        return XElement.Load(reader);
    }

    /// <summary>木にして読み、新旧の書き方の並び（mc:AlternateContent）を、読める方だけにする。</summary>
    public XElement? LoadMarkup(string? part)
    {
        if (part is null || LoadXml(part) is not { } root) return null;
        MarkupCompatibility.Resolve(root);
        return root;
    }

    public byte[]? ReadBytes(string part, long maxBytes)
    {
        if (!_entries.TryGetValue(part, out var entry) || entry.Length > maxBytes) return null;
        using var stream = new LimitedStream(entry.Open(), part, _budget, maxBytes, _cancellation);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>part が指す先の部品（id → 種類・部品の名前）。外部（TargetMode="External"）は読みに行かないので入れない。</summary>
    public Dictionary<string, (string Type, string Part)> Relations(string part)
    {
        var slash = part.LastIndexOf('/');
        var folder = slash < 0 ? "" : part[..(slash + 1)];
        var result = new Dictionary<string, (string, string)>();
        if (LoadXml(folder + "_rels/" + part[(slash + 1)..] + ".rels") is not { } root) return result;
        foreach (var relation in root.Elements())
        {
            if (string.Equals((string?)relation.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) continue;
            if ((string?)relation.Attribute("Id") is not { } id || (string?)relation.Attribute("Target") is not { } target) continue;
            var type = (string?)relation.Attribute("Type") ?? "";
            result.TryAdd(id, (type[(type.LastIndexOf('/') + 1)..], Normalize(target.StartsWith('/') ? target : folder + target)));
        }
        return result;
    }

    /// <summary>「xl/worksheets/../media/a.png」→「xl/media/a.png」。</summary>
    internal static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
        }
        return string.Join('/', parts);
    }

    public void Dispose()
    {
        _zip.Dispose();
        _file.Dispose();
    }

    /// <summary>展開した大きさを数え、上限と取り消しを見る（zip に書かれている大きさは信用しない）。</summary>
    private sealed class LimitedStream(Stream inner, string name, ExtractionBudget budget, long maxBytes, CancellationToken cancellation) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            cancellation.ThrowIfCancellationRequested();
            var n = inner.Read(buffer);
            _read += n;
            budget.Report(name, _read);
            if (_read > maxBytes) throw new DocumentReadException("展開後の大きさが上限を超えるため表示できません");
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>名前空間を見ずに要素・属性を引く（Strict と Transitional で名前空間が違うため）。</summary>
internal static class XmlNames
{
    public static XElement? Child(this XElement element, string name) => element.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    public static IEnumerable<XElement> Children(this XElement? element, string name) => element?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    public static string? Attr(this XElement? element, string name) => (string?)element?.Attribute(name);

    /// <summary>関係の番号（r:id など。属性の名前空間は問わない）。</summary>
    public static string? RelationId(this XElement element, string name) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == name && a.Name.NamespaceName.Length > 0)?.Value;

    public static bool IsTrue(string? value) => value is "1" or "true" or "on";
}
