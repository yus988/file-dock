using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MiruDock.Documents.Mail;

namespace MiruDock.Documents.Conversion;

/// <summary>
/// 変換に渡す写しを作る。元のファイルは変換プログラムに触らせない（ロック・「最近使ったファイル」・一時ファイルを残さない）。
/// Office の新しい形式（zip）は、外部への参照（リンクした画像・テンプレート・OLE など）を写しの中で無効にする。
/// 見るだけのつもりで選んだファイルが、外のサーバーへ読みに行かないようにするため（ハイパーリンクは読みに行かないので残す）。
/// </summary>
internal static class SafeCopy
{
    private const int BufferSize = 1 << 20;
    public const string PasswordMessage = "パスワードで保護されているため表示できません";
    public const long MaxBytes = 512L * 1024 * 1024;
    private const long MaxLegacyBytes = 256L * 1024 * 1024;
    private const long MaxRelsBytes = 16L * 1024 * 1024;
    private static readonly byte[] OleHeader = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    // 実在しないローカルのパス（読めないリンクとして扱われる）
    private const string BlockedTarget = "file:///C:/__mirudock_blocked__";

    private static readonly HashSet<string> OoxmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".docm", ".dotx", ".dotm", ".pptx", ".pptm", ".ppsx", ".ppsm", ".potx", ".potm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb", ".vsdx",
    };

    /// <summary>path を folder の中へ「in + 拡張子」で写す。読めない・大きすぎる・パスワード付きは DocumentReadException。</summary>
    public static async Task<string> CreateAsync(string path, string folder, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var copy = Path.Combine(folder, "in" + extension);
        try
        {
            // File.Copy は「インターネットから入手した」の印ごと写す（Office が保護ビューにして変換できない）ので、中身だけ写す
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (source.Length > MaxBytes) throw new DocumentReadException("ファイルが大きすぎるため表示しません");
            if (source.Length == 0) throw new DocumentReadException("ファイルが空です");
            await using var target = new FileStream(copy, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
            await source.CopyToAsync(target, BufferSize, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを読み込めませんでした", ex);
        }
        await Task.Run(() =>
        {
            if (IsEncryptedLegacy(copy)) throw new DocumentReadException(PasswordMessage);
            if (!OoxmlExtensions.Contains(extension)) return;
            if (IsEncryptedOoxml(copy)) throw new DocumentReadException(PasswordMessage);
            BlockExternalReferences(copy, cancellationToken);
        }, cancellationToken);
        return copy;
    }

    /// <summary>暗号化した .docx などは zip ではなく、中に EncryptedPackage を持つ OLE の入れ物になる。</summary>
    internal static bool IsEncryptedOoxml(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[8];
        if (stream.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8 || !head.SequenceEqual(OleHeader)) return false;
        var name = Encoding.Unicode.GetBytes("EncryptedPackage");
        var buffer = new byte[BufferSize + name.Length];
        var kept = 0;
        while (true)
        {
            var read = stream.Read(buffer, kept, BufferSize);
            if (read == 0) return false;
            var length = kept + read;
            if (buffer.AsSpan(0, length).IndexOf(name) >= 0) return true;
            kept = Math.Min(name.Length - 1, length);
            buffer.AsSpan(length - kept, kept).CopyTo(buffer);
        }
    }

    /// <summary>
    /// 古い形式（.doc・.ppt）の暗号化。PowerPoint は、開くときにパスワードを渡せず、尋ねる窓を画面に出して待つので、渡す前に見分ける。
    /// （書き込みだけのパスワードを付けた .ppt も暗号化されるので、ここで断る。LibreOffice でも開けない。）.xls は、パスワードを渡して開けるので見ない。
    /// </summary>
    internal static bool IsEncryptedLegacy(string path)
    {
        try
        {
            using (var stream = File.OpenRead(path))
            {
                Span<byte> head = stackalloc byte[8];
                if (stream.Length > MaxLegacyBytes || stream.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8 || !head.SequenceEqual(OleHeader)) return false;
            }
            var compound = new CompoundFile(File.ReadAllBytes(path), CancellationToken.None);
            var streams = compound.Children(compound.Root);
            // PowerPoint: 「Current User」の印（MS-PPT 2.3.2 の headerToken）が、暗号化したものだけ違う
            if (streams.TryGetValue("Current User", out var user))
            {
                var data = compound.Read(user, 16, CancellationToken.None);
                return data.Length >= 16 && BitConverter.ToUInt32(data, 12) == 0xF3D1C4DF;
            }
            // Word: 文書の見出し（MS-DOC 2.5.1 の FibBase）の fEncrypted
            if (streams.TryGetValue("WordDocument", out var word))
            {
                var data = compound.Read(word, 12, CancellationToken.None);
                return data.Length >= 12 && (BitConverter.ToUInt16(data, 10) & 0x0100) != 0;
            }
            return false;
        }
        catch (DocumentReadException)
        {
            // 壊れている: 変換プログラムに任せる
            return false;
        }
    }

    /// <summary>zip の中の .rels で、外部（TargetMode="External"）への参照を無効な行き先に置き換える。置き換えた数を返す。</summary>
    internal static int BlockExternalReferences(string path, CancellationToken cancellationToken = default)
    {
        var replaced = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        var count = 0;
        try
        {
            using (var zip = ZipFile.OpenRead(path))
            {
                foreach (var entry in zip.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.Length > MaxRelsBytes) throw new DocumentReadException("ファイルが壊れているため表示できません");
                    using var stream = entry.Open();
                    using var reader = XmlReader.Create(stream, new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxRelsBytes,
                    });
                    var document = XDocument.Load(reader);
                    var changed = 0;
                    foreach (var relation in document.Descendants().Where(e => e.Name.LocalName == "Relationship"))
                    {
                        if (!string.Equals((string?)relation.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) continue;
                        if (((string?)relation.Attribute("Type"))?.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase) == true) continue;
                        relation.SetAttributeValue("Target", BlockedTarget);
                        changed++;
                    }
                    if (changed == 0) continue;
                    replaced[entry.FullName] = document;
                    count += changed;
                }
            }
            if (replaced.Count == 0) return 0;
            using var update = ZipFile.Open(path, ZipArchiveMode.Update);
            foreach (var (name, document) in replaced)
            {
                // 同じ名前のエントリが重なっていることもある（どれが読まれるか分からないので全部消す）
                foreach (var old in update.Entries.Where(e => e.FullName == name).ToList()) old.Delete();
                using var stream = update.CreateEntry(name).Open();
                document.Save(stream);
            }
            return count;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException)
        {
            throw new DocumentReadException("ファイルが壊れているか、対応していない形式です", ex);
        }
    }
}
