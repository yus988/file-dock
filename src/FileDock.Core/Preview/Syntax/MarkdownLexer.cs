using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// Markdown のソースの字句解析。見出し・リストの記号 = キーワード、`コード` = 文字列、リンクの URL・HTML のタグ = 型、
/// 引用の &gt;・区切り線・コードブロックの ``` と &lt;!-- --&gt; = コメント。コードブロックの中身は色を付けない。
/// 状態: 0 = 通常、1 = ``` のコードブロックの中、2 = ~~~ のコードブロックの中、3 = HTML のコメントの中。
/// </summary>
internal sealed class MarkdownLexer : ISyntaxLexer
{
    private const int InBacktickFence = 1;
    private const int InTildeFence = 2;
    private const int InComment = 3;

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var indent = SkipSpaces(line, 0);
        if (state is InBacktickFence or InTildeFence)
        {
            var fence = state == InBacktickFence ? '`' : '~';
            var end = indent;
            while (end < n && line[end] == fence) end++;
            if (end - indent >= 3 && line.AsSpan(end).IsWhiteSpace())
            {
                Add(spans, indent, end, SyntaxClass.Comment);
                return 0;
            }
            return state;
        }
        if (state == InComment)
        {
            var idx = line.IndexOf("-->", StringComparison.Ordinal);
            if (idx < 0)
            {
                Add(spans, 0, n, SyntaxClass.Comment);
                return InComment;
            }
            Add(spans, 0, idx + 3, SyntaxClass.Comment);
            return Inline(line, idx + 3, spans);
        }
        if (indent >= n) return 0;
        var c = line[indent];
        if (indent <= 3 && (StartsAt(line, indent, "```") || StartsAt(line, indent, "~~~")))
        {
            var end = indent;
            while (end < n && line[end] == c) end++;
            Add(spans, indent, end, SyntaxClass.Comment);
            Add(spans, SkipSpaces(line, end), n, SyntaxClass.Keyword);
            return c == '`' ? InBacktickFence : InTildeFence;
        }
        if (c == '#')
        {
            var end = indent;
            while (end < n && line[end] == '#') end++;
            if (end - indent <= 6 && (end == n || line[end] == ' '))
            {
                Add(spans, indent, n, SyntaxClass.Keyword);
                return 0;
            }
        }
        if (IsRule(line, indent))
        {
            Add(spans, indent, n, SyntaxClass.Comment);
            return 0;
        }
        var i = indent;
        // 引用（> > の入れ子も）
        while (i < n && line[i] == '>')
        {
            Add(spans, i, i + 1, SyntaxClass.Comment);
            i = SkipSpaces(line, i + 1);
        }
        // リストの記号と、タスクの [ ] [x]
        if (i < n && line[i] is '-' or '*' or '+' && (i + 1 == n || line[i + 1] == ' '))
        {
            Add(spans, i, i + 1, SyntaxClass.Keyword);
            i = SkipSpaces(line, i + 1);
        }
        else if (i < n && char.IsAsciiDigit(line[i]))
        {
            var end = i;
            while (end < n && char.IsAsciiDigit(line[end])) end++;
            if (end < n && line[end] is '.' or ')' && (end + 1 == n || line[end + 1] == ' '))
            {
                Add(spans, i, end + 1, SyntaxClass.Keyword);
                i = SkipSpaces(line, end + 1);
            }
        }
        if (i + 2 < n && line[i] == '[' && line[i + 2] == ']' && line[i + 1] is ' ' or 'x' or 'X')
        {
            Add(spans, i, i + 3, SyntaxClass.Keyword);
            i += 3;
        }
        return Inline(line, i, spans);
    }

    /// <summary>区切り線（--- *** ___、間の空白は可）と、見出しの下線（=== ---）。</summary>
    private static bool IsRule(string line, int i)
    {
        var c = line[i];
        if (c is not ('-' or '*' or '_' or '=')) return false;
        var count = 0;
        for (var k = i; k < line.Length; k++)
        {
            if (line[k] == c) count++;
            else if (line[k] is not (' ' or '\t')) return false;
        }
        return count >= 3;
    }

    private static int Inline(string line, int i, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        while (i < n)
        {
            var c = line[i];
            if (c == '\\')
            {
                i += 2;
            }
            else if (c == '`')
            {
                var run = i;
                while (run < n && line[run] == '`') run++;
                var ticks = line.Substring(i, run - i);
                var close = line.IndexOf(ticks, run, StringComparison.Ordinal);
                if (close < 0)
                {
                    i = run;
                    continue;
                }
                Add(spans, i, close + ticks.Length, SyntaxClass.String);
                i = close + ticks.Length;
            }
            else if (StartsAt(line, i, "<!--"))
            {
                var close = line.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (close < 0)
                {
                    Add(spans, i, n, SyntaxClass.Comment);
                    return InComment;
                }
                Add(spans, i, close + 3, SyntaxClass.Comment);
                i = close + 3;
            }
            else if (c == '<' && i + 1 < n && (char.IsLetter(line[i + 1]) || line[i + 1] == '/') && line.IndexOf('>', i) is var gt and > 0)
            {
                // HTML のタグ・<https://…> の自動リンク
                Add(spans, i, gt + 1, SyntaxClass.Type);
                i = gt + 1;
            }
            else if (c == ']' && i + 1 < n && line[i + 1] == '(' && line.IndexOf(')', i + 2) is var paren and > 0)
            {
                // [テキスト](URL) の URL
                Add(spans, i + 2, paren, SyntaxClass.Type);
                i = paren + 1;
            }
            else
            {
                i++;
            }
        }
        return 0;
    }
}
