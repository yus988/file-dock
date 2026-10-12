using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// YAML の字句解析。「キー:」= キー、値は引用符・引用符なしとも文字列、数値・true / false / null = 数値・キーワード、&amp;アンカー・*別名・!タグ = 型。
/// 状態: 0 = 通常、1 + n = ブロックスカラー（| や &gt;）の中。字下げが n より深い行（と空行）は文字列。
/// </summary>
internal sealed class YamlLexer : ISyntaxLexer
{
    private static readonly HashSet<string> Constants = Words("true false null yes no on off ~", ignoreCase: true);

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var indent = 0;
        while (indent < n && line[indent] == ' ') indent++;
        if (state > 0)
        {
            if (indent == n) return state;
            if (indent > state - 1)
            {
                Add(spans, indent, n, SyntaxClass.String);
                return state;
            }
        }
        if (indent == n) return 0;
        if ((StartsAt(line, 0, "---") || StartsAt(line, 0, "...")) && line.AsSpan(3).IsWhiteSpace())
        {
            Add(spans, 0, 3, SyntaxClass.Keyword);
            return 0;
        }
        var i = indent;
        if (line[i] == '#')
        {
            Add(spans, i, n, SyntaxClass.Comment);
            return 0;
        }
        if (line[i] == '%')
        {
            // %YAML などの指令
            Add(spans, i, n, SyntaxClass.Keyword);
            return 0;
        }
        // リストの "- "（"- - " の入れ子も）
        while (i < n && line[i] == '-' && (i + 1 == n || line[i + 1] == ' ')) i = SkipSpaces(line, i + 1);
        if (i >= n) return 0;

        var keyEnd = KeyEnd(line, i);
        if (keyEnd > i)
        {
            var end = keyEnd;
            while (end > i && char.IsWhiteSpace(line[end - 1])) end--;
            Add(spans, i, end, SyntaxClass.Key);
            i = keyEnd + 1;
        }
        return Value(line, SkipSpaces(line, i), indent, spans);
    }

    /// <summary>キーの ":"（後ろが空白か行末）の位置。キーが無ければ -1。</summary>
    private static int KeyEnd(string line, int i)
    {
        var n = line.Length;
        if (line[i] is '"' or '\'')
        {
            var close = ScanQuoted(line, i);
            var after = SkipSpaces(line, close);
            return close <= n && after < n && line[after] == ':' && (after + 1 == n || line[after + 1] == ' ') ? after : -1;
        }
        if (line[i] is '[' or '{' or '|' or '>' or '&' or '*' or '!') return -1;
        for (var k = i; k < n; k++)
        {
            if (line[k] == ':' && (k + 1 == n || line[k + 1] is ' ' or '\t')) return k;
            if (line[k] == '#' && k > i && line[k - 1] == ' ') return -1;
        }
        return -1;
    }

    private static int Value(string line, int i, int indent, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        if (i >= n) return 0;
        var c = line[i];
        if (c == '#')
        {
            Add(spans, i, n, SyntaxClass.Comment);
            return 0;
        }
        if (c is '|' or '>')
        {
            // ブロックスカラー: 次の行から、この行より深い字下げの行は文字列
            var k = i + 1;
            while (k < n && (line[k] is '+' or '-' || char.IsAsciiDigit(line[k]))) k++;
            Add(spans, i, k, SyntaxClass.Keyword);
            k = SkipSpaces(line, k);
            if (k < n && line[k] == '#') Add(spans, k, n, SyntaxClass.Comment);
            return 1 + indent;
        }
        while (i < n)
        {
            c = line[i];
            if (char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '{' or '}')
            {
                i++;
                continue;
            }
            if (c == '#' && i > 0 && line[i - 1] == ' ')
            {
                Add(spans, i, n, SyntaxClass.Comment);
                break;
            }
            if (c is '"' or '\'')
            {
                var end = Math.Min(n, ScanQuoted(line, i));
                Add(spans, i, end, SyntaxClass.String);
                i = end;
                continue;
            }
            if (c is '&' or '*' or '!')
            {
                var end = i + 1;
                while (end < n && !char.IsWhiteSpace(line[end]) && line[end] is not (',' or ']' or '}')) end++;
                Add(spans, i, end, SyntaxClass.Type);
                i = end;
                continue;
            }
            // 引用符なしの値（流れのコレクション { a: 1, b: [x] } の中では , ] } と ": " で区切る）
            var start = i;
            var flow = line.IndexOfAny(['[', '{']) is var f and >= 0 && f < start;
            while (i < n)
            {
                var ch = line[i];
                if (ch == '#' && i > start && line[i - 1] == ' ') break;
                if (flow && ch is ',' or ']' or '}') break;
                if (flow && ch == ':' && (i + 1 == n || line[i + 1] == ' ')) break;
                i++;
            }
            var stop = i;
            while (stop > start && char.IsWhiteSpace(line[stop - 1])) stop--;
            var word = line[start..stop];
            if (flow && i < n && line[i] == ':')
            {
                Add(spans, start, stop, SyntaxClass.Key);
                i++;
                continue;
            }
            Add(spans, start, stop, IsNumber(word) ? SyntaxClass.Number : Constants.Contains(word) ? SyntaxClass.Keyword : SyntaxClass.String);
        }
        return 0;
    }

    /// <summary>引用符の文字列の終わり（閉じの次）。'…' は '' で 1 文字、"…" は \ でエスケープ。閉じなければ行末。</summary>
    private static int ScanQuoted(string line, int i)
    {
        var q = line[i];
        var k = i + 1;
        while (k < line.Length)
        {
            if (q == '"' && line[k] == '\\')
            {
                k += 2;
                continue;
            }
            if (line[k] == q)
            {
                if (q == '\'' && k + 1 < line.Length && line[k + 1] == '\'')
                {
                    k += 2;
                    continue;
                }
                return k + 1;
            }
            k++;
        }
        return line.Length;
    }
}
