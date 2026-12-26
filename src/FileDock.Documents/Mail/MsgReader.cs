using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FileDock.Documents.Mail;

/// <summary>.msg（Outlook のメール。OLE の複合ファイル）の読み取り。性質の番号は MS-OXPROPS。</summary>
public static class MsgReader
{
    private const int MaxTextBytes = 8 * 1024 * 1024;

    public static MailMessage Read(string path, CancellationToken cancellationToken)
    {
        try
        {
            return Parse(MailCommon.ReadFile(path, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DocumentReadException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを開けません", ex);
        }
        catch (Exception ex)
        {
            throw new DocumentReadException("メールのファイルが壊れています", ex);
        }
    }

    internal static MailMessage Parse(byte[] bytes, CancellationToken cancellationToken)
    {
        var file = new CompoundFile(bytes, cancellationToken);
        var root = new Properties(file, file.Root, headerSize: 32, fallback: null, cancellationToken);
        if (root.Children.Keys.All(k => !k.StartsWith("__", StringComparison.Ordinal)))
            throw new DocumentReadException("Outlook のメールではありません");

        var to = new List<string>();
        var cc = new List<string>();
        var attachments = new List<MailAttachment>();
        foreach (var (name, entry) in root.Children.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (name.StartsWith("__recip_version1.0_", StringComparison.OrdinalIgnoreCase) && to.Count + cc.Count < 500)
            {
                var recipient = new Properties(file, entry, headerSize: 8, root, cancellationToken);
                var address = Address(recipient.Text(0x3001), recipient.Text(0x39FE) ?? recipient.Text(0x3003));
                var type = recipient.Fixed(0x0C15);
                if (address.Length == 0) continue;
                if (type is null or 1) to.Add(address);
                else if (type == 2) cc.Add(address);
            }
            else if (name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase) && attachments.Count < MailCommon.MaxAttachments)
            {
                var attachment = new Properties(file, entry, headerSize: 8, root, cancellationToken);
                var label = attachment.Text(0x3707) ?? attachment.Text(0x3704) ?? attachment.Text(0x3001);
                var size = attachment.Children.TryGetValue("__substg1.0_37010102", out var data) ? data.Size : -1;
                // 添付のメールは中身が入れ物なので、大きさは出さない
                attachments.Add(new MailAttachment(string.IsNullOrWhiteSpace(label) ? "名前のない添付" : label, size));
            }
        }

        var body = root.Text(0x1000);
        if (string.IsNullOrWhiteSpace(body))
        {
            body = null;
            if (root.Binary(0x1013) is { Length: > 0 } html)
                body = HtmlText.ToText(MailCommon.Decode(html, root.InternetEncoding), cancellationToken);
            else if (root.Text(0x1013) is { Length: > 0 } htmlText)
                body = HtmlText.ToText(htmlText, cancellationToken);
            if (string.IsNullOrWhiteSpace(body) && root.Binary(0x1009) is { Length: > 0 } compressed
                && RtfText.Decompress(compressed, cancellationToken) is { } rtf)
                body = RtfText.ToText(rtf, cancellationToken);
        }
        var (finished, truncated) = MailCommon.FinishBody(body ?? string.Empty);

        var from = Address(root.Text(0x0C1A) ?? root.Text(0x0042), root.Text(0x5D01) ?? Smtp(root.Text(0x0C1F)) ?? Smtp(root.Text(0x0065)));
        DateTimeOffset? date = root.Time(0x0039) ?? root.Time(0x0E06)
            ?? (root.Text(0x007D) is { } headers ? HeaderDate(headers) : null);

        return new MailMessage(
            Line(root.Text(0x0037)), from,
            to.Count > 0 ? string.Join(", ", to) : Line(root.Text(0x0E04)),
            cc.Count > 0 ? string.Join(", ", cc) : Line(root.Text(0x0E03)),
            date, finished, attachments, truncated);
    }

    private static string Line(string? text) => (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string? Smtp(string? address) => address?.Contains('@') == true ? address : null;

    private static string Address(string? name, string? address)
    {
        var n = Line(name).Trim('\'');
        var a = Line(address);
        // Exchange の内部の宛先（/O=... の形）は出さない
        if (!a.Contains('@')) a = string.Empty;
        if (n.Length == 0) return a;
        return a.Length == 0 || n.Equals(a, StringComparison.OrdinalIgnoreCase) ? n : $"{n} <{a}>";
    }

    private static DateTimeOffset? HeaderDate(string headers)
    {
        foreach (var line in headers.Split('\n'))
        {
            if (line.StartsWith("Date:", StringComparison.OrdinalIgnoreCase)) return EmlReader.ParseDate(line);
        }
        return null;
    }

    /// <summary>1 つの入れ物（メール・宛先・添付）の性質。</summary>
    private sealed class Properties
    {
        private readonly CompoundFile _file;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<int, long> _fixed = [];
        private readonly Encoding _ansi;

        public Dictionary<string, CompoundFile.Entry> Children { get; }

        /// <summary>HTML の本文の文字コード（PR_INTERNET_CPID）。</summary>
        public Encoding? InternetEncoding { get; }

        public Properties(CompoundFile file, CompoundFile.Entry storage, int headerSize, Properties? fallback, CancellationToken cancellationToken)
        {
            _file = file;
            _cancellationToken = cancellationToken;
            Children = file.Children(storage);
            if (Children.TryGetValue("__properties_version1.0", out var stream))
            {
                // 固定長の性質: 見出しの後に 16 バイトずつ（札 4・旗 4・値 8）
                var data = file.Read(stream, 64 * 1024, cancellationToken);
                for (var offset = headerSize; offset + 16 <= data.Length; offset += 16)
                {
                    var tag = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
                    _fixed[(int)(tag >> 16)] = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset + 8));
                }
            }
            var codePage = Fixed(0x3FFD) ?? Fixed(0x3FDE);
            _ansi = (codePage is { } cp ? MailCommon.FromCodePage((int)(cp & 0xFFFFFFFF)) : null)
                ?? fallback?._ansi ?? MailCommon.FromCodePage(CultureInfo.CurrentCulture.TextInfo.ANSICodePage) ?? Encoding.UTF8;
            InternetEncoding = Fixed(0x3FDE) is { } html ? MailCommon.FromCodePage((int)(html & 0xFFFFFFFF)) : null;
        }

        /// <summary>固定長の値（下位 4 バイト）。</summary>
        public int? Fixed(int id) => _fixed.TryGetValue(id, out var value) ? (int)value : null;

        public DateTimeOffset? Time(int id)
        {
            if (!_fixed.TryGetValue(id, out var value) || value <= 0 || value >= DateTime.MaxValue.ToFileTimeUtc()) return null;
            return new DateTimeOffset(DateTime.FromFileTimeUtc(value));
        }

        public string? Text(int id)
        {
            if (Stream(id, "001F") is { } unicode) return Encoding.Unicode.GetString(unicode).TrimEnd('\0');
            if (Stream(id, "001E") is { } ansi) return _ansi.GetString(ansi).TrimEnd('\0');
            return null;
        }

        public byte[]? Binary(int id) => Stream(id, "0102");

        private byte[]? Stream(int id, string type) =>
            Children.TryGetValue($"__substg1.0_{id:X4}{type}", out var entry) && entry.Type == 2
                ? _file.Read(entry, MaxTextBytes, _cancellationToken)
                : null;
    }
}
