using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FileDock.Core.Preview;
using FileDock.Core.Preview.Syntax;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Block = System.Windows.Documents.Block;
using Inline = System.Windows.Documents.Inline;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using WpfList = System.Windows.Documents.List;
using WpfTable = System.Windows.Documents.Table;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;

namespace FileDock.App.Views;

/// <summary>
/// Markdown のプレビュー（DESIGN 4.14）: Markdig の構文木を WPF の FlowDocument に組み立てる。
/// 色はすべてテーマのリソースの参照（SetResourceReference）なので、テーマを切り替えると追従する。
/// 画像はローカルのファイルだけ（読み込みは呼び出し側が PendingImages を UI スレッド外で読む）。リモートの画像は取りに行かず代替テキストを出す。
/// </summary>
internal sealed class MarkdownFlowRenderer
{
    private const double BaseFontSize = 14;
    private const double CodeFontSize = 13;
    // 1 つの文書で読み込む画像の上限（超えたら代替テキスト）
    private const int MaxImages = 100;

    public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .UseYamlFrontMatter()
        .Build();

    private readonly string _baseDirectory;
    private readonly Action<string> _openLink;
    private int _listDepth;

    /// <param name="baseDirectory">相対リンク・画像の基準（Markdown のファイルのフォルダ）。</param>
    /// <param name="openLink">リンクを押したときに URL を渡す先。</param>
    public MarkdownFlowRenderer(string baseDirectory, Action<string> openLink)
    {
        _baseDirectory = baseDirectory;
        _openLink = openLink;
    }

    /// <summary>UI スレッド外で呼んでよい。</summary>
    public static MarkdownDocument Parse(string text) => Markdown.Parse(text, Pipeline);

    /// <summary>読み込み待ちの画像（Image と、そのファイルのフルパス）。Render の後に読み込む。</summary>
    public List<(Image Image, string Path)> PendingImages { get; } = [];

    public FlowDocument Render(MarkdownDocument document)
    {
        var flow = new FlowDocument
        {
            FontSize = BaseFontSize,
            PagePadding = new Thickness(16, 12, 16, 16),
            TextAlignment = TextAlignment.Left,
            IsHyphenationEnabled = false,
            IsOptimalParagraphEnabled = false,
        };
        flow.SetResourceReference(FlowDocument.FontFamilyProperty, "UiFont");
        flow.SetResourceReference(FlowDocument.ForegroundProperty, "TextBrush");
        flow.SetResourceReference(FlowDocument.BackgroundProperty, "ContentBackgroundBrush");
        AddBlocks(document, flow.Blocks);
        // 先頭の見出しの上の余白は要らない
        if (flow.Blocks.FirstBlock is { } first) first.Margin = new Thickness(0, 0, first.Margin.Right, first.Margin.Bottom);
        return flow;
    }

    // ---- ブロック ----

    private void AddBlocks(ContainerBlock container, BlockCollection target)
    {
        foreach (var block in container)
        {
            if (RenderBlock(block) is { } rendered) target.Add(rendered);
        }
    }

    private Block? RenderBlock(Markdig.Syntax.Block block) => block switch
    {
        // 前付け（YAML。CodeBlock の一種）・リンクの参照の定義は出さない
        YamlFrontMatterBlock or LinkReferenceDefinitionGroup or BlankLineBlock => null,
        HeadingBlock heading => Heading(heading),
        // 1 枚の画像だけの段落は、幅いっぱいまでの画像のブロック
        ParagraphBlock paragraph when SingleImage(paragraph) is { } image => (Block?)ImageBlock(image) ?? ParagraphOf(paragraph.Inline),
        ParagraphBlock paragraph => ParagraphOf(paragraph.Inline),
        CodeBlock code => CodeBlockOf(code),
        ListBlock list => ListOf(list),
        QuoteBlock quote => Quote(quote),
        ThematicBreakBlock => Rule(),
        MdTable table => TableOf(table),
        HtmlBlock html => Html(html),
        ContainerBlock other => SectionOf(other),
        LeafBlock leaf when leaf.Inline is not null => ParagraphOf(leaf.Inline),
        _ => null,
    };

    private Paragraph Heading(HeadingBlock heading)
    {
        var size = heading.Level switch
        {
            1 => 24.0,
            2 => 20.0,
            3 => 17.0,
            4 => 15.0,
            _ => BaseFontSize,
        };
        var p = new Paragraph
        {
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, heading.Level <= 2 ? 18 : 14, 0, 8),
        };
        if (heading.Level <= 2)
        {
            p.BorderThickness = new Thickness(0, 0, 0, 1);
            p.Padding = new Thickness(0, 0, 0, 4);
            p.SetResourceReference(Paragraph.BorderBrushProperty, "SeparatorBrush");
        }
        AddInlines(heading.Inline, p.Inlines);
        return p;
    }

    private Paragraph ParagraphOf(ContainerInline? inline)
    {
        // リストの中は詰める
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, _listDepth > 0 ? 3 : 10) };
        AddInlines(inline, p.Inlines);
        return p;
    }

    private Paragraph CodeBlockOf(CodeBlock code)
    {
        var p = new Paragraph
        {
            FontSize = CodeFontSize,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        p.SetResourceReference(Paragraph.FontFamilyProperty, "MonoFont");
        p.SetResourceReference(Paragraph.BackgroundProperty, "MarkdownCodeBackgroundBrush");
        var lines = new List<string>(code.Lines.Count);
        for (var i = 0; i < code.Lines.Count; i++) lines.Add(code.Lines.Lines[i].Slice.ToString());
        var lexer = code is FencedCodeBlock fenced ? SyntaxLanguages.ForFenceName(fenced.Info) : null;
        var highlighter = lexer is null ? null : new SyntaxHighlighter(lexer, lines);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) p.Inlines.Add(new LineBreak());
            AddCodeLine(p.Inlines, lines[i], highlighter?.SpansOf(i) ?? []);
        }
        return p;
    }

    private static void AddCodeLine(InlineCollection target, string line, IReadOnlyList<SyntaxSpan> spans)
    {
        var at = 0;
        foreach (var span in spans)
        {
            if (span.Start > at) target.Add(new Run(line[at..span.Start]));
            var run = new Run(line.Substring(span.Start, span.Length));
            if (SyntaxBrushKey(span.Class) is { } key) run.SetResourceReference(TextElement.ForegroundProperty, key);
            target.Add(run);
            at = span.Start + span.Length;
        }
        if (at < line.Length) target.Add(new Run(line[at..]));
    }

    private static string? SyntaxBrushKey(SyntaxClass cls) => cls switch
    {
        SyntaxClass.Comment => "SyntaxCommentBrush",
        SyntaxClass.String => "SyntaxStringBrush",
        SyntaxClass.Number => "SyntaxNumberBrush",
        SyntaxClass.Keyword => "SyntaxKeywordBrush",
        SyntaxClass.Type => "SyntaxTypeBrush",
        SyntaxClass.Key => "SyntaxKeyBrush",
        _ => null,
    };

    private WpfList ListOf(ListBlock block)
    {
        var tasks = block.All(item => item is ListItemBlock { Count: > 0 } li && li[0] is ParagraphBlock { Inline.FirstChild: TaskList });
        var list = new WpfList
        {
            MarkerStyle = tasks ? TextMarkerStyle.None : block.IsOrdered ? TextMarkerStyle.Decimal : _listDepth == 0 ? TextMarkerStyle.Disc : TextMarkerStyle.Circle,
            Padding = new Thickness(tasks ? 4 : 24, 0, 0, 0),
            Margin = new Thickness(0, 0, 0, _listDepth > 0 ? 3 : 10),
        };
        if (block.IsOrdered && int.TryParse(block.OrderedStart, out var start) && start > 0) list.StartIndex = start;
        _listDepth++;
        foreach (var item in block)
        {
            if (item is not ListItemBlock itemBlock) continue;
            var li = new ListItem();
            AddBlocks(itemBlock, li.Blocks);
            list.ListItems.Add(li);
        }
        _listDepth--;
        return list;
    }

    private Section Quote(QuoteBlock quote)
    {
        var section = new Section
        {
            Padding = new Thickness(12, 2, 0, 2),
            Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(3, 0, 0, 0),
        };
        section.SetResourceReference(Section.BorderBrushProperty, "MarkdownQuoteBorderBrush");
        section.SetResourceReference(Section.ForegroundProperty, "SecondaryTextBrush");
        AddBlocks(quote, section.Blocks);
        if (section.Blocks.LastBlock is { } last) last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
        return section;
    }

    private static BlockUIContainer Rule()
    {
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "SeparatorBrush");
        return new BlockUIContainer(line) { Margin = new Thickness(0, 6, 0, 16) };
    }

    private WpfTable TableOf(MdTable table)
    {
        var result = new WpfTable { CellSpacing = 0, BorderThickness = new Thickness(1, 1, 0, 0), Margin = new Thickness(0, 0, 0, 12) };
        result.SetResourceReference(WpfTable.BorderBrushProperty, "GridLineBrush");
        var columns = Math.Max(1, table.ColumnDefinitions.Count);
        for (var i = 0; i < columns; i++) result.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var rowBlock in table)
        {
            if (rowBlock is not MdTableRow row) continue;
            var tr = new WpfTableRow();
            if (row.IsHeader)
            {
                tr.FontWeight = FontWeights.SemiBold;
                tr.SetResourceReference(WpfTableRow.BackgroundProperty, "MarkdownTableHeaderBrush");
            }
            foreach (var cellBlock in row)
            {
                if (cellBlock is not MdTableCell cell) continue;
                var tc = new WpfTableCell { BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(8, 4, 8, 4) };
                tc.SetResourceReference(WpfTableCell.BorderBrushProperty, "GridLineBrush");
                var column = cell.ColumnIndex >= 0 && cell.ColumnIndex < table.ColumnDefinitions.Count ? table.ColumnDefinitions[cell.ColumnIndex] : null;
                tc.TextAlignment = column?.Alignment switch
                {
                    TableColumnAlign.Center => TextAlignment.Center,
                    TableColumnAlign.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };
                _listDepth++;
                AddBlocks(cell, tc.Blocks);
                _listDepth--;
                foreach (var b in tc.Blocks) b.Margin = new Thickness(0);
                tr.Cells.Add(tc);
            }
            group.Rows.Add(tr);
        }
        result.RowGroups.Add(group);
        return result;
    }

    /// <summary>HTML のブロック: コメントは出さない。それ以外は書いたままを薄く等幅で出す（解釈はしない）。</summary>
    private static Paragraph? Html(HtmlBlock html)
    {
        if (html.Type == HtmlBlockType.Comment) return null;
        var p = new Paragraph { FontSize = CodeFontSize, Margin = new Thickness(0, 0, 0, 10) };
        p.SetResourceReference(Paragraph.FontFamilyProperty, "MonoFont");
        p.SetResourceReference(Paragraph.ForegroundProperty, "HintTextBrush");
        for (var i = 0; i < html.Lines.Count; i++)
        {
            if (i > 0) p.Inlines.Add(new LineBreak());
            p.Inlines.Add(new Run(html.Lines.Lines[i].Slice.ToString()));
        }
        return p;
    }

    private Section SectionOf(ContainerBlock container)
    {
        var section = new Section();
        AddBlocks(container, section.Blocks);
        return section;
    }

    // ---- インライン ----

    private void AddInlines(ContainerInline? container, InlineCollection target)
    {
        if (container is null) return;
        foreach (var inline in container)
        {
            if (RenderInline(inline) is { } rendered) target.Add(rendered);
        }
    }

    private Inline? RenderInline(Markdig.Syntax.Inlines.Inline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                return new Run(literal.Content.ToString());
            case EmphasisInline emphasis:
            {
                var span = new Span();
                if (emphasis.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeights.Bold;
                else span.FontStyle = FontStyles.Italic;
                AddInlines(emphasis, span.Inlines);
                return span;
            }
            case CodeInline code:
            {
                var run = new Run(code.Content) { FontSize = CodeFontSize };
                run.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
                run.SetResourceReference(TextElement.BackgroundProperty, "MarkdownCodeBackgroundBrush");
                return run;
            }
            case LineBreakInline lineBreak:
                return lineBreak.IsHard ? new LineBreak() : new Run(" ");
            case LinkInline { IsImage: true } image:
                return InlineImage(image);
            case LinkInline link:
            {
                var hyperlink = Link(link.Url);
                AddInlines(link, hyperlink.Inlines);
                return hyperlink;
            }
            case AutolinkInline autolink:
            {
                var hyperlink = Link(autolink.IsEmail ? "mailto:" + autolink.Url : autolink.Url);
                hyperlink.Inlines.Add(new Run(autolink.Url));
                return hyperlink;
            }
            case HtmlEntityInline entity:
                return new Run(entity.Transcoded.ToString());
            case HtmlInline html:
                // <br> だけは改行。ほかのタグは出さない
                return html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase) ? new LineBreak() : null;
            case TaskList task:
            {
                // チェックボックスのアイコン（済 = アクセントの色）
                var box = new Run(task.Checked ? "" : "");
                box.SetResourceReference(TextElement.FontFamilyProperty, "GlyphFont");
                box.SetResourceReference(TextElement.ForegroundProperty, task.Checked ? "AccentBrush" : "SecondaryTextBrush");
                return box;
            }
            case ContainerInline other:
            {
                var span = new Span();
                AddInlines(other, span.Inlines);
                return span;
            }
            default:
                return null;
        }
    }

    private Hyperlink Link(string? url)
    {
        var hyperlink = new Hyperlink { ToolTip = string.IsNullOrEmpty(url) ? null : url };
        hyperlink.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        if (!string.IsNullOrEmpty(url)) hyperlink.Click += (_, _) => _openLink(url);
        return hyperlink;
    }

    // ---- 画像 ----

    private static LinkInline? SingleImage(ParagraphBlock paragraph)
    {
        LinkInline? image = null;
        for (var inline = paragraph.Inline?.FirstChild; inline is not null; inline = inline.NextSibling)
        {
            if (inline is LinkInline { IsImage: true } link && image is null) image = link;
            else if (!(inline is LiteralInline literal && literal.Content.IsEmptyOrWhitespace())) return null;
        }
        return image;
    }

    private BlockUIContainer? ImageBlock(LinkInline link)
    {
        if (LocalImage(link) is not { } image) return null;
        image.HorizontalAlignment = HorizontalAlignment.Left;
        return new BlockUIContainer(image) { Margin = new Thickness(0, 0, 0, 12) };
    }

    private Inline InlineImage(LinkInline link)
    {
        if (LocalImage(link) is { } image)
        {
            image.MaxHeight = 400;
            return new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Bottom };
        }
        // リモート・見つからない画像は取りに行かず、代替テキストを出す
        var alt = AltText(link);
        var run = new Run(alt.Length > 0 ? $"[画像: {alt}]" : "[画像]") { FontStyle = FontStyles.Italic };
        run.SetResourceReference(TextElement.ForegroundProperty, "HintTextBrush");
        return run;
    }

    /// <summary>ローカルにある画像のファイルなら、読み込み待ちの Image を作る。</summary>
    private Image? LocalImage(LinkInline link)
    {
        if (PendingImages.Count >= MaxImages) return null;
        var (kind, path) = MarkdownLinks.Resolve(link.Url, _baseDirectory);
        if (kind != MarkdownLinkKind.LocalFile || PreviewClassifier.FromExtension(path) != PreviewKind.Image) return null;
        var alt = AltText(link);
        var image = new Image
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            ToolTip = alt.Length > 0 ? alt : null,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        PendingImages.Add((image, path));
        return image;
    }

    private static string AltText(LinkInline link)
    {
        var parts = new List<string>();
        foreach (var d in link.Descendants<LiteralInline>()) parts.Add(d.Content.ToString());
        return string.Concat(parts).Trim();
    }
}
