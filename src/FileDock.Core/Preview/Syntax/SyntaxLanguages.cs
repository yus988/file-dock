using static FileDock.Core.Preview.Syntax.LexHelpers;

namespace FileDock.Core.Preview.Syntax;

/// <summary>拡張子（・Markdown のコードブロックの言語名）から字句解析を選ぶ（DESIGN 4.14）。知らないものは null（色を付けない）。</summary>
public static class SyntaxLanguages
{
    private static readonly StringRule DoubleQuoted = new("\"", "\"");
    private static readonly StringRule SingleQuoted = new("'", "'");

    public static readonly ISyntaxLexer Json = new CodeLexer(new CodeLanguage
    {
        // JSONC のコメントも受ける
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Strings = [DoubleQuoted],
        Keywords = Words("true false null"),
        JsonKeys = true,
    });

    public static readonly ISyntaxLexer JavaScript = new CodeLexer(new CodeLanguage
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Strings = [DoubleQuoted, SingleQuoted, new StringRule("`", "`", Multiline: true)],
        Keywords = Words(
            "break case catch class const continue debugger default delete do else export extends false finally for function if import in " +
            "instanceof let new null return super switch this throw true try typeof undefined var void while with yield async await of static " +
            "get set from as abstract declare enum implements interface keyof module namespace private protected public readonly type infer is " +
            "satisfies override accessor asserts"),
        Types = Words("any boolean number string symbol unknown never bigint object"),
        TypeIntroducers = Words("class interface extends implements new type enum namespace"),
        ExtraIdentChars = "$",
        DecoratorPrefix = '@',
    });

    public static readonly ISyntaxLexer CSharp = new CodeLexer(new CodeLanguage
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Strings =
        [
            DoubleQuoted,
            new StringRule("$\"", "\""),
            new StringRule("@\"", "\"", Escape: '\0', Doubled: true, Multiline: true),
            new StringRule("$@\"", "\"", Escape: '\0', Doubled: true, Multiline: true),
            new StringRule("@$\"", "\"", Escape: '\0', Doubled: true, Multiline: true),
            new StringRule("\"\"\"", "\"\"\"", Escape: '\0', Multiline: true),
            new StringRule("$\"\"\"", "\"\"\"", Escape: '\0', Multiline: true),
            SingleQuoted,
        ],
        Keywords = Words(
            "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event " +
            "explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null " +
            "object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string " +
            "struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while add and alias async " +
            "await by descending dynamic equals from get global group init into join let managed nameof nint not notnull nuint on or orderby " +
            "partial record remove required scoped select set unmanaged value var when where with yield file"),
        TypeIntroducers = Words("class struct interface enum record new typeof"),
        Preprocessor = true,
    });

    public static readonly ISyntaxLexer Cpp = new CodeLexer(new CodeLanguage
    {
        LineComments = ["//"],
        BlockComments = [("/*", "*/")],
        Strings = [DoubleQuoted, SingleQuoted],
        Keywords = Words(
            "auto break case char const continue default do double else enum extern float for goto if inline int long register restrict return " +
            "short signed sizeof static struct switch typedef union unsigned void volatile while bool true false nullptr class namespace template " +
            "typename public private protected virtual override final new delete this throw try catch using operator friend explicit constexpr " +
            "static_cast dynamic_cast reinterpret_cast const_cast noexcept decltype mutable alignas alignof char8_t char16_t char32_t wchar_t " +
            "concept requires co_await co_return co_yield consteval constinit export import module thread_local static_assert"),
        TypeIntroducers = Words("class struct union enum namespace new"),
        Preprocessor = true,
    });

    public static readonly ISyntaxLexer Python = new CodeLexer(new CodeLanguage
    {
        LineComments = ["#"],
        Strings =
        [
            new StringRule("\"\"\"", "\"\"\"", Multiline: true),
            new StringRule("'''", "'''", Multiline: true),
            DoubleQuoted,
            SingleQuoted,
        ],
        StringPrefixes = "rRbBfFuU",
        Keywords = Words(
            "False None True and as assert async await break class continue def del elif else except finally for from global if import in is " +
            "lambda nonlocal not or pass raise return try while with yield match case"),
        Types = Words("int str float bool list dict set tuple bytes object"),
        TypeIntroducers = Words("class def"),
        DecoratorPrefix = '@',
    });

    public static readonly ISyntaxLexer PowerShell = new CodeLexer(new CodeLanguage
    {
        LineComments = ["#"],
        BlockComments = [("<#", "#>")],
        Strings =
        [
            new StringRule("@\"", "\"@", Multiline: true, CloseAtLineStart: true),
            new StringRule("@'", "'@", Multiline: true, CloseAtLineStart: true),
            new StringRule("\"", "\"", Escape: '`', Doubled: true, Multiline: true),
            new StringRule("'", "'", Escape: '\0', Doubled: true, Multiline: true),
        ],
        Keywords = Words(
            "begin break catch class continue data define do dynamicparam else elseif end enum exit filter finally for foreach from function " +
            "hidden if in param process return static switch throw trap try until using var while workflow parallel sequence configuration",
            ignoreCase: true),
        DashOperators = Words(
            "eq ne gt ge lt le like notlike match notmatch contains notcontains in notin replace and or not xor band bor bnot bxor is isnot as f " +
            "split join shl shr ceq cne clike cmatch creplace ieq ine", ignoreCase: true),
        TypeIntroducers = Words("function class enum filter", ignoreCase: true),
        VariablePrefix = '$',
        PowerShell = true,
    });

    public static readonly ISyntaxLexer Shell = new CodeLexer(new CodeLanguage
    {
        LineComments = ["#"],
        LineCommentAtWordStart = true,
        Strings = [new StringRule("\"", "\"", Multiline: true), new StringRule("'", "'", Escape: '\0', Multiline: true)],
        Keywords = Words(
            "if then else elif fi case esac for select while until do done in function time coproc return exit break continue local export " +
            "readonly declare typeset unset shift source alias eval exec trap set"),
        TypeIntroducers = Words("function"),
        VariablePrefix = '$',
    });

    public static readonly ISyntaxLexer Sql = new CodeLexer(new CodeLanguage
    {
        LineComments = ["--"],
        BlockComments = [("/*", "*/")],
        Strings = [new StringRule("'", "'", Escape: '\0', Doubled: true, Multiline: true), DoubleQuoted],
        StringPrefixes = "Nn",
        Keywords = Words(
            "select from where and or not insert into values update set delete create alter drop table view index primary key foreign " +
            "references join inner left right outer full cross on as group by order having limit offset distinct union all exists in is null " +
            "like between case when then else end begin commit rollback transaction declare if exec execute procedure function returns return " +
            "with default constraint unique check top asc desc int integer varchar nvarchar char text date datetime float decimal bit bigint " +
            "smallint boolean true false", ignoreCase: true),
    });

    public static readonly ISyntaxLexer Markup = new MarkupLexer();
    public static readonly ISyntaxLexer Css = new CssLexer();
    public static readonly ISyntaxLexer Yaml = new YamlLexer();
    public static readonly ISyntaxLexer Ini = new IniLexer();
    public static readonly ISyntaxLexer Batch = new BatchLexer();
    public static readonly ISyntaxLexer Markdown = new MarkdownLexer();

    private static readonly Dictionary<string, ISyntaxLexer> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["json"] = Json, ["jsonc"] = Json,
        ["js"] = JavaScript, ["mjs"] = JavaScript, ["cjs"] = JavaScript, ["jsx"] = JavaScript, ["ts"] = JavaScript, ["tsx"] = JavaScript,
        ["cs"] = CSharp,
        ["c"] = Cpp, ["h"] = Cpp, ["cpp"] = Cpp, ["hpp"] = Cpp, ["cc"] = Cpp, ["cxx"] = Cpp, ["hh"] = Cpp,
        ["py"] = Python,
        ["ps1"] = PowerShell, ["psm1"] = PowerShell, ["psd1"] = PowerShell,
        ["sh"] = Shell, ["bash"] = Shell, ["zsh"] = Shell,
        ["bat"] = Batch, ["cmd"] = Batch,
        ["html"] = Markup, ["htm"] = Markup, ["xml"] = Markup, ["xaml"] = Markup, ["svg"] = Markup, ["csproj"] = Markup, ["props"] = Markup,
        ["targets"] = Markup,
        ["css"] = Css,
        ["yml"] = Yaml, ["yaml"] = Yaml,
        ["ini"] = Ini, ["toml"] = Ini, ["editorconfig"] = Ini,
        ["md"] = Markdown, ["markdown"] = Markdown,
        ["sql"] = Sql,
    };

    // Markdown のコードブロックの言語名（```csharp など）
    private static readonly Dictionary<string, ISyntaxLexer> ByFenceName = new(ByExtension, StringComparer.OrdinalIgnoreCase)
    {
        ["csharp"] = CSharp, ["c#"] = CSharp,
        ["javascript"] = JavaScript, ["typescript"] = JavaScript, ["node"] = JavaScript,
        ["c++"] = Cpp,
        ["python"] = Python, ["python3"] = Python,
        ["powershell"] = PowerShell, ["pwsh"] = PowerShell, ["posh"] = PowerShell,
        ["shell"] = Shell, ["console"] = Shell, ["shellscript"] = Shell,
        ["batch"] = Batch, ["dos"] = Batch,
        ["xhtml"] = Markup,
    };

    /// <summary>ファイルのパスから（拡張子で）。</summary>
    public static ISyntaxLexer? ForPath(string path) =>
        ByExtension.TryGetValue(PreviewClassifier.ExtensionOf(path), out var lexer) ? lexer : null;

    /// <summary>Markdown のコードブロックの言語名（info 文字列の最初の語）から。</summary>
    public static ISyntaxLexer? ForFenceName(string? info)
    {
        if (string.IsNullOrWhiteSpace(info)) return null;
        var name = info.Trim().Split([' ', '\t', '{'], 2)[0];
        return ByFenceName.TryGetValue(name, out var lexer) ? lexer : null;
    }
}
