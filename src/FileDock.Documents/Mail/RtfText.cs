using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FileDock.Documents.Mail;

/// <summary>.msg の本文が RTF だけのとき: 圧縮 RTF（MS-OXRTFCP）を戻し、文字だけを取り出す。</summary>
internal static class RtfText
{
    private const int MaxRtfBytes = 8 * 1024 * 1024;

    internal const string Prebuffer =
        "{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx";

    /// <summary>圧縮 RTF を戻す。形式が違えば null。</summary>
    public static byte[]? Decompress(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        if (data.Length < 16) return null;
        var rawSize = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]), MaxRtfBytes);
        var type = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        var input = data[16..];
        if (type == 0x414C454D) return input[..Math.Min(rawSize, input.Length)].ToArray(); // "MELA" 無圧縮
        if (type != 0x75465A4C) return null; // "LZFu"

        var window = new byte[4096];
        var write = Encoding.Latin1.GetBytes(Prebuffer, window);
        var output = new MemoryStream();
        var i = 0;
        while (i < input.Length && output.Length < MaxRtfBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var control = input[i++];
            for (var bit = 0; bit < 8 && i < input.Length; bit++)
            {
                if ((control & (1 << bit)) == 0)
                {
                    Put(input[i++]);
                    continue;
                }
                if (i + 1 >= input.Length) return output.ToArray();
                var reference = (input[i] << 8) | input[i + 1];
                i += 2;
                var offset = reference >> 4;
                if (offset == write) return output.ToArray();
                var length = (reference & 0x0F) + 2;
                for (var k = 0; k < length; k++) Put(window[(offset + k) & 4095]);
            }
        }
        return output.ToArray();

        void Put(byte b)
        {
            output.WriteByte(b);
            window[write] = b;
            write = (write + 1) & 4095;
        }
    }

    // 本文ではない入れ子（文字表・画像など）
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer", "listtable", "listoverridetable", "themedata", "datastore",
    };

    private struct State
    {
        public bool Skip;
        public bool Html; // \htmlrtf の中（HTML から作った RTF の、HTML 側にしか無い飾り）
        public bool FontTable;
        public int Font;
        public int UnicodeSkip;
    }

    public static string ToText(ReadOnlySpan<byte> rtf, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var bytes = new List<byte>(); // 同じ文字コードの続き（2 バイト文字を分けないため）
        var fonts = new Dictionary<int, Encoding>();
        var ansi = MailCommon.FromCodePage(1252)!;
        var stack = new Stack<State>();
        var state = new State { UnicodeSkip = 1 };
        var skipCharacters = 0;
        var i = 0;
        var steps = 0;
        while (i < rtf.Length && text.Length <= MailCommon.MaxBodyChars)
        {
            if ((++steps & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var c = rtf[i++];
            if (c == '{')
            {
                Flush();
                if (stack.Count > 256) break;
                stack.Push(state);
            }
            else if (c == '}')
            {
                Flush();
                if (stack.Count > 0) state = stack.Pop();
                skipCharacters = 0;
            }
            else if (c is (byte)'\r' or (byte)'\n')
            {
            }
            else if (c != '\\') Character(c);
            else if (i < rtf.Length)
            {
                c = rtf[i++];
                if (c is (byte)'\\' or (byte)'{' or (byte)'}') Character(c);
                else if (c == '\'' && i + 1 < rtf.Length)
                {
                    if (byte.TryParse(Encoding.Latin1.GetString(rtf.Slice(i, 2)), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                        Character(value);
                    i += 2;
                }
                else if (c == '*') state.Skip = true;
                else if (c == '~') Append(" ");
                else if (c is (byte)'\r' or (byte)'\n') Append("\n");
                else if (char.IsAsciiLetter((char)c)) Word(rtf);
            }
        }
        Flush();
        return text.ToString();

        void Word(ReadOnlySpan<byte> data)
        {
            var start = i - 1;
            while (i < data.Length && char.IsAsciiLetter((char)data[i]) && i - start < 32) i++;
            var word = Encoding.Latin1.GetString(data[start..i]);
            var numberStart = i;
            if (i < data.Length && data[i] == '-') i++;
            while (i < data.Length && char.IsAsciiDigit((char)data[i]) && i - numberStart < 10) i++;
            var hasNumber = int.TryParse(Encoding.Latin1.GetString(data[numberStart..i]), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number);
            if (i < data.Length && data[i] == ' ') i++;

            switch (word)
            {
                case "bin" when hasNumber && number > 0:
                    i = (int)Math.Min(data.Length, (long)i + number);
                    break;
                case "ansicpg" when hasNumber: ansi = MailCommon.FromCodePage(number) ?? ansi; break;
                case "fonttbl": state.FontTable = true; state.Skip = true; break;
                case "f" when hasNumber: Flush(); state.Font = number; break;
                case "fcharset" when state.FontTable && hasNumber:
                    var codePage = number switch
                    {
                        128 => 932, 129 => 949, 134 => 936, 136 => 950, 161 => 1253, 162 => 1254, 177 => 1255,
                        178 => 1256, 186 => 1257, 204 => 1251, 222 => 874, 238 => 1250, _ => 0,
                    };
                    if (codePage != 0 && fonts.Count < 1000 && MailCommon.FromCodePage(codePage) is { } encoding) fonts[state.Font] = encoding;
                    break;
                case "uc" when hasNumber: state.UnicodeSkip = Math.Clamp(number, 0, 8); break;
                case "u" when hasNumber:
                    Flush();
                    Append(((char)(ushort)number).ToString());
                    skipCharacters = state.UnicodeSkip;
                    break;
                case "htmlrtf": Flush(); state.Html = !hasNumber || number != 0; break;
                case "par" or "line" or "row" or "sect" or "page": Append("\n"); break;
                case "tab" or "cell": Append("\t"); break;
                case "emdash": Append("—"); break;
                case "endash": Append("–"); break;
                case "bullet": Append("・"); break;
                case "lquote": Append("‘"); break;
                case "rquote": Append("’"); break;
                case "ldblquote": Append("“"); break;
                case "rdblquote": Append("”"); break;
                default:
                    if (Skipped.Contains(word)) state.Skip = true;
                    break;
            }
        }

        void Character(byte b)
        {
            if (skipCharacters > 0)
            {
                skipCharacters--;
                return;
            }
            if (!state.Skip && !state.Html) bytes.Add(b);
        }

        void Append(string s)
        {
            Flush();
            if (!state.Skip && !state.Html) text.Append(s);
        }

        void Flush()
        {
            if (bytes.Count == 0) return;
            text.Append((fonts.GetValueOrDefault(state.Font) ?? ansi).GetString(bytes.ToArray()));
            bytes.Clear();
        }
    }
}
