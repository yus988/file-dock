using System.Text;

namespace FileDock.Documents.Mail;

/// <summary>.eml と .msg で同じ扱いをするもの（ファイルの読み込み・文字コード・本文の長さ）。</summary>
internal static class MailCommon
{
    /// <summary>これより大きいファイルは読まない（全体をメモリに載せるため）。</summary>
    public const long MaxFileBytes = 128L * 1024 * 1024;

    public const int MaxBodyChars = 300_000; // 折り返す TextBox が引っかからない長さ
    public const int MaxAttachments = 500;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>ファイルを全部読んで閉じる。</summary>
    public static byte[] ReadFile(string path, CancellationToken cancellationToken)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        if (file.Length > MaxFileBytes) throw new DocumentReadException("メールが大きすぎるため表示しません");
        var bytes = new byte[file.Length];
        var offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = file.Read(bytes, offset, Math.Min(4 * 1024 * 1024, bytes.Length - offset));
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return bytes;
    }

    /// <summary>コード ページ番号の文字コード。知らなければ null。</summary>
    public static Encoding? FromCodePage(int codePage)
    {
        if (codePage <= 0 || codePage > 65535) return null;
        if (codePage == 65001) return Encoding.UTF8;
        if (CodePagesEncodingProvider.Instance.GetEncoding(codePage) is { } encoding) return encoding;
        return codePage is 20127 ? Encoding.ASCII : codePage is 28591 ? Encoding.Latin1 : null;
    }

    /// <summary>charset の名前の文字コード。知らなければ null。</summary>
    public static Encoding? FromCharset(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset)) return null;
        var name = charset.Trim().Trim('"').ToLowerInvariant();
        var star = name.IndexOf('*'); // RFC 2231 の言語の指定
        if (star >= 0) name = name[..star];
        switch (name)
        {
            case "utf-8" or "utf8": return Encoding.UTF8;
            // us-ascii と書いて 8 ビットを入れるメールがあるので、中身で判定させる
            case "us-ascii" or "ascii" or "unknown-8bit" or "x-unknown": return null;
            // Windows のメーラーは Shift_JIS と書いて機種依存文字（丸数字など）を入れるので CP932 で読む
            case "shift_jis" or "shift-jis" or "sjis" or "x-sjis" or "ms_kanji" or "windows-31j" or "cp932" or "ms932": return FromCodePage(932);
            case "iso-2022-jp" or "iso-2022-jp-ms" or "cp50220" or "cp50221": return FromCodePage(50220);
            case "euc-jp" or "x-euc-jp" or "eucjp-ms" or "cp51932": return FromCodePage(51932);
        }
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>charset の指定が無い・使えないときの判定: ISO-2022-JP の印 → UTF-8 として正しい → Shift_JIS。</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, Encoding? encoding)
    {
        if (encoding is not null) return encoding.GetString(bytes);
        if (bytes.IndexOf("\u001b$"u8) >= 0) return FromCodePage(50220)!.GetString(bytes);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return FromCodePage(932)!.GetString(bytes);
        }
    }

    /// <summary>改行を \n にそろえ、長すぎる本文を打ち切る。</summary>
    public static (string Body, bool Truncated) FinishBody(string body)
    {
        body = body.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", string.Empty).Trim('\n');
        if (body.Length <= MaxBodyChars) return (body, false);
        var length = char.IsHighSurrogate(body[MaxBodyChars - 1]) ? MaxBodyChars - 1 : MaxBodyChars;
        return (body[..length], true);
    }
}
