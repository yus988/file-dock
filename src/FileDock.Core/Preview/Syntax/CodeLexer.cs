using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// 文字列の書き方。Escape = エスケープの文字（'\0' なら無し）。Doubled = 閉じの文字を 2 つ重ねると 1 文字（'' や ""）。
/// Multiline = 行をまたげる。CloseAtLineStart = 閉じは行頭だけ（PowerShell のヒア文字列 "@）。
/// </summary>
internal sealed record StringRule(string Open, string Close, char Escape = '\\', bool Doubled = false, bool Multiline = false,
    bool CloseAtLineStart = false);

/// <summary>C 系・スクリプト系の言語の定義（CodeLexer に渡す）。</summary>
internal sealed class CodeLanguage
{
    public string[] LineComments { get; init; } = [];
    /// <summary>行コメントは語の先頭だけ（シェルの #。foo#bar はコメントではない）。</summary>
    public bool LineCommentAtWordStart { get; init; }
    public (string Open, string Close)[] BlockComments { get; init; } = [];
    public StringRule[] Strings { get; init; } = [];
    /// <summary>文字列の前に付く文字（Python の r b f u、SQL の N）。</summary>
    public string StringPrefixes { get; init; } = "";
    public HashSet<string> Keywords { get; init; } = [];
    /// <summary>型として色を付ける名前（TypeScript の string など）。</summary>
    public HashSet<string> Types { get; init; } = [];
    /// <summary>この語の次の名前は型（class Foo の Foo）。</summary>
    public HashSet<string> TypeIntroducers { get; init; } = [];
    /// <summary>識別子に使える追加の文字（JavaScript の $）。</summary>
    public string ExtraIdentChars { get; init; } = "";
    /// <summary>変数の前置き（シェル・PowerShell の $）。変数はキーの色。</summary>
    public char VariablePrefix { get; init; }
    /// <summary>デコレーター・属性の前置き（Python の @）。後ろの名前は型の色。</summary>
    public char DecoratorPrefix { get; init; }
    /// <summary>行頭の # はプリプロセッサ（C・C#）。</summary>
    public bool Preprocessor { get; init; }
    /// <summary>JSON: ":" が続く文字列はキー。</summary>
    public bool JsonKeys { get; init; }
    /// <summary>PowerShell: 名前に - を含められる（Get-ChildItem。型の色）、-eq などの演算子、[型名]。</summary>
    public bool PowerShell { get; init; }
    /// <summary>PowerShell の -eq などの演算子（- の後の語）。</summary>
    public HashSet<string> DashOperators { get; init; } = [];
}

/// <summary>
/// CodeLanguage の定義で動く字句解析（DESIGN 4.14）。
/// 状態: 0 = 通常、1 + i = i 番目のブロックコメントの中、100 + j = j 番目の文字列（複数行）の中。
/// </summary>
internal sealed class CodeLexer : ISyntaxLexer
{
    private const int StringStateBase = 100;

    private readonly CodeLanguage _lang;
    // 開きの長い順（""" を " より先に）。状態の番号は元の並び
    private readonly int[] _stringOrder;

    public CodeLexer(CodeLanguage language)
    {
        _lang = language;
        _stringOrder = Enumerable.Range(0, language.Strings.Length).OrderByDescending(j => language.Strings[j].Open.Length).ToArray();
    }

    public int Lex(string line, int state, List<SyntaxSpan> spans)
    {
        var n = line.Length;
        var i = 0;
        if (state >= StringStateBase && state - StringStateBase < _lang.Strings.Length)
        {
            var rule = _lang.Strings[state - StringStateBase];
            var (end, closed) = ScanString(line, 0, rule, opensOnThisLine: false);
            Add(spans, 0, end, SyntaxClass.String);
            if (!closed) return state;
            i = end;
        }
        else if (state >= 1 && state - 1 < _lang.BlockComments.Length)
        {
            var close = _lang.BlockComments[state - 1].Close;
            var idx = line.IndexOf(close, StringComparison.Ordinal);
            if (idx < 0)
            {
                Add(spans, 0, n, SyntaxClass.Comment);
                return state;
            }
            Add(spans, 0, idx + close.Length, SyntaxClass.Comment);
            i = idx + close.Length;
        }
        else if (_lang.Preprocessor && SkipSpaces(line, 0) is var first && first < n && line[first] == '#')
        {
            // #include <x> / #region など: 指令の語はキーワード、<x> は文字列。後ろは通常どおり
            var k = SkipSpaces(line, first + 1);
            while (k < n && IsIdentPart(line[k])) k++;
            Add(spans, first, k, SyntaxClass.Keyword);
            i = SkipSpaces(line, k);
            if (i < n && line[i] == '<' && line.IndexOf('>', i) is var gt and > 0)
            {
                Add(spans, i, gt + 1, SyntaxClass.String);
                i = gt + 1;
            }
        }

        var afterIntroducer = false;
        while (i < n)
        {
            var c = line[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (TryBlockComment(line, i, spans, out var next, out var openState))
            {
                if (openState != 0) return openState;
                i = next;
                continue;
            }
            if (IsLineComment(line, i))
            {
                Add(spans, i, n, SyntaxClass.Comment);
                return 0;
            }
            if (TryString(line, i, spans, out next, out var stringState))
            {
                if (stringState != 0) return stringState;
                i = next;
                afterIntroducer = false;
                continue;
            }
            if ((char.IsAsciiDigit(c) || (c == '.' && i + 1 < n && char.IsAsciiDigit(line[i + 1]))) && (i == 0 || !IsWordChar(line[i - 1])))
            {
                next = ScanNumber(line, i);
                Add(spans, i, next, SyntaxClass.Number);
                i = next;
                continue;
            }
            if (_lang.VariablePrefix != '\0' && c == _lang.VariablePrefix && TryVariable(line, i, out next))
            {
                Add(spans, i, next, SyntaxClass.Key);
                i = next;
                continue;
            }
            if (_lang.DecoratorPrefix != '\0' && c == _lang.DecoratorPrefix && i + 1 < n && IsIdentStart(line[i + 1]))
            {
                next = i + 1;
                while (next < n && (IsWordChar(line[next]) || line[next] == '.')) next++;
                Add(spans, i, next, SyntaxClass.Type);
                i = next;
                continue;
            }
            if (_lang.PowerShell && TryPowerShellSpecial(line, i, spans, out next))
            {
                i = next;
                continue;
            }
            if (IsIdentStart(c) || _lang.ExtraIdentChars.Contains(c))
            {
                next = i + 1;
                var dashed = false;
                while (next < n)
                {
                    if (IsWordChar(line[next])) next++;
                    else if (_lang.PowerShell && line[next] == '-' && next + 1 < n && char.IsLetter(line[next + 1]))
                    {
                        dashed = true;
                        next++;
                    }
                    else break;
                }
                var word = line[i..next];
                var cls = SyntaxClass.None;
                if (_lang.Keywords.Contains(word)) cls = SyntaxClass.Keyword;
                else if (dashed || _lang.Types.Contains(word) || afterIntroducer) cls = SyntaxClass.Type;
                Add(spans, i, next, cls);
                afterIntroducer = _lang.TypeIntroducers.Contains(word);
                i = next;
                continue;
            }
            afterIntroducer = false;
            i++;
        }
        return 0;
    }

    private bool IsWordChar(char c) => IsIdentPart(c) || _lang.ExtraIdentChars.Contains(c);

    private bool TryBlockComment(string line, int i, List<SyntaxSpan> spans, out int next, out int openState)
    {
        next = i;
        openState = 0;
        for (var b = 0; b < _lang.BlockComments.Length; b++)
        {
            var (open, close) = _lang.BlockComments[b];
            if (!StartsAt(line, i, open)) continue;
            var idx = line.IndexOf(close, i + open.Length, StringComparison.Ordinal);
            if (idx < 0)
            {
                Add(spans, i, line.Length, SyntaxClass.Comment);
                openState = 1 + b;
                return true;
            }
            next = idx + close.Length;
            Add(spans, i, next, SyntaxClass.Comment);
            return true;
        }
        return false;
    }

    private bool IsLineComment(string line, int i)
    {
        foreach (var lc in _lang.LineComments)
        {
            if (!StartsAt(line, i, lc)) continue;
            if (_lang.LineCommentAtWordStart && i > 0 && !char.IsWhiteSpace(line[i - 1]) && line[i - 1] is not (';' or '(' or '|' or '&')) continue;
            return true;
        }
        return false;
    }

    private bool TryString(string line, int i, List<SyntaxSpan> spans, out int next, out int openState)
    {
        next = i;
        openState = 0;
        var openAt = i;
        if (_lang.StringPrefixes.Length > 0 && _lang.StringPrefixes.Contains(line[i]) && (i == 0 || !IsWordChar(line[i - 1])))
        {
            var k = i;
            while (k < line.Length && k - i < 2 && _lang.StringPrefixes.Contains(line[k])) k++;
            if (MatchString(line, k) >= 0) openAt = k;
        }
        var j = MatchString(line, openAt);
        if (j < 0) return false;
        var rule = _lang.Strings[j];
        var (end, closed) = ScanString(line, openAt + rule.Open.Length, rule, opensOnThisLine: true);
        var cls = SyntaxClass.String;
        if (_lang.JsonKeys && closed && SkipSpaces(line, end) is var after && after < line.Length && line[after] == ':') cls = SyntaxClass.Key;
        Add(spans, i, end, cls);
        next = end;
        if (!closed && rule.Multiline) openState = StringStateBase + j;
        return true;
    }

    private int MatchString(string line, int i)
    {
        foreach (var j in _stringOrder)
        {
            if (StartsAt(line, i, _lang.Strings[j].Open)) return j;
        }
        return -1;
    }

    /// <summary>文字列の中身を from から読み、(終わりの位置, 閉じたか) を返す。閉じなければ行末まで。</summary>
    private static (int End, bool Closed) ScanString(string line, int from, StringRule rule, bool opensOnThisLine)
    {
        var n = line.Length;
        if (rule.CloseAtLineStart)
        {
            if (!opensOnThisLine && StartsAt(line, 0, rule.Close)) return (rule.Close.Length, true);
            return (n, false);
        }
        var k = from;
        while (k < n)
        {
            if (rule.Escape != '\0' && line[k] == rule.Escape)
            {
                k += 2;
                continue;
            }
            if (StartsAt(line, k, rule.Close))
            {
                if (rule.Doubled && StartsAt(line, k + rule.Close.Length, rule.Close))
                {
                    k += 2 * rule.Close.Length;
                    continue;
                }
                return (k + rule.Close.Length, true);
            }
            k++;
        }
        return (n, false);
    }

    /// <summary>$name・${...}・$1・$?（シェル）、$env:Path（PowerShell）。$( はコマンドの置き換えなので変数ではない。</summary>
    private bool TryVariable(string line, int i, out int next)
    {
        var n = line.Length;
        next = i + 1;
        if (next >= n) return false;
        var c = line[next];
        if (c == '{')
        {
            var close = line.IndexOf('}', next);
            next = close < 0 ? n : close + 1;
            return true;
        }
        if (IsIdentStart(c))
        {
            while (next < n && (IsIdentPart(line[next]) || (_lang.PowerShell && line[next] == ':' && next + 1 < n && IsIdentStart(line[next + 1])))) next++;
            return true;
        }
        if (!_lang.PowerShell && (char.IsAsciiDigit(c) || c is '?' or '#' or '@' or '*' or '!' or '$' or '-'))
        {
            next++;
            return true;
        }
        return false;
    }

    /// <summary>PowerShell の -eq などの演算子（キーワード）と [型名]（型）。</summary>
    private bool TryPowerShellSpecial(string line, int i, List<SyntaxSpan> spans, out int next)
    {
        var n = line.Length;
        next = i;
        var c = line[i];
        if (c == '-' && i + 1 < n && char.IsLetter(line[i + 1]) && (i == 0 || !IsWordChar(line[i - 1])))
        {
            var k = i + 1;
            while (k < n && char.IsLetter(line[k])) k++;
            if (_lang.DashOperators.Contains(line[(i + 1)..k])) Add(spans, i, k, SyntaxClass.Keyword);
            // 演算子でなければパラメーター（-Path など）。色は付けない
            next = k;
            return true;
        }
        if (c == '[' && i + 1 < n && IsIdentStart(line[i + 1]))
        {
            var k = i + 1;
            while (k < n && (IsIdentPart(line[k]) || line[k] == '.')) k++;
            if (k < n && line[k] is ']' or '[')
            {
                Add(spans, i + 1, k, SyntaxClass.Type);
                next = k;
                return true;
            }
        }
        return false;
    }
}
