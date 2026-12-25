using System.Globalization;
using System.Text;

namespace FileDock.Model3D.Drawing;

/// <summary>DXF の文字の書き方（%%c や MTEXT の書式の指定）を、そのまま読める文字にする。書式（太字・色・大きさの変更）は落とす。</summary>
internal static class DxfText
{
    /// <summary>1 行の文字（TEXT・ATTRIB）。</summary>
    public static string Plain(string s)
    {
        if (!s.Contains('%') && !s.Contains('\\') && !s.Contains('^')) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length;)
        {
            if (TryPercent(s, ref i, sb) || TryCaret(s, ref i, sb, multiline: false) || TryUnicode(s, ref i, sb)) continue;
            sb.Append(s[i++]);
        }
        return sb.ToString();
    }

    /// <summary>複数行の文字（MTEXT）。\P は改行。</summary>
    public static string Multiline(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length;)
        {
            if (TryPercent(s, ref i, sb) || TryCaret(s, ref i, sb, multiline: true) || TryUnicode(s, ref i, sb)) continue;
            var c = s[i++];
            if (c is '{' or '}') continue;
            if (c != '\\' || i >= s.Length)
            {
                sb.Append(c);
                continue;
            }
            c = s[i++];
            switch (c)
            {
                case 'P' or 'X' or 'N':
                    sb.Append('\n');
                    break;
                case '~':
                    sb.Append('\u00A0');
                    break;
                case '\\' or '{' or '}':
                    sb.Append(c);
                    break;
                case 'L' or 'l' or 'O' or 'o' or 'K' or 'k':
                    break;
                case 'S':
                {
                    // 分数・公差（\S上^下; \S上/下; \S上#下;）
                    var end = s.IndexOf(';', i);
                    if (end < 0) end = s.Length;
                    sb.Append(s.AsSpan(i, end - i).ToString().Replace("^ ", "/").Replace('^', '/').Replace('#', '/').TrimEnd('/'));
                    i = Math.Min(s.Length, end + 1);
                    break;
                }
                case 'f' or 'F' or 'H' or 'C' or 'c' or 'T' or 'Q' or 'W' or 'A' or 'p':
                {
                    // 書体・大きさ・色などの指定（; まで）
                    var end = s.IndexOf(';', i);
                    i = end < 0 ? s.Length : end + 1;
                    break;
                }
                default:
                    sb.Append(c);
                    break;
            }
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>段落の寄せの指定（\pqc; など。最初のもの）。無ければ null。</summary>
    public static TextHAlign? ParagraphAlign(string s)
    {
        for (var i = s.IndexOf("\\p", StringComparison.Ordinal); i >= 0; i = s.IndexOf("\\p", i + 2, StringComparison.Ordinal))
        {
            var end = s.IndexOf(';', i);
            if (end < 0) return null;
            var q = s.IndexOf('q', i, end - i);
            if (q < 0 || q + 1 >= end) continue;
            return s[q + 1] switch { 'c' => TextHAlign.Center, 'r' => TextHAlign.Right, _ => TextHAlign.Left };
        }
        return null;
    }

    private static bool TryPercent(string s, ref int i, StringBuilder sb)
    {
        if (s[i] != '%' || i + 2 >= s.Length || s[i + 1] != '%') return false;
        switch (char.ToLowerInvariant(s[i + 2]))
        {
            case 'c':
                sb.Append('Ø');
                break;
            case 'd':
                sb.Append('°');
                break;
            case 'p':
                sb.Append('±');
                break;
            case '%':
                sb.Append('%');
                break;
            case 'u' or 'o' or 'k':
                break;
            default:
                if (i + 4 < s.Length && int.TryParse(s.AsSpan(i + 2, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code) && code is >= 32 and < 256)
                {
                    sb.Append((char)code);
                    i += 5;
                    return true;
                }
                return false;
        }
        i += 3;
        return true;
    }

    private static bool TryCaret(string s, ref int i, StringBuilder sb, bool multiline)
    {
        if (s[i] != '^' || i + 1 >= s.Length) return false;
        switch (s[i + 1])
        {
            case 'I':
                sb.Append(' ');
                break;
            case 'J':
                sb.Append(multiline ? '\n' : ' ');
                break;
            case 'M':
                break;
            case ' ':
                sb.Append('^');
                break;
            default:
                return false;
        }
        i += 2;
        return true;
    }

    /// <summary>\U+3042（文字の番号）と \M+18365（1 = Shift_JIS のバイト列）。</summary>
    private static bool TryUnicode(string s, ref int i, StringBuilder sb)
    {
        if (s[i] != '\\' || i + 2 >= s.Length || s[i + 2] != '+') return false;
        if (s[i + 1] is 'U' or 'u' && i + 7 <= s.Length && Hex(s.AsSpan(i + 3, 4)) is { } code)
        {
            sb.Append((char)code);
            i += 7;
            return true;
        }
        if (s[i + 1] is 'M' or 'm' && i + 8 <= s.Length && s[i + 3] == '1' && Hex(s.AsSpan(i + 4, 4)) is { } bytes)
        {
            sb.Append(CodePagesEncodingProvider.Instance.GetEncoding(932)!.GetString([(byte)(bytes >> 8), (byte)bytes]));
            i += 8;
            return true;
        }
        return false;
    }

    private static int? Hex(ReadOnlySpan<char> s) => int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v) ? v : null;
}

/// <summary>AutoCAD の色番号（1〜255）。</summary>
internal static class AciPalette
{
    private static readonly int[] Basic = [0, 0xFF0000, 0xFFFF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0xFF00FF, 0, 0x808080, 0xC0C0C0];
    private static readonly double[] Values = [1, 0.65, 0.5, 0.3, 0.15];

    public static DrawingColor Get(int index)
    {
        if (index is <= 0 or 7 or > 255) return DrawingColor.Foreground;
        if (index < 10) return new DrawingColor(Basic[index]);
        if (index >= 250)
        {
            var g = (int)(51 + (index - 250) * 40.8);
            return new DrawingColor((g << 16) | (g << 8) | g);
        }
        // 10〜249: 10 ごとに色相が 15° 進む。1 の位の偶数で暗さ、奇数は白を混ぜた色
        var hue = (index / 10 - 1) * 15.0;
        var value = Values[index % 10 / 2] * 255;
        var low = index % 2 == 1 ? value / 2 : 0;
        int Channel(double offset)
        {
            var h = (hue + offset) % 360;
            var k = h < 60 ? h / 60 : h < 180 ? 1 : h < 240 ? (240 - h) / 60 : 0;
            return (int)(low + (value - low) * k);
        }
        return new DrawingColor((Channel(120) << 16) | (Channel(0) << 8) | Channel(240));
    }
}
