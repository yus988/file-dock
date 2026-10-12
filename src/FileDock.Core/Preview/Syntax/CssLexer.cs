using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// CSS の字句解析。セレクター（"{" が続く所。@media の中の入れ子も）の名前・.class・#id = 型の色、宣言の「名前:」= キー（プロパティ）、
/// #fff・数値（単位・% 付き）= 数値、@media・!important = キーワード。
/// 状態: ビット 0 = コメントの中、ビット 1〜 = { } の深さ（行をまたいで引き継ぐ）。
/// </summary>
internal sealed class CssLexer : ISyntaxLexer
{
    private const int MaxDepth = 1000;

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var inComment = (state & 1) != 0;
        var depth = state >> 1;
        var i = 0;
        while (i < n)
        {
            if (inComment)
            {
                var idx = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (idx < 0)
                {
                    Add(spans, i, n, SyntaxClass.Comment);
                    return (depth << 1) | 1;
                }
                Add(spans, i, idx + 2, SyntaxClass.Comment);
                i = idx + 2;
                inComment = false;
                continue;
            }
            var c = line[i];
            if (StartsAt(line, i, "/*"))
            {
                Add(spans, i, i + 2, SyntaxClass.Comment);
                i += 2;
                inComment = true;
            }
            else if (c is '"' or '\'')
            {
                var k = i + 1;
                while (k < n && line[k] != c) k += line[k] == '\\' ? 2 : 1;
                var end = Math.Min(n, k + 1);
                Add(spans, i, end, SyntaxClass.String);
                i = end;
            }
            else if (c == '{')
            {
                depth = Math.Min(MaxDepth, depth + 1);
                i++;
            }
            else if (c == '}')
            {
                depth = Math.Max(0, depth - 1);
                i++;
            }
            else if (c == '@' && i + 1 < n && IsIdentStart(line[i + 1]))
            {
                var end = ScanIdent(line, i + 1);
                Add(spans, i, end, SyntaxClass.Keyword);
                i = end;
            }
            else if (c == '!' && StartsAtIgnoreCase(line, i + 1, "important"))
            {
                Add(spans, i, i + 10, SyntaxClass.Keyword);
                i += 10;
            }
            else if (c == '#' && !IsSelector(line, i, depth))
            {
                var end = i + 1;
                while (end < n && char.IsAsciiHexDigit(line[end])) end++;
                Add(spans, i, end, end > i + 1 ? SyntaxClass.Number : SyntaxClass.None);
                i = end > i + 1 ? end : i + 1;
            }
            else if ((c is '#' or '.') && i + 1 < n && IsCssIdentStart(line, i + 1) && IsSelector(line, i, depth))
            {
                var end = ScanIdent(line, i + 1);
                Add(spans, i, end, SyntaxClass.Type);
                i = end;
            }
            else if ((char.IsAsciiDigit(c) || ((c is '.' or '-' or '+') && i + 1 < n && char.IsAsciiDigit(line[i + 1]))) && (i == 0 || !IsCssIdentPart(line[i - 1])))
            {
                var end = ScanNumber(line, c is '-' or '+' ? i + 1 : i);
                if (end < n && line[end] == '%') end++;
                Add(spans, i, end, SyntaxClass.Number);
                i = end;
            }
            else if (IsCssIdentStart(line, i))
            {
                var end = ScanIdent(line, i);
                SyntaxClass cls;
                if (IsSelector(line, i, depth)) cls = SyntaxClass.Type;
                else cls = SkipSpaces(line, end) is var after && after < n && line[after] == ':' ? SyntaxClass.Key : SyntaxClass.None;
                Add(spans, i, end, cls);
                i = end;
            }
            else
            {
                i++;
            }
        }
        return (depth << 1) | (inComment ? 1 : 0);
    }

    /// <summary>
    /// セレクターの中か: { } の外か、この位置から先で ";" "}" より前に "{" がある（@media の中の規則・入れ子のセレクター &amp;:hover {）。
    /// </summary>
    private static bool IsSelector(string line, int i, int depth)
    {
        if (depth == 0) return true;
        var next = line.IndexOfAny(['{', ';', '}'], i);
        return next >= 0 && line[next] == '{';
    }

    private static bool IsCssIdentPart(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';

    private static bool IsCssIdentStart(string line, int i) =>
        IsIdentStart(line[i]) || (line[i] == '-' && i + 1 < line.Length && (IsIdentStart(line[i + 1]) || line[i + 1] == '-'));

    private static int ScanIdent(string line, int i)
    {
        while (i < line.Length && IsCssIdentPart(line[i])) i++;
        return i;
    }
}
