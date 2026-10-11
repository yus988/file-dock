using System.Text;

namespace FileDock.Core.Preview;

/// <summary>テキストのプレビュー（先頭だけ）。Truncated = 上限で打ち切った。</summary>
public sealed record TextPreview(string Text, string EncodingName, bool Truncated);

/// <summary>
/// テキストの先頭を読んで文字コードを判定する（DESIGN 4.14）: BOM → UTF-8（厳密に検証）→ Shift_JIS（CP932）。
/// </summary>
public static class TextPreviewDecoder
{
    public const int DefaultMaxBytes = 64 * 1024;

    private static readonly Lazy<Encoding> ShiftJis = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    });

    /// <summary>
    /// ファイルの先頭 maxBytes を読んで復号する。他のアプリが書き込み中・削除予定でも読めるように共有して開く。
    /// </summary>
    public static TextPreview ReadFile(string path, int maxBytes = DefaultMaxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        // 1 バイト余分に読んで、続きがあるか（打ち切ったか）を知る。小さなファイルに上限いっぱいの領域を取らない
        var buffer = new byte[(int)Math.Min(maxBytes + 1L, Math.Max(0, stream.Length) + 1)];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        // 領域いっぱいまで読めた = 続きがある（読んでいる間に伸びたファイルも含む）
        var truncated = read == buffer.Length;
        return Decode(buffer.AsSpan(0, truncated ? read - 1 : read), truncated);
    }

    /// <summary>先頭のバイト列を復号する。truncated のときは末尾で切れた文字を捨てる。</summary>
    public static TextPreview Decode(ReadOnlySpan<byte> bytes, bool truncated)
    {
        if (DetectBom(bytes) is { } bom)
        {
            var body = bytes[bom.Preamble..];
            if (truncated) body = TrimIncompleteTail(body, bom.Name);
            return new TextPreview(bom.Encoding.GetString(body), bom.Name, truncated);
        }

        var utf8 = truncated ? TrimIncompleteUtf8(bytes) : bytes;
        if (TryDecodeUtf8(utf8, out var text)) return new TextPreview(text, "UTF-8", truncated);

        var sjis = ShiftJis.Value;
        var sjisBytes = truncated ? TrimIncompleteShiftJis(bytes) : bytes;
        return new TextPreview(sjis.GetString(sjisBytes), "Shift_JIS", truncated);
    }

    /// <summary>BOM の判定（UTF-8 / UTF-16 LE・BE / UTF-32 LE）。</summary>
    public static (Encoding Encoding, int Preamble, string Name)? DetectBom(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return (new UTF8Encoding(false), 3, "UTF-8 (BOM)");
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xFE && b[2] == 0 && b[3] == 0) return (new UTF32Encoding(false, false), 4, "UTF-32 LE");
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return (new UnicodeEncoding(false, false), 2, "UTF-16 LE");
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return (new UnicodeEncoding(true, false), 2, "UTF-16 BE");
        return null;
    }

    private static bool TryDecodeUtf8(ReadOnlySpan<byte> bytes, out string text)
    {
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    /// <summary>末尾で切れた UTF-8 の多バイト文字（最大 3 バイト）を落とす。</summary>
    internal static ReadOnlySpan<byte> TrimIncompleteUtf8(ReadOnlySpan<byte> bytes)
    {
        // 末尾から先頭バイトを探し、その文字に必要な長さが足りなければそこで切る
        for (var back = 1; back <= Math.Min(4, bytes.Length); back++)
        {
            var b = bytes[^back];
            if ((b & 0xC0) == 0x80) continue; // 継続バイト
            var need = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
            return need > back ? bytes[..^back] : bytes;
        }
        return bytes;
    }

    /// <summary>末尾が Shift_JIS の 2 バイト文字の 1 バイト目だけなら落とす。</summary>
    internal static ReadOnlySpan<byte> TrimIncompleteShiftJis(ReadOnlySpan<byte> bytes)
    {
        var i = 0;
        var lastStart = 0;
        while (i < bytes.Length)
        {
            lastStart = i;
            var b = bytes[i];
            i += (b is >= 0x81 and <= 0x9F or >= 0xE0 and <= 0xFC) ? 2 : 1;
        }
        return i > bytes.Length ? bytes[..lastStart] : bytes;
    }

    private static ReadOnlySpan<byte> TrimIncompleteTail(ReadOnlySpan<byte> bytes, string bomName) => bomName switch
    {
        "UTF-16 LE" => TrimUtf16(bytes, bigEndian: false),
        "UTF-16 BE" => TrimUtf16(bytes, bigEndian: true),
        "UTF-32 LE" => bytes[..(bytes.Length / 4 * 4)],
        _ => TrimIncompleteUtf8(bytes),
    };

    private static ReadOnlySpan<byte> TrimUtf16(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        bytes = bytes[..(bytes.Length / 2 * 2)];
        if (bytes.Length < 2) return bytes;
        // 末尾がサロゲートの前半なら落とす
        var last = bigEndian ? (bytes[^2] << 8) | bytes[^1] : (bytes[^1] << 8) | bytes[^2];
        return last is >= 0xD800 and <= 0xDBFF ? bytes[..^2] : bytes;
    }
}
