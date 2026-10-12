using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// バッチファイル（.bat .cmd）の字句解析。REM・:: = コメント、:ラベル = 型、%var%・%~dp0・%%i・!var! = キー（変数）、"…" = 文字列。
/// 行をまたぐ構文は無い（状態は常に 0）。
/// </summary>
internal sealed class BatchLexer : ISyntaxLexer
{
    private static readonly HashSet<string> Keywords = Words(
        "echo set if else for in do goto call exit setlocal endlocal not exist defined errorlevel equ neq lss leq gtr geq pause cd chdir " +
        "shift start title cls pushd popd rem off on enabledelayedexpansion enableextensions", ignoreCase: true);

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var i = SkipSpaces(line, 0);
        if (i < n && line[i] == '@') i++;
        if (StartsAt(line, i, "::") || (StartsAtIgnoreCase(line, i, "rem") && (i + 3 == n || char.IsWhiteSpace(line[i + 3]))))
        {
            Add(spans, i, n, SyntaxClass.Comment);
            return 0;
        }
        if (i < n && line[i] == ':')
        {
            var end = i + 1;
            while (end < n && !char.IsWhiteSpace(line[end])) end++;
            Add(spans, i, end, SyntaxClass.Type);
            i = end;
        }
        while (i < n)
        {
            var c = line[i];
            int end;
            if (c == '"')
            {
                var close = line.IndexOf('"', i + 1);
                end = close < 0 ? n : close + 1;
                // 文字列の中の変数もキーの色にする
                AddWithVariables(line, i, end, spans);
                i = end;
            }
            else if (c is '%' or '!' && TryVariable(line, i, out end))
            {
                Add(spans, i, end, SyntaxClass.Key);
                i = end;
            }
            else if (char.IsAsciiDigit(c) && (i == 0 || !IsIdentPart(line[i - 1])))
            {
                end = ScanNumber(line, i);
                Add(spans, i, end, SyntaxClass.Number);
                i = end;
            }
            else if (IsIdentStart(c))
            {
                end = i + 1;
                while (end < n && IsIdentPart(line[end])) end++;
                if (Keywords.Contains(line[i..end]) && (i == 0 || !(line[i - 1] is '\\' or '.' or '-' or '/'))) Add(spans, i, end, SyntaxClass.Keyword);
                i = end;
            }
            else
            {
                i++;
            }
        }
        return 0;
    }

    private static void AddWithVariables(string line, int start, int end, List<SyntaxSpan> spans)
    {
        var from = start;
        for (var k = start + 1; k < end; k++)
        {
            if (line[k] is not ('%' or '!') || !TryVariable(line, k, out var varEnd) || varEnd > end) continue;
            Add(spans, from, k, SyntaxClass.String);
            Add(spans, k, varEnd, SyntaxClass.Key);
            from = varEnd;
            k = varEnd - 1;
        }
        Add(spans, from, end, SyntaxClass.String);
    }

    /// <summary>%name%、%~dp0・%1、%%i（for の変数）、!name!（遅延展開）。</summary>
    private static bool TryVariable(string line, int i, out int end)
    {
        var n = line.Length;
        end = i;
        var c = line[i];
        if (c == '%' && i + 1 < n)
        {
            var d = line[i + 1];
            if (d == '%' && i + 2 < n && char.IsLetter(line[i + 2]))
            {
                end = i + 3;
                return true;
            }
            if (d == '~')
            {
                // %~dp0、%~nx1
                end = i + 2;
                while (end < n && char.IsLetter(line[end])) end++;
                if (end < n && (char.IsAsciiDigit(line[end]) || line[end] == '*')) end++;
                return true;
            }
            if (char.IsAsciiDigit(d) || d == '*')
            {
                end = i + 2;
                return true;
            }
        }
        var close = line.IndexOf(c, i + 1);
        if (close <= i + 1) return false;
        for (var k = i + 1; k < close; k++)
        {
            if (char.IsWhiteSpace(line[k]) || line[k] == '"') return false;
        }
        end = close + 1;
        return true;
    }
}
