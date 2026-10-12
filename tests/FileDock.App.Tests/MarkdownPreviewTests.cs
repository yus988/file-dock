using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using FileDock.App.Views;

namespace FileDock.App.Tests;

/// <summary>Markdown のプレビュー（DESIGN 4.14）: リンクの行き先と、FlowDocument の組み立て。</summary>
public sealed class MarkdownPreviewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));

    public MarkdownPreviewTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "docs", "my dir"));
        File.WriteAllText(Path.Combine(_dir, "docs", "my dir", "a b.md"), "# x");
        File.WriteAllBytes(Path.Combine(_dir, "pic.png"), [0x89, 0x50, 0x4E, 0x47]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
    }

    [Theory]
    [InlineData("https://example.com/a?b=1#c", nameof(MarkdownLinkKind.External))]
    [InlineData("http://example.com", nameof(MarkdownLinkKind.External))]
    [InlineData("mailto:someone@example.com", nameof(MarkdownLinkKind.External))]
    [InlineData("#heading", nameof(MarkdownLinkKind.None))]
    [InlineData("javascript:alert(1)", nameof(MarkdownLinkKind.None))]
    [InlineData("file:///C:/Windows/notepad.exe", nameof(MarkdownLinkKind.None))]
    [InlineData("", nameof(MarkdownLinkKind.None))]
    [InlineData(null, nameof(MarkdownLinkKind.None))]
    [InlineData("docs/my%20dir/a%20b.md#part", nameof(MarkdownLinkKind.LocalFile))]
    [InlineData("./docs/my dir", nameof(MarkdownLinkKind.LocalFolder))]
    [InlineData("/pic.png", nameof(MarkdownLinkKind.LocalFile))]
    [InlineData("missing.md", nameof(MarkdownLinkKind.None))]
    [InlineData("bad<>|name", nameof(MarkdownLinkKind.None))]
    public void Resolve_Kinds(string? url, string expected) => Assert.Equal(expected, MarkdownLinks.Resolve(url, _dir).Kind.ToString());

    [Fact]
    public void Resolve_LocalFileGivesFullPath()
    {
        var (kind, target) = MarkdownLinks.Resolve("docs/my%20dir/a%20b.md?x", _dir);
        Assert.Equal(MarkdownLinkKind.LocalFile, kind);
        Assert.Equal(Path.Combine(_dir, "docs", "my dir", "a b.md"), target);
    }

    [Fact]
    public void Render_BuildsBlocksAndLinksAndImages()
    {
        const string text = """
            ---
            title: front matter
            ---
            # Title

            Some *em* **bold** ~~gone~~ `code` [site](https://example.com) and <https://auto.example>.

            - [x] done
            - [ ] todo

            1. one
            2. two

            > quote

            ```csharp
            var x = 1; // c
            ```

            | A | B |
            |:--|--:|
            | 1 | 2 |

            ---

            ![local](pic.png)

            Inline ![remote](https://example.com/x.png) image.
            """;
        RunSta(() =>
        {
            var opened = new List<string>();
            var renderer = new MarkdownFlowRenderer(_dir, opened.Add);
            var doc = renderer.Render(MarkdownFlowRenderer.Parse(text));
            var blocks = doc.Blocks.ToList();

            // 前付け（YAML）は出さない。先頭は見出し
            var heading = Assert.IsType<Paragraph>(blocks[0]);
            Assert.Equal("Title", new TextRange(heading.ContentStart, heading.ContentEnd).Text);
            Assert.True(heading.FontSize > doc.FontSize);

            var all = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Assert.DoesNotContain("front matter", all);
            // \u30bf\u30b9\u30af\u306f\u30c1\u30a7\u30c3\u30af\u30dc\u30c3\u30af\u30b9\u306e\u30a2\u30a4\u30b3\u30f3\uff08\u6e08 / \u672a\uff09
            Assert.Contains("\ue73a done", all);
            Assert.Contains("\ue739 todo", all);
            Assert.Contains("[画像: remote]", all);

            var lists = blocks.OfType<List>().ToList();
            Assert.Equal(2, lists.Count);
            Assert.Equal(TextMarkerStyle.None, lists[0].MarkerStyle);
            Assert.Equal(TextMarkerStyle.Decimal, lists[1].MarkerStyle);
            Assert.Single(blocks.OfType<Section>());
            Assert.Single(blocks.OfType<Table>());

            // コードブロックは色付けした Run に分かれる
            var code = blocks.OfType<Paragraph>().Single(p => new TextRange(p.ContentStart, p.ContentEnd).Text.Contains("var x"));
            Assert.True(code.Inlines.OfType<Run>().Count() >= 4);

            // ローカルの画像は読み込み待ちに、リモートは取りに行かない
            var pending = Assert.Single(renderer.PendingImages);
            Assert.Equal(Path.Combine(_dir, "pic.png"), pending.Path);
            Assert.IsType<BlockUIContainer>(blocks.Single(b => b is BlockUIContainer { Child: Image }));

            // リンクを押すと URL を渡す
            var links = Descendants(doc).OfType<Hyperlink>().ToList();
            Assert.Equal(2, links.Count);
            foreach (var link in links) link.DoClick();
            Assert.Equal(["https://example.com", "https://auto.example"], opened);
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException("STA のテストが失敗: " + failure);
    }
}
