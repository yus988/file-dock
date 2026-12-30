using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MiruDock.Documents.Mail;

/// <summary>.eml（MIME）の読み取り。ヘッダー・本文の文字・添付の名前と大きさを取り出す。外への通信はしない。</summary>
public static partial class EmlReader
{
    private const int MaxDepth = 20;
    private const int MaxParts = 1000;
    private const int MaxHeaderLines = 5000;
    private const int MaxHeaderChars = 64 * 1024;

    private static readonly string[] KnownHeaders =
        ["from", "to", "subject", "date", "content-type", "mime-version", "received", "message-id", "return-path"];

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
            throw new DocumentReadException("メールを読めません（壊れているか、対応していない形式です）", ex);
        }
    }

    internal static MailMessage Parse(byte[] bytes, CancellationToken cancellationToken)
    {
        var data = new ReadOnlyMemory<byte>(bytes);
        if (data.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) data = data[3..];
        // mbox 形式の先頭の "From " の行は飛ばす
        if (data.Span.StartsWith("From "u8))
        {
            var newline = data.Span.IndexOf((byte)'\n');
            if (newline >= 0) data = data[(newline + 1)..];
        }

        var headers = ReadHeaders(data, out var body);
        if (!KnownHeaders.Any(headers.ContainsKey)) throw new DocumentReadException("メールの形式ではありません");

        var parts = new Parts();
        Walk(headers, body, 0, parts, cancellationToken);

        var text = string.Join("\n\n", parts.Plain).Trim();
        if (text.Length == 0 && parts.Html.Count > 0)
            text = HtmlText.ToText(string.Join("\n", parts.Html), cancellationToken);
        var (finished, truncated) = MailCommon.FinishBody(text);

        return new MailMessage(
            Header("subject"), Header("from"), Header("to"), Header("cc"),
            ParseDate(headers.GetValueOrDefault("date")), finished, parts.Attachments, truncated);

        string Header(string name) => headers.TryGetValue(name, out var value) ? DecodeHeader(value) : string.Empty;
    }

    private sealed class Parts
    {
        public readonly List<string> Plain = [];
        public readonly List<string> Html = [];
        public readonly List<MailAttachment> Attachments = [];
        public int Count;
        public long Chars;
    }

    // ---- ヘッダー ----

    /// <summary>
    /// 空行までのヘッダーを読み、折り返しをつなぐ。値はバイトをそのまま 1 文字にしたもの（Latin-1）で持ち、使う時に復号する。
    /// 同じ名前は最初のもの。
    /// </summary>
    private static Dictionary<string, string> ReadHeaders(ReadOnlyMemory<byte> data, out ReadOnlyMemory<byte> body)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var span = data.Span;
        var position = 0;
        string? name = null;
        var value = new StringBuilder();
        for (var lines = 0; position < span.Length && lines < MaxHeaderLines; lines++)
        {
            var newline = span[position..].IndexOf((byte)'\n');
            var length = newline < 0 ? span.Length - position : newline;
            var line = span.Slice(position, length);
            position += newline < 0 ? length : length + 1;
            if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
            if (line.Length == 0) break;

            if (line[0] is (byte)' ' or (byte)'\t')
            {
                if (name is not null && value.Length < MaxHeaderChars) value.Append(Encoding.Latin1.GetString(line[..Math.Min(line.Length, MaxHeaderChars - value.Length)]));
                continue;
            }
            Commit();
            var colon = line.IndexOf((byte)':');
            if (colon <= 0) continue;
            name = Encoding.Latin1.GetString(line[..colon]).Trim();
            value.Append(Encoding.Latin1.GetString(line[(colon + 1)..][..Math.Min(line.Length - colon - 1, MaxHeaderChars)]));
        }
        Commit();
        body = data[position..];
        return headers;

        void Commit()
        {
            if (name is not null) headers.TryAdd(name, value.ToString().Trim());
            name = null;
            value.Clear();
        }
    }

    [GeneratedRegex(@"=\?([^?\s]{1,64})\?([bBqQ])\?([^?]*)\?=", RegexOptions.CultureInvariant)]
    private static partial Regex EncodedWord();

    /// <summary>ヘッダーの値を文字にする（RFC 2047 と、そのまま書かれた 8 ビット・ISO-2022-JP）。</summary>
    internal static string DecodeHeader(string raw)
    {
        var result = new StringBuilder();
        var pending = new List<byte>();
        string? charset = null;
        var last = 0;
        foreach (Match match in EncodedWord().Matches(raw))
        {
            var between = raw[last..match.Index];
            last = match.Index + match.Length;
            // 続く符号化語の間の空白は捨てる
            var joined = charset is not null && string.IsNullOrWhiteSpace(between);
            var next = match.Groups[1].Value;
            // 同じ文字コードが続く間はバイトをつないでから復号する（文字の途中で分けるメーラーがある）
            if (!joined || !string.Equals(charset, next, StringComparison.OrdinalIgnoreCase)) FlushWords();
            if (!joined) result.Append(DecodeRaw(between));
            charset = next;
            var payload = match.Groups[3].Value;
            pending.AddRange(match.Groups[2].Value is "b" or "B"
                ? DecodeBase64(Encoding.Latin1.GetBytes(payload))
                : DecodeQuotedPrintable(Encoding.Latin1.GetBytes(payload), header: true));
        }
        FlushWords();
        result.Append(DecodeRaw(raw[last..]));
        return result.ToString().Replace("\r", string.Empty).Replace('\n', ' ').Replace('\t', ' ').Replace("\0", string.Empty).Trim();

        void FlushWords()
        {
            if (charset is null) return;
            result.Append(MailCommon.Decode(pending.ToArray(), MailCommon.FromCharset(charset)));
            pending.Clear();
            charset = null;
        }

        static string DecodeRaw(string text)
        {
            var plain = true;
            foreach (var c in text)
            {
                if (c >= 0x80 || c == 0x1B)
                {
                    plain = false;
                    break;
                }
            }
            return plain ? text : MailCommon.Decode(Encoding.Latin1.GetBytes(text), null);
        }
    }

    /// <summary>
    /// "text/plain; charset=utf-8" の形を、値とパラメーターに分ける。RFC 2231 の分割（name*0*）と文字コード付きの値も戻す。
    /// </summary>
    internal static (string Value, Dictionary<string, string> Parameters) ParseStructured(string raw)
    {
        var pieces = new List<string>();
        var piece = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (quoted && c == '\\' && i + 1 < raw.Length && raw[i + 1] is '"' or '\\')
            {
                piece.Append(raw[++i]);
                continue;
            }
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (c == ';' && !quoted)
            {
                pieces.Add(piece.ToString());
                piece.Clear();
                continue;
            }
            piece.Append(c);
        }
        pieces.Add(piece.ToString());

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sections = new SortedDictionary<(string Name, int Index), (string Text, bool Encoded)>();
        foreach (var item in pieces.Skip(1).Take(200))
        {
            var equals = item.IndexOf('=');
            if (equals <= 0) continue;
            var name = item[..equals].Trim().ToLowerInvariant();
            var text = item[(equals + 1)..].Trim();
            var star = name.IndexOf('*');
            if (star < 0)
            {
                parameters.TryAdd(name, DecodeHeader(text));
                continue;
            }
            var rest = name[(star + 1)..];
            var encoded = rest.Length == 0 || rest.EndsWith('*');
            rest = rest.TrimEnd('*');
            var index = 0;
            if (rest.Length > 0 && !int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out index)) continue;
            sections.TryAdd((name[..star], index), (text, encoded));
        }

        foreach (var group in sections.GroupBy(s => s.Key.Name))
        {
            var bytes = new List<byte>();
            string? charset = null;
            var first = true;
            foreach (var (_, (text, encoded)) in group)
            {
                var value = text;
                if (encoded && first)
                {
                    // charset'language'値
                    var a = value.IndexOf('\'');
                    var b = a < 0 ? -1 : value.IndexOf('\'', a + 1);
                    if (b >= 0)
                    {
                        charset = value[..a];
                        value = value[(b + 1)..];
                    }
                }
                first = false;
                if (encoded) bytes.AddRange(PercentDecode(value));
                else bytes.AddRange(Encoding.Latin1.GetBytes(value));
            }
            // RFC 2231 の形は、同じ名前のふつうの値より優先する
            parameters[group.Key] = MailCommon.Decode(bytes.ToArray(), MailCommon.FromCharset(charset));
        }
        return (pieces[0].Trim().ToLowerInvariant(), parameters);
    }

    private static IEnumerable<byte> PercentDecode(string text)
    {
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 2 < text.Length && Hex(text[i + 1]) >= 0 && Hex(text[i + 2]) >= 0)
            {
                bytes.Add((byte)(Hex(text[i + 1]) * 16 + Hex(text[i + 2])));
                i += 2;
            }
            else bytes.Add((byte)text[i]);
        }
        return bytes;
    }

    private static int Hex(int c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    // ---- 本体 ----

    private static void Walk(Dictionary<string, string> headers, ReadOnlyMemory<byte> body, int depth, Parts parts,
        CancellationToken cancellationToken, string defaultType = "text/plain")
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > MaxDepth || ++parts.Count > MaxParts) return;

        var (type, typeParameters) = ParseStructured(headers.GetValueOrDefault("content-type") ?? defaultType);
        if (type.Length == 0 || !type.Contains('/')) type = defaultType;
        var (disposition, dispositionParameters) = ParseStructured(headers.GetValueOrDefault("content-disposition") ?? string.Empty);

        if (type.StartsWith("multipart/", StringComparison.Ordinal) && typeParameters.TryGetValue("boundary", out var boundary) && boundary.Length > 0)
        {
            var childType = type == "multipart/digest" ? "message/rfc822" : "text/plain";
            foreach (var part in Split(body, boundary, cancellationToken))
            {
                var childHeaders = ReadHeaders(part, out var childBody);
                Walk(childHeaders, childBody, depth + 1, parts, cancellationToken, childType);
                if (parts.Count > MaxParts) break;
            }
            return;
        }

        var name = dispositionParameters.GetValueOrDefault("filename") ?? typeParameters.GetValueOrDefault("name");
        var encoding = (headers.GetValueOrDefault("content-transfer-encoding") ?? string.Empty).Trim().ToLowerInvariant();
        var isText = type is "text/plain" or "text/html";
        if (disposition != "attachment" && isText && (name is null || disposition == "inline"))
        {
            if (parts.Chars > MailCommon.MaxBodyChars * 4L) return;
            var bytes = Transfer(body.Span, encoding);
            var charset = typeParameters.GetValueOrDefault("charset");
            if (charset is null && type == "text/html") charset = SniffHtmlCharset(bytes);
            var text = MailCommon.Decode(bytes, MailCommon.FromCharset(charset));
            parts.Chars += text.Length;
            (type == "text/html" ? parts.Html : parts.Plain).Add(text);
            return;
        }

        if (parts.Attachments.Count >= MailCommon.MaxAttachments) return;
        if (type == "message/rfc822" && name is null)
        {
            var inner = ReadHeaders(body, out _);
            var subject = DecodeHeader(inner.GetValueOrDefault("subject") ?? string.Empty);
            name = (subject.Length == 0 ? "添付のメール" : subject) + ".eml";
        }
        name = name is null ? string.Empty : name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        parts.Attachments.Add(new MailAttachment(name.Length == 0 ? "名前のない添付" : name, DecodedLength(body.Span, encoding)));
    }

    /// <summary>boundary の行で区切った中身。閉じの行が無ければ最後まで。</summary>
    private static List<ReadOnlyMemory<byte>> Split(ReadOnlyMemory<byte> body, string boundary, CancellationToken cancellationToken)
    {
        var delimiter = Encoding.Latin1.GetBytes("--" + boundary);
        var result = new List<ReadOnlyMemory<byte>>();
        var span = body.Span;
        var position = 0;
        var partStart = -1;
        while (position < span.Length && result.Count <= MaxParts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = span[position..].IndexOf(delimiter);
            if (found < 0) break;
            var at = position + found;
            position = at + delimiter.Length;
            if (at > 0 && span[at - 1] != '\n') continue;

            var closing = span[position..].StartsWith("--"u8);
            var rest = position + (closing ? 2 : 0);
            while (rest < span.Length && span[rest] is (byte)' ' or (byte)'\t' or (byte)'\r') rest++;
            if (rest < span.Length && span[rest] != '\n') continue; // 長い別の boundary の一部

            if (partStart >= 0)
            {
                // 区切りの前の改行は区切りのもの
                var end = at;
                if (end > partStart && span[end - 1] == '\n') end--;
                if (end > partStart && span[end - 1] == '\r') end--;
                result.Add(body[partStart..end]);
            }
            if (closing) return result;
            partStart = Math.Min(span.Length, rest + 1);
            position = partStart;
        }
        if (partStart >= 0) result.Add(body[partStart..]);
        return result;
    }

    private static byte[] Transfer(ReadOnlySpan<byte> body, string encoding) => encoding switch
    {
        "base64" => DecodeBase64(body),
        "quoted-printable" => DecodeQuotedPrintable(body, header: false),
        _ => body.ToArray(),
    };

    private static long DecodedLength(ReadOnlySpan<byte> body, string encoding)
    {
        if (encoding == "quoted-printable") return DecodeQuotedPrintable(body, header: false).Length;
        if (encoding != "base64") return body.Length;
        long count = 0;
        foreach (var b in body)
        {
            if (Base64Value(b) >= 0) count++;
        }
        return count * 3 / 4;
    }

    private static int Base64Value(byte b) => b switch
    {
        >= (byte)'A' and <= (byte)'Z' => b - 'A',
        >= (byte)'a' and <= (byte)'z' => b - 'a' + 26,
        >= (byte)'0' and <= (byte)'9' => b - '0' + 52,
        (byte)'+' => 62,
        (byte)'/' => 63,
        _ => -1,
    };

    /// <summary>base64 の復号。改行や壊れた文字は飛ばし、足りない "=" は気にしない（Convert は 1 文字の崩れで全部失敗する）。</summary>
    internal static byte[] DecodeBase64(ReadOnlySpan<byte> text)
    {
        var result = new byte[text.Length / 4 * 3 + 3];
        var length = 0;
        var buffer = 0;
        var bits = 0;
        foreach (var b in text)
        {
            if (b == '=')
            {
                bits = 0;
                buffer = 0;
                continue;
            }
            var value = Base64Value(b);
            if (value < 0) continue;
            buffer = ((buffer << 6) | value) & 0xFFFFFF;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                result[length++] = (byte)(buffer >> bits);
            }
        }
        return result.AsSpan(0, length).ToArray();
    }

    internal static byte[] DecodeQuotedPrintable(ReadOnlySpan<byte> text, bool header)
    {
        var result = new byte[text.Length];
        var length = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var b = text[i];
            if (b == '=')
            {
                if (i + 2 < text.Length && Hex(text[i + 1]) >= 0 && Hex(text[i + 2]) >= 0)
                {
                    result[length++] = (byte)(Hex(text[i + 1]) * 16 + Hex(text[i + 2]));
                    i += 2;
                    continue;
                }
                // 行末の "=" は改行をつなぐ
                var j = i + 1;
                while (j < text.Length && text[j] is (byte)' ' or (byte)'\t' or (byte)'\r') j++;
                if (j >= text.Length || text[j] == '\n')
                {
                    i = j;
                    continue;
                }
            }
            result[length++] = header && b == '_' ? (byte)' ' : b;
        }
        return result.AsSpan(0, length).ToArray();
    }

    [GeneratedRegex(@"charset\s*=\s*[""']?([A-Za-z0-9_\-]{1,40})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlCharset();

    private static string? SniffHtmlCharset(byte[] bytes)
    {
        var match = HtmlCharset().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096)));
        return match.Success ? match.Groups[1].Value : null;
    }

    // ---- 日時 ----

    [GeneratedRegex(@"(\d{1,2})\s+([A-Za-z]{3})[A-Za-z]*\s+(\d{2,4})\s+(\d{1,2}):(\d{2})(?::(\d{2}))?\s*([+-]\d{4}|[A-Za-z]{1,5})?",
        RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();

    internal static DateTimeOffset? ParseDate(string? text)
    {
        if (text is null) return null;
        var match = DatePattern().Match(text);
        if (!match.Success) return null;
        var month = "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(match.Groups[2].Value.ToLowerInvariant(), StringComparison.Ordinal);
        if (month < 0 || month % 3 != 0) return null;
        var year = Number(3);
        if (match.Groups[3].Length == 2) year += year < 70 ? 2000 : 1900;
        else if (match.Groups[3].Length == 3) year += 1900;
        var zone = match.Groups[7].Value;
        var minutes = 0;
        if (zone.Length == 5 && zone[0] is '+' or '-')
        {
            var value = int.Parse(zone.AsSpan(1), CultureInfo.InvariantCulture);
            minutes = (value / 100 * 60 + value % 100) * (zone[0] == '-' ? -1 : 1);
        }
        else
        {
            minutes = 60 * zone.ToUpperInvariant() switch
            {
                "JST" => 9, "EDT" => -4, "EST" or "CDT" => -5, "CST" or "MDT" => -6, "MST" or "PDT" => -7, "PST" => -8, _ => 0,
            };
        }
        try
        {
            return new DateTimeOffset(year, month / 3 + 1, Number(1), Number(4), Number(5), Math.Min(Number(6), 59), TimeSpan.FromMinutes(minutes));
        }
        catch (ArgumentException)
        {
            return null;
        }

        int Number(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
    }
}
