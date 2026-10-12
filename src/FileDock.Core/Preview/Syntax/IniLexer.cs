using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// INI・TOML・.editorconfig の字句解析。; # = コメント、[セクション] = 型、「キー =」= キー、値の文字列・数値・true / false。
/// 状態: 0 = 通常、1 = TOML の """…""" の中、2 = '''…''' の中。
/// </summary>
internal sealed class IniLexer : ISyntaxLexer
{
    private static readonly HashSet<string> Constants = Words("true false yes no on off", ignoreCase: true);

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var i = 0;
        if (state is 1 or 2)
        {
            var close = state == 1 ? "\"\"\"" : "'''";
            var idx = line.IndexOf(close, StringComparison.Ordinal);
            if (idx < 0)
            {
                Add(spans, 0, n, SyntaxClass.String);
                return state;
            }
            Add(spans, 0, idx + 3, SyntaxClass.String);
            i = idx + 3;
            return Values(line, i, spans);
        }
        i = SkipSpaces(line, 0);
        if (i >= n) return 0;
        if (line[i] is ';' or '#')
        {
            Add(spans, i, n, SyntaxClass.Comment);
            return 0;
        }
        if (line[i] == '[')
        {
            var close = line.IndexOf(']', i);
            var end = close < 0 ? n : close + 1;
            if (close >= 0 && close + 1 < n && line[close + 1] == ']') end++;
            Add(spans, i, end, SyntaxClass.Type);
            var rest = SkipSpaces(line, end);
            if (rest < n && line[rest] is ';' or '#') Add(spans, rest, n, SyntaxClass.Comment);
            return 0;
        }
        var eq = line.IndexOf('=', i);
        if (eq < 0) return 0;
        var keyEnd = eq;
        while (keyEnd > i && char.IsWhiteSpace(line[keyEnd - 1])) keyEnd--;
        Add(spans, i, keyEnd, SyntaxClass.Key);
        return Values(line, eq + 1, spans);
    }

    private static int Values(string line, int i, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        while (i < n)
        {
            var c = line[i];
            if (char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '{' or '}' or '=')
            {
                i++;
                continue;
            }
            if (c is '#' or ';' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                Add(spans, i, n, SyntaxClass.Comment);
                return 0;
            }
            if (StartsAt(line, i, "\"\"\"") || StartsAt(line, i, "'''"))
            {
                var close = line.IndexOf(line.Substring(i, 3), i + 3, StringComparison.Ordinal);
                if (close < 0)
                {
                    Add(spans, i, n, SyntaxClass.String);
                    return c == '"' ? 1 : 2;
                }
                Add(spans, i, close + 3, SyntaxClass.String);
                i = close + 3;
                continue;
            }
            if (c is '"' or '\'')
            {
                var k = i + 1;
                while (k < n && line[k] != c) k += c == '"' && line[k] == '\\' ? 2 : 1;
                var end = Math.Min(n, k + 1);
                Add(spans, i, end, SyntaxClass.String);
                i = end;
                continue;
            }
            // 引用符なしの値: 空白・区切りまでを 1 語とみる
            var start = i;
            while (i < n && !char.IsWhiteSpace(line[i]) && line[i] is not (',' or ']' or '}')) i++;
            var word = line[start..i];
            if (IsNumber(word) || IsDateTime(word)) Add(spans, start, i, SyntaxClass.Number);
            else if (Constants.Contains(word)) Add(spans, start, i, SyntaxClass.Keyword);
        }
        return 0;
    }

    /// <summary>TOML の日付・時刻（1979-05-27、07:32:00、1979-05-27T07:32:00Z）。</summary>
    private static bool IsDateTime(string word) =>
        word.Length >= 8 && char.IsAsciiDigit(word[0]) && word.All(ch => char.IsAsciiDigit(ch) || ch is '-' or ':' or 'T' or 'Z' or '.' or '+')
        && (word.Contains('-') || word.Contains(':'));
}
