using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// XML・HTML（XAML・SVG・csproj も）の字句解析。タグ名 = 型の色、属性名 = キーの色、属性の値・CDATA = 文字列、&amp;amp; = キーワード。
/// 状態: 0 = 本文、1 = コメントの中、2 = CDATA の中、3 = タグの中（属性が行をまたぐ）、4 / 5 = タグの中の "…" / '…' の値の中。
/// </summary>
internal sealed class MarkupLexer : ISyntaxLexer
{
    private const int Text = 0;
    private const int InComment = 1;
    private const int InCData = 2;
    private const int InTag = 3;
    private const int InDoubleValue = 4;
    private const int InSingleValue = 5;

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var i = 0;
        while (i < n)
        {
            switch (state)
            {
                case InComment:
                case InCData:
                {
                    var close = state == InComment ? "-->" : "]]>";
                    var idx = line.IndexOf(close, i, StringComparison.Ordinal);
                    var cls = state == InComment ? SyntaxClass.Comment : SyntaxClass.String;
                    if (idx < 0)
                    {
                        Add(spans, i, n, cls);
                        return state;
                    }
                    Add(spans, i, idx + close.Length, cls);
                    i = idx + close.Length;
                    state = Text;
                    break;
                }
                case InDoubleValue:
                case InSingleValue:
                {
                    var idx = line.IndexOf(state == InDoubleValue ? '"' : '\'', i);
                    if (idx < 0)
                    {
                        Add(spans, i, n, SyntaxClass.String);
                        return state;
                    }
                    Add(spans, i, idx + 1, SyntaxClass.String);
                    i = idx + 1;
                    state = InTag;
                    break;
                }
                case InTag:
                {
                    var c = line[i];
                    if (char.IsWhiteSpace(c) || c == '=')
                    {
                        i++;
                    }
                    else if (c == '>' || StartsAt(line, i, "/>") || StartsAt(line, i, "?>"))
                    {
                        i += c == '>' ? 1 : 2;
                        state = Text;
                    }
                    else if (c is '"' or '\'')
                    {
                        var idx = line.IndexOf(c, i + 1);
                        if (idx < 0)
                        {
                            Add(spans, i, n, SyntaxClass.String);
                            return c == '"' ? InDoubleValue : InSingleValue;
                        }
                        Add(spans, i, idx + 1, SyntaxClass.String);
                        i = idx + 1;
                    }
                    else if (IsNameChar(c))
                    {
                        var end = ScanName(line, i);
                        // 属性名。引用符の無い値（HTML の width=100）は = の直後なので文字列
                        var cls = i > 0 && line[i - 1] == '=' ? SyntaxClass.String : SyntaxClass.Key;
                        Add(spans, i, end, cls);
                        i = end;
                    }
                    else
                    {
                        i++;
                    }
                    break;
                }
                default:
                {
                    var c = line[i];
                    if (c == '&')
                    {
                        var end = i + 1;
                        while (end < n && end - i <= 10 && (char.IsLetterOrDigit(line[end]) || line[end] == '#')) end++;
                        if (end < n && end > i + 1 && line[end] == ';') Add(spans, i, end + 1, SyntaxClass.Keyword);
                        i = end > i + 1 && end < n && line[end] == ';' ? end + 1 : i + 1;
                    }
                    else if (c == '<')
                    {
                        if (StartsAt(line, i, "<!--"))
                        {
                            Add(spans, i, i + 4, SyntaxClass.Comment);
                            i += 4;
                            state = InComment;
                        }
                        else if (StartsAt(line, i, "<![CDATA["))
                        {
                            Add(spans, i, i + 9, SyntaxClass.String);
                            i += 9;
                            state = InCData;
                        }
                        else if (i + 1 < n && (line[i + 1] is '/' or '?' or '!') && i + 2 < n && IsNameStart(line[i + 2]))
                        {
                            // </x>、<?xml …?>、<!DOCTYPE …>
                            var end = ScanName(line, i + 2);
                            Add(spans, i + 2, end, line[i + 1] == '/' ? SyntaxClass.Type : SyntaxClass.Keyword);
                            i = end;
                            state = InTag;
                        }
                        else if (i + 1 < n && IsNameStart(line[i + 1]))
                        {
                            var end = ScanName(line, i + 1);
                            Add(spans, i + 1, end, SyntaxClass.Type);
                            i = end;
                            state = InTag;
                        }
                        else
                        {
                            i++;
                        }
                    }
                    else
                    {
                        var next = line.IndexOfAny(['<', '&'], i);
                        i = next < 0 ? n : next;
                    }
                    break;
                }
            }
        }
        return state;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or ':';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '-' or '.' or '@';

    private static int ScanName(string line, int i)
    {
        while (i < line.Length && IsNameChar(line[i])) i++;
        return i;
    }
}
