namespace FileDock.Core.Preview.Syntax;

internal static class LexHelpers
{
    public static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';

    public static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    public static bool StartsAt(string line, int index, string token) =>
        index >= 0 && index + token.Length <= line.Length && string.CompareOrdinal(line, index, token, 0, token.Length) == 0;

    public static bool StartsAtIgnoreCase(string line, int index, string token) =>
        index >= 0 && index + token.Length <= line.Length && string.Compare(line, index, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0;

    public static void Add(List<SyntaxSpan> spans, int start, int end, SyntaxClass cls)
    {
        if (end > start && cls != SyntaxClass.None) spans.Add(new SyntaxSpan(start, end - start, cls));
    }

    public static int SkipSpaces(string line, int i)
    {
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        return i;
    }

    /// <summary>数値の終わり（0x・0b・小数・指数・後ろの単位や型の文字 1.0f 10px 100L も含める）。</summary>
    public static int ScanNumber(string line, int i)
    {
        var n = line.Length;
        var k = i;
        if (line[k] == '0' && k + 1 < n && line[k + 1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
        {
            k += 2;
            while (k < n && (char.IsAsciiHexDigit(line[k]) || line[k] == '_')) k++;
        }
        else
        {
            while (k < n && (char.IsAsciiDigit(line[k]) || line[k] == '_' || (line[k] == '.' && k + 1 < n && char.IsAsciiDigit(line[k + 1])))) k++;
            if (k + 1 < n && line[k] is 'e' or 'E')
            {
                var e = k + 1;
                if (line[e] is '+' or '-') e++;
                if (e < n && char.IsAsciiDigit(line[e]))
                {
                    k = e;
                    while (k < n && char.IsAsciiDigit(line[k])) k++;
                }
            }
        }
        while (k < n && char.IsAsciiLetter(line[k])) k++;
        return k;
    }

    /// <summary>s 全体が数値か（YAML・INI の値の判定）。</summary>
    public static bool IsNumber(string s)
    {
        if (s.Length == 0) return false;
        var start = s[0] is '+' or '-' ? 1 : 0;
        if (start >= s.Length || !(char.IsAsciiDigit(s[start]) || (s[start] == '.' && start + 1 < s.Length && char.IsAsciiDigit(s[start + 1])))) return false;
        if (ScanNumber(s, start) != s.Length) return false;
        // 後ろに単位の付いたもの（"10px"）は数値にしない。0x1F は数値
        return char.IsAsciiDigit(s[^1]) || (s.Length > start + 2 && s[start] == '0' && s[start + 1] is 'x' or 'X');
    }

    public static HashSet<string> Words(string words, bool ignoreCase = false) =>
        new(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
}
