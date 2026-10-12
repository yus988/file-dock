using FileDock.Core.Preview;
using FileDock.Core.Preview.Syntax;

namespace FileDock.Core.Tests;

/// <summary>テキストのプレビューの色付け（DESIGN 4.14）。</summary>
public class SyntaxTests
{
    /// <summary>行ごとに字句に分けて (行, 文字列, 種類) の並びにする（色の無い所は出さない）。</summary>
    private static List<(int Line, string Text, SyntaxClass Class)> Lex(ISyntaxLexer lexer, params string[] lines)
    {
        var h = new SyntaxHighlighter(lexer, lines);
        var result = new List<(int, string, SyntaxClass)>();
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (var s in h.SpansOf(i)) result.Add((i, lines[i].Substring(s.Start, s.Length), s.Class));
        }
        return result;
    }

    private static SyntaxClass ClassOf(ISyntaxLexer lexer, string text, params string[] lines)
    {
        var tokens = Lex(lexer, lines);
        var found = tokens.Where(t => t.Text == text).ToList();
        Assert.True(found.Count > 0, $"'{text}' が字句にありません: {string.Join(", ", tokens.Select(t => $"{t.Text}={t.Class}"))}");
        return found[0].Class;
    }

    // ---- 選び方 ----

    [Theory]
    [InlineData(@"C:\a\b.json", true)]
    [InlineData(@"C:\a\b.TSX", true)]
    [InlineData(@"C:\a\.editorconfig", true)]
    [InlineData(@"C:\a\b.csproj", true)]
    [InlineData(@"C:\a\b.md", true)]
    [InlineData(@"C:\a\b.txt", false)]
    [InlineData(@"C:\a\b.log", false)]
    [InlineData(@"C:\a\Makefile", false)]
    public void ForPath_KnownExtensions(string path, bool known) => Assert.Equal(known, SyntaxLanguages.ForPath(path) is not null);

    [Fact]
    public void ForPath_UnknownGivesNoHighlighter() => Assert.Null(SyntaxHighlighter.ForPath(@"C:\a\b.txt", ["x"]));

    [Theory]
    [InlineData("csharp")]
    [InlineData("C#")]
    [InlineData("js")]
    [InlineData("typescript")]
    [InlineData("json")]
    [InlineData("python {.line-numbers}")]
    [InlineData("powershell")]
    [InlineData("bash")]
    [InlineData("yaml")]
    [InlineData("xml")]
    public void ForFenceName_KnownNames(string info) => Assert.NotNull(SyntaxLanguages.ForFenceName(info));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("text")]
    [InlineData("mermaid")]
    public void ForFenceName_UnknownIsNull(string? info) => Assert.Null(SyntaxLanguages.ForFenceName(info));

    [Theory]
    [InlineData(@"C:\a\README.md", true)]
    [InlineData(@"C:\a\b.Markdown", true)]
    [InlineData(@"C:\a\b.mdx", false)]
    [InlineData(@"C:\a\b.txt", false)]
    public void IsMarkdown(string path, bool expected) => Assert.Equal(expected, PreviewClassifier.IsMarkdown(path));

    // ---- JSON ----

    [Fact]
    public void Json_KeysStringsNumbersConstants()
    {
        var t = Lex(SyntaxLanguages.Json, "{ \"name\": \"FileDock\", \"size\" : -1.5e3, \"ok\": true, \"none\": null }");
        Assert.Contains((0, "\"name\"", SyntaxClass.Key), t);
        Assert.Contains((0, "\"size\"", SyntaxClass.Key), t);
        Assert.Contains((0, "\"FileDock\"", SyntaxClass.String), t);
        Assert.Contains((0, "1.5e3", SyntaxClass.Number), t);
        Assert.Contains((0, "true", SyntaxClass.Keyword), t);
        Assert.Contains((0, "null", SyntaxClass.Keyword), t);
    }

    [Fact]
    public void Json_EscapedQuoteStaysInString()
    {
        var t = Lex(SyntaxLanguages.Json, "[\"a\\\"b\", 1]");
        Assert.Contains((0, "\"a\\\"b\"", SyntaxClass.String), t);
        Assert.Contains((0, "1", SyntaxClass.Number), t);
    }

    // ---- JavaScript / TypeScript ----

    [Fact]
    public void JavaScript_Basics()
    {
        Assert.Equal(SyntaxClass.Keyword, ClassOf(SyntaxLanguages.JavaScript, "const", "const x = 'a'; // c"));
        Assert.Equal(SyntaxClass.String, ClassOf(SyntaxLanguages.JavaScript, "'a'", "const x = 'a'; // c"));
        Assert.Equal(SyntaxClass.Comment, ClassOf(SyntaxLanguages.JavaScript, "// c", "const x = 'a'; // c"));
        Assert.Equal(SyntaxClass.Type, ClassOf(SyntaxLanguages.JavaScript, "Foo", "class Foo extends Bar {}"));
        Assert.Equal(SyntaxClass.Type, ClassOf(SyntaxLanguages.JavaScript, "Bar", "class Foo extends Bar {}"));
        Assert.Equal(SyntaxClass.Type, ClassOf(SyntaxLanguages.JavaScript, "string", "let s: string = $x;"));
        Assert.Empty(Lex(SyntaxLanguages.JavaScript, "$x2 = a1;"));
    }

    [Fact]
    public void JavaScript_TemplateLiteralSpansLines()
    {
        var lines = new[] { "const s = `first", "  second ${x}", "third` + 1;", "let y;" };
        var h = new SyntaxHighlighter(SyntaxLanguages.JavaScript, lines);
        Assert.NotEqual(0, h.StateAt(1));
        var t = Lex(SyntaxLanguages.JavaScript, lines);
        Assert.Contains((0, "`first", SyntaxClass.String), t);
        Assert.Contains((1, "  second ${x}", SyntaxClass.String), t);
        Assert.Contains((2, "third`", SyntaxClass.String), t);
        Assert.Contains((2, "1", SyntaxClass.Number), t);
        Assert.Contains((3, "let", SyntaxClass.Keyword), t);
        Assert.Equal(0, h.StateAt(3));
    }

    [Fact]
    public void JavaScript_BlockCommentSpansLines()
    {
        var t = Lex(SyntaxLanguages.JavaScript, "a /* one", "two", "three */ b = 2");
        Assert.Contains((0, "/* one", SyntaxClass.Comment), t);
        Assert.Contains((1, "two", SyntaxClass.Comment), t);
        Assert.Contains((2, "three */", SyntaxClass.Comment), t);
        Assert.Contains((2, "2", SyntaxClass.Number), t);
    }

    // ---- C# ----

    [Fact]
    public void CSharp_Basics()
    {
        var t = Lex(SyntaxLanguages.CSharp, "#region Foo", "public sealed class Panel : Base { int x = 0x1F; var s = $\"{x}\"; char c = '\\''; }", "#endregion");
        Assert.Contains((0, "#region", SyntaxClass.Keyword), t);
        Assert.Contains((1, "public", SyntaxClass.Keyword), t);
        Assert.Contains((1, "Panel", SyntaxClass.Type), t);
        Assert.Contains((1, "0x1F", SyntaxClass.Number), t);
        Assert.Contains((1, "$\"{x}\"", SyntaxClass.String), t);
        Assert.Contains((1, "'\\''", SyntaxClass.String), t);
        Assert.Contains((2, "#endregion", SyntaxClass.Keyword), t);
    }

    [Fact]
    public void CSharp_VerbatimStringSpansLinesWithDoubledQuotes()
    {
        var t = Lex(SyntaxLanguages.CSharp, "var s = @\"C:\\a", "say \"\"hi\"\" here\";", "int y;");
        Assert.Contains((0, "@\"C:\\a", SyntaxClass.String), t);
        Assert.Contains((1, "say \"\"hi\"\" here\"", SyntaxClass.String), t);
        Assert.Contains((2, "int", SyntaxClass.Keyword), t);
    }

    [Fact]
    public void CSharp_RawStringSpansLines()
    {
        var t = Lex(SyntaxLanguages.CSharp, "var s = \"\"\"", "  { \"a\": 1 } // not a comment", "  \"\"\";", "return;");
        Assert.Contains((1, "  { \"a\": 1 } // not a comment", SyntaxClass.String), t);
        Assert.Contains((2, "  \"\"\"", SyntaxClass.String), t);
        Assert.Contains((3, "return", SyntaxClass.Keyword), t);
    }

    [Fact]
    public void CSharp_UnterminatedStringEndsAtLineEnd()
    {
        var t = Lex(SyntaxLanguages.CSharp, "var s = \"abc", "int y;");
        Assert.Contains((0, "\"abc", SyntaxClass.String), t);
        Assert.Contains((1, "int", SyntaxClass.Keyword), t);
    }

    // ---- C / C++ ----

    [Fact]
    public void Cpp_PreprocessorAndBlockComment()
    {
        var t = Lex(SyntaxLanguages.Cpp, "#include <stdio.h>", "/* a", " b */ static int f(void) { return 1.0f; }");
        Assert.Contains((0, "#include", SyntaxClass.Keyword), t);
        Assert.Contains((0, "<stdio.h>", SyntaxClass.String), t);
        Assert.Contains((1, "/* a", SyntaxClass.Comment), t);
        Assert.Contains((2, " b */", SyntaxClass.Comment), t);
        Assert.Contains((2, "static", SyntaxClass.Keyword), t);
        Assert.Contains((2, "1.0f", SyntaxClass.Number), t);
    }

    // ---- Python ----

    [Fact]
    public void Python_TripleQuotedSpansLines()
    {
        var lines = new[] { "def run(x):", "    s = r'''raw", "    # not comment", "    end'''  # comment", "@decorator", "class A: pass" };
        var t = Lex(SyntaxLanguages.Python, lines);
        Assert.Contains((0, "def", SyntaxClass.Keyword), t);
        Assert.Contains((0, "run", SyntaxClass.Type), t);
        Assert.Contains((1, "r'''raw", SyntaxClass.String), t);
        Assert.Contains((2, "    # not comment", SyntaxClass.String), t);
        Assert.Contains((3, "    end'''", SyntaxClass.String), t);
        Assert.Contains((3, "# comment", SyntaxClass.Comment), t);
        Assert.Contains((4, "@decorator", SyntaxClass.Type), t);
        Assert.Contains((5, "A", SyntaxClass.Type), t);
    }

    [Fact]
    public void Python_PrefixLettersAloneAreIdentifiers()
    {
        var t = Lex(SyntaxLanguages.Python, "rb = f(b)");
        Assert.DoesNotContain(t, x => x.Class == SyntaxClass.String);
    }

    // ---- PowerShell ----

    [Fact]
    public void PowerShell_VariablesOperatorsTypesCmdlets()
    {
        var t = Lex(SyntaxLanguages.PowerShell, "if ($env:Path -eq [string]$null) { Get-ChildItem -Path 'a''b' } # c");
        Assert.Contains((0, "if", SyntaxClass.Keyword), t);
        Assert.Contains((0, "$env:Path", SyntaxClass.Key), t);
        Assert.Contains((0, "-eq", SyntaxClass.Keyword), t);
        Assert.Contains((0, "string", SyntaxClass.Type), t);
        Assert.Contains((0, "Get-ChildItem", SyntaxClass.Type), t);
        Assert.Contains((0, "'a''b'", SyntaxClass.String), t);
        Assert.Contains((0, "# c", SyntaxClass.Comment), t);
        Assert.DoesNotContain(t, x => x.Text == "-Path");
    }

    [Fact]
    public void PowerShell_HereStringAndBlockComment()
    {
        var t = Lex(SyntaxLanguages.PowerShell, "$s = @\"", "  \"@ not yet", "\"@", "<# help", "#>", "exit 1");
        Assert.Contains((0, "@\"", SyntaxClass.String), t);
        Assert.Contains((1, "  \"@ not yet", SyntaxClass.String), t);
        Assert.Contains((2, "\"@", SyntaxClass.String), t);
        Assert.Contains((3, "<# help", SyntaxClass.Comment), t);
        Assert.Contains((4, "#>", SyntaxClass.Comment), t);
        Assert.Contains((5, "exit", SyntaxClass.Keyword), t);
    }

    // ---- シェル・バッチ ----

    [Fact]
    public void Shell_CommentsOnlyAtWordStart()
    {
        var t = Lex(SyntaxLanguages.Shell, "echo a#b $1 ${HOME} \"x $y\" # c", "if [ -f x ]; then exit; fi");
        Assert.Contains((0, "# c", SyntaxClass.Comment), t);
        Assert.DoesNotContain(t, x => x.Text.Contains("#b"));
        Assert.Contains((0, "$1", SyntaxClass.Key), t);
        Assert.Contains((0, "${HOME}", SyntaxClass.Key), t);
        Assert.Contains((0, "\"x $y\"", SyntaxClass.String), t);
        Assert.Contains((1, "then", SyntaxClass.Keyword), t);
    }

    [Fact]
    public void Shell_SingleQuotedSpansLines()
    {
        var t = Lex(SyntaxLanguages.Shell, "x='a", "b' # c");
        Assert.Contains((1, "b'", SyntaxClass.String), t);
        Assert.Contains((1, "# c", SyntaxClass.Comment), t);
    }

    [Fact]
    public void Batch_CommentsLabelsVariables()
    {
        var t = Lex(SyntaxLanguages.Batch, "@echo off", "REM hello", ":: also", ":loop", "set X=%~dp0\\a %%i !Y! \"q %X% r\"", "goto :eof");
        Assert.Contains((0, "echo", SyntaxClass.Keyword), t);
        Assert.Contains((1, "REM hello", SyntaxClass.Comment), t);
        Assert.Contains((2, ":: also", SyntaxClass.Comment), t);
        Assert.Contains((3, ":loop", SyntaxClass.Type), t);
        Assert.Contains((4, "%~dp0", SyntaxClass.Key), t);
        Assert.Contains((4, "%%i", SyntaxClass.Key), t);
        Assert.Contains((4, "!Y!", SyntaxClass.Key), t);
        Assert.Contains((4, "%X%", SyntaxClass.Key), t);
        Assert.Contains((4, "\"q ", SyntaxClass.String), t);
        Assert.Contains((5, "goto", SyntaxClass.Keyword), t);
    }

    // ---- XML / HTML ----

    [Fact]
    public void Markup_TagsAttributesValuesEntities()
    {
        var t = Lex(SyntaxLanguages.Markup, "<?xml version=\"1.0\"?>", "<Grid x:Name=\"Root\" Width=10>a &amp; b</Grid>");
        Assert.Contains((0, "xml", SyntaxClass.Keyword), t);
        Assert.Contains((0, "version", SyntaxClass.Key), t);
        Assert.Contains((0, "\"1.0\"", SyntaxClass.String), t);
        Assert.Contains((1, "Grid", SyntaxClass.Type), t);
        Assert.Contains((1, "x:Name", SyntaxClass.Key), t);
        Assert.Contains((1, "\"Root\"", SyntaxClass.String), t);
        Assert.Contains((1, "10", SyntaxClass.String), t);
        Assert.Contains((1, "&amp;", SyntaxClass.Keyword), t);
        Assert.Equal(2, t.Count(x => x.Text == "Grid"));
    }

    [Fact]
    public void Markup_CommentCDataAndAttributesSpanLines()
    {
        var lines = new[]
        {
            "<!-- one", "two -->", "<a", "  href=\"x", "y\" title='t'>", "<![CDATA[ <not> ", "]]> text", "<b/>",
        };
        var t = Lex(SyntaxLanguages.Markup, lines);
        Assert.Contains((0, "<!--", SyntaxClass.Comment), t);
        Assert.Contains((1, "two -->", SyntaxClass.Comment), t);
        Assert.Contains((3, "href", SyntaxClass.Key), t);
        Assert.Contains((3, "\"x", SyntaxClass.String), t);
        Assert.Contains((4, "y\"", SyntaxClass.String), t);
        Assert.Contains((4, "title", SyntaxClass.Key), t);
        Assert.Contains((5, " <not> ", SyntaxClass.String), t);
        Assert.DoesNotContain(t, x => x.Text == "not");
        Assert.Contains((6, "]]>", SyntaxClass.String), t);
        Assert.Contains((7, "b", SyntaxClass.Type), t);
        Assert.Equal(0, new SyntaxHighlighter(SyntaxLanguages.Markup, lines).StateAt(7));
    }

    // ---- CSS ----

    [Fact]
    public void Css_SelectorsPropertiesValues()
    {
        var t = Lex(SyntaxLanguages.Css, "@media screen {", "  .item, #main > a:hover {", "    color: #fff !important; margin: -10px 50%;", "    --gap: 2em;", "  }", "}");
        Assert.Contains((0, "@media", SyntaxClass.Keyword), t);
        Assert.Contains((1, ".item", SyntaxClass.Type), t);
        Assert.Contains((2, "color", SyntaxClass.Key), t);
        Assert.Contains((2, "#fff", SyntaxClass.Number), t);
        Assert.Contains((2, "!important", SyntaxClass.Keyword), t);
        Assert.Contains((2, "-10px", SyntaxClass.Number), t);
        Assert.Contains((2, "50%", SyntaxClass.Number), t);
        Assert.Contains((3, "--gap", SyntaxClass.Key), t);
    }

    [Fact]
    public void Css_DepthAndCommentCarryOver()
    {
        var lines = new[] { "a {", "  /* x", "  y */ color: red;", "}", "b { }" };
        var h = new SyntaxHighlighter(SyntaxLanguages.Css, lines);
        Assert.Equal(0, h.StateAt(0));
        Assert.Equal(2, h.StateAt(1)); // 深さ 1
        Assert.Equal(3, h.StateAt(2)); // 深さ 1 + コメントの中
        Assert.Equal(0, h.StateAt(4));
        var t = Lex(SyntaxLanguages.Css, lines);
        Assert.Contains((2, "color", SyntaxClass.Key), t);
        Assert.Contains((4, "b", SyntaxClass.Type), t);
    }

    // ---- YAML ----

    [Fact]
    public void Yaml_KeysValuesComments()
    {
        var t = Lex(SyntaxLanguages.Yaml, "---", "name: FileDock # app", "- version: 1.2", "  enabled: true", "  \"quoted key\": 'v'", "  list: [a, 2, {k: v}]", "  ref: *anchor");
        Assert.Contains((0, "---", SyntaxClass.Keyword), t);
        Assert.Contains((1, "name", SyntaxClass.Key), t);
        Assert.Contains((1, "FileDock", SyntaxClass.String), t);
        Assert.Contains((1, "# app", SyntaxClass.Comment), t);
        Assert.Contains((2, "version", SyntaxClass.Key), t);
        Assert.Contains((2, "1.2", SyntaxClass.Number), t);
        Assert.Contains((3, "true", SyntaxClass.Keyword), t);
        Assert.Contains((4, "\"quoted key\"", SyntaxClass.Key), t);
        Assert.Contains((4, "'v'", SyntaxClass.String), t);
        Assert.Contains((5, "2", SyntaxClass.Number), t);
        Assert.Contains((5, "k", SyntaxClass.Key), t);
        Assert.Contains((6, "*anchor", SyntaxClass.Type), t);
    }

    [Fact]
    public void Yaml_BlockScalarUntilDedent()
    {
        var lines = new[] { "run: |", "  echo a: b", "", "  # still text", "next: 1" };
        var t = Lex(SyntaxLanguages.Yaml, lines);
        Assert.Contains((1, "echo a: b", SyntaxClass.String), t);
        Assert.Contains((3, "# still text", SyntaxClass.String), t);
        Assert.Contains((4, "next", SyntaxClass.Key), t);
        Assert.Contains((4, "1", SyntaxClass.Number), t);
        Assert.NotEqual(0, new SyntaxHighlighter(SyntaxLanguages.Yaml, lines).StateAt(1));
    }

    // ---- INI / TOML ----

    [Fact]
    public void Ini_SectionsKeysValues()
    {
        var t = Lex(SyntaxLanguages.Ini, "; c", "[section]", "key = value ; tail", "n=42", "flag = true", "[[array]]", "date = 1979-05-27T07:32:00Z");
        Assert.Contains((0, "; c", SyntaxClass.Comment), t);
        Assert.Contains((1, "[section]", SyntaxClass.Type), t);
        Assert.Contains((2, "key", SyntaxClass.Key), t);
        Assert.Contains((2, "; tail", SyntaxClass.Comment), t);
        Assert.Contains((3, "42", SyntaxClass.Number), t);
        Assert.Contains((4, "true", SyntaxClass.Keyword), t);
        Assert.Contains((5, "[[array]]", SyntaxClass.Type), t);
        Assert.Contains((6, "1979-05-27T07:32:00Z", SyntaxClass.Number), t);
    }

    [Fact]
    public void Toml_MultilineStrings()
    {
        var t = Lex(SyntaxLanguages.Ini, "s = \"\"\"", "a = not key", "\"\"\" # c", "x = '''one", "two'''");
        Assert.Contains((1, "a = not key", SyntaxClass.String), t);
        Assert.Contains((2, "\"\"\"", SyntaxClass.String), t);
        Assert.Contains((2, "# c", SyntaxClass.Comment), t);
        Assert.Contains((4, "two'''", SyntaxClass.String), t);
    }

    // ---- Markdown ----

    [Fact]
    public void Markdown_HeadingsListsCodeLinks()
    {
        var t = Lex(SyntaxLanguages.Markdown, "# Title", "- [x] done `code` and [link](https://e.com/a)", "> quote", "1. first", "---", "<!-- c -->");
        Assert.Contains((0, "# Title", SyntaxClass.Keyword), t);
        Assert.Contains((1, "-", SyntaxClass.Keyword), t);
        Assert.Contains((1, "[x]", SyntaxClass.Keyword), t);
        Assert.Contains((1, "`code`", SyntaxClass.String), t);
        Assert.Contains((1, "https://e.com/a", SyntaxClass.Type), t);
        Assert.Contains((2, ">", SyntaxClass.Comment), t);
        Assert.Contains((3, "1.", SyntaxClass.Keyword), t);
        Assert.Contains((4, "---", SyntaxClass.Comment), t);
        Assert.Contains((5, "<!-- c -->", SyntaxClass.Comment), t);
    }

    [Fact]
    public void Markdown_FenceAndCommentSpanLines()
    {
        var lines = new[] { "```csharp", "# not heading", "```", "<!--", "# hidden", "-->", "# Heading" };
        var t = Lex(SyntaxLanguages.Markdown, lines);
        Assert.Contains((0, "```", SyntaxClass.Comment), t);
        Assert.Contains((0, "csharp", SyntaxClass.Keyword), t);
        Assert.DoesNotContain(t, x => x.Line == 1);
        Assert.Contains((2, "```", SyntaxClass.Comment), t);
        Assert.Contains((4, "# hidden", SyntaxClass.Comment), t);
        Assert.Contains((6, "# Heading", SyntaxClass.Keyword), t);
    }

    // ---- SQL ----

    [Fact]
    public void Sql_KeywordsIgnoreCaseAndMultilineString()
    {
        var t = Lex(SyntaxLanguages.Sql, "SELECT name FROM t WHERE x = 'a", "b''c' -- note", "/* x */ select 1;");
        Assert.Contains((0, "SELECT", SyntaxClass.Keyword), t);
        Assert.Contains((0, "FROM", SyntaxClass.Keyword), t);
        Assert.Contains((0, "'a", SyntaxClass.String), t);
        Assert.Contains((1, "b''c'", SyntaxClass.String), t);
        Assert.Contains((1, "-- note", SyntaxClass.Comment), t);
        Assert.Contains((2, "select", SyntaxClass.Keyword), t);
        Assert.Contains((2, "1", SyntaxClass.Number), t);
    }

    // ---- 共通の約束 ----

    public static IEnumerable<object[]> AllLexers() =>
    [
        [nameof(SyntaxLanguages.Json)], [nameof(SyntaxLanguages.JavaScript)], [nameof(SyntaxLanguages.CSharp)], [nameof(SyntaxLanguages.Cpp)],
        [nameof(SyntaxLanguages.Python)], [nameof(SyntaxLanguages.PowerShell)], [nameof(SyntaxLanguages.Shell)], [nameof(SyntaxLanguages.Sql)],
        [nameof(SyntaxLanguages.Markup)], [nameof(SyntaxLanguages.Css)], [nameof(SyntaxLanguages.Yaml)], [nameof(SyntaxLanguages.Ini)],
        [nameof(SyntaxLanguages.Batch)], [nameof(SyntaxLanguages.Markdown)],
    ];

    /// <summary>どんな入力でも、範囲は行の中に収まり、空でなく、左から順に重ならない（描画で範囲外にならないように）。</summary>
    [Theory]
    [MemberData(nameof(AllLexers))]
    public void Spans_AreOrderedNonOverlappingAndInBounds(string name)
    {
        var lexer = (ISyntaxLexer)typeof(SyntaxLanguages).GetField(name)!.GetValue(null)!;
        var random = new Random(1234);
        const string alphabet = "abcXYZ019 \t_-.,:;=#@$%!&*<>/\\\"'`()[]{}|~?+^\u3042";
        var lines = new List<string>
        {
            "", " ", "\"", "'", "`", "/*", "*/", "<!--", "-->", "<", ">", "<a", "\"\"\"", "'''", "@\"", "\"@", "${", "%", "!", "#", "[", "]]>", "- ",
            "key:", "key: |", "```", "~~~", "<![CDATA[", "\\", "x = \"\\", "0x", "1e", ".5", "-1", "%~", "%%", "@'", "<#", "#>",
        };
        for (var i = 0; i < 400; i++)
        {
            var length = random.Next(0, 40);
            lines.Add(new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray()));
        }
        var h = new SyntaxHighlighter(lexer, lines);
        for (var i = 0; i < lines.Count; i++)
        {
            var end = 0;
            foreach (var s in h.SpansOf(i))
            {
                Assert.True(s.Length > 0, $"{name} 行 {i} '{lines[i]}': 空の範囲");
                Assert.True(s.Start >= end, $"{name} 行 {i} '{lines[i]}': 重なり・逆順 {s}");
                Assert.True(s.Start + s.Length <= lines[i].Length, $"{name} 行 {i} '{lines[i]}': 行の外 {s}");
                Assert.NotEqual(SyntaxClass.None, s.Class);
                end = s.Start + s.Length;
            }
        }
    }

    [Fact]
    public void Highlighter_Cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => new SyntaxHighlighter(SyntaxLanguages.CSharp, ["a"], cts.Token));
    }

    [Fact]
    public void Highlighter_LargeFileIsFast()
    {
        // 上限（20,000 行）の C# を全行の状態まで求めても十分速い
        var lines = Enumerable.Range(0, 20_000).Select(i => i % 50 == 0 ? "/* block" : i % 50 == 1 ? "end */ var s = @\"x\";" : $"    public int Value{i} {{ get; set; }} // {i}").ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var h = new SyntaxHighlighter(SyntaxLanguages.CSharp, lines);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
        Assert.Equal(1, h.StateAt(1));
        Assert.Equal(0, h.StateAt(2));
    }
}
