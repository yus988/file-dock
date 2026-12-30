using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings;
using MiruDock.Office.Text;
using MiruDock.Office.Words.Figures;
using MiruDock.Office.Words.Formats;

namespace MiruDock.Office.Words.Reading;

/// <summary>部品（本文・ヘッダー・脚注など）の中の段落と表を読む。番号は文書の順に数えるので、本文から順に 1 回だけ読む。</summary>
internal sealed partial class BodyReader(WordDocument document, DrawingScope scope, NoteNumbers? notes = null)
{
    // 入れ子（表の中の表・構造化タグの中の構造化タグなど）の上限
    private const int MaxDepth = 120;
    private const int MaxTableDepth = 20;

    private readonly StyleSheet _styles = document.Styles;

    public WordDocument Document => document;

    public DrawingScope Scope => scope;

    private readonly HashSet<string> _diagrams = [];

    /// <summary>SmartArt の部品を、本文に出てきた順に 1 つずつ割り当てる（図と部品を直接つなぐ番号が、図の側に無い）。</summary>
    public bool TakeDiagram(string part) => _diagrams.Add(part);

    /// <summary>本文を、セクションに分けて読む。</summary>
    public List<Section> ReadSections(XElement? body)
    {
        var sections = new List<Section>();
        var blocks = new List<Block>();
        SectionFormat? format = null;
        ReadInto(blocks, body, BlockContext.Body, 0, properties =>
        {
            format = SectionFormat.Read(properties, format);
            sections.Add(new Section(format, blocks));
            return blocks = [];
        });
        if (blocks.Count > 0 || sections.Count == 0) sections.Add(new Section(SectionFormat.Read(body?.Child("sectPr"), format), blocks));
        return sections;
    }

    public List<Block> ReadBlocks(XElement? container, BlockContext context, int depth = 0)
    {
        var result = new List<Block>();
        ReadInto(result, container, context, depth, null);
        return result;
    }

    /// <param name="endSection">段落にセクションの終わりが付いていたとき。続きを入れる先を返す。</param>
    private List<Block> ReadInto(List<Block> target, XElement? container, BlockContext context, int depth, Func<XElement, List<Block>>? endSection)
    {
        if (container is null || depth > MaxDepth) return target;
        foreach (var item in container.Elements())
        {
            document.Cancellation.ThrowIfCancellationRequested();
            switch (item.Name.LocalName)
            {
                case "p":
                    var paragraph = ReadParagraph(item, context, depth);
                    if (paragraph is not null)
                    {
                        if (target.Count > 0 && target[^1] is ParagraphBlock { JoinsNext: true } first)
                        {
                            paragraph = Join(first, paragraph);
                            target.RemoveAt(target.Count - 1);
                        }
                        target.Add(paragraph);
                    }
                    if (endSection is null || item.Child("pPr")?.Child("sectPr") is not { } section) break;
                    if (paragraph is not null) paragraph.EndsSection = true;
                    target = endSection(section);
                    break;
                case "tbl":
                    if (context.TableDepth < MaxTableDepth && ReadTable(item, context, depth + 1) is { } table) target.Add(table);
                    break;
                case "sdt":
                    target = ReadInto(target, item.Child("sdtContent"), context, depth + 1, endSection);
                    break;
                case "customXml" or "smartTag" or "ins" or "moveTo":
                    target = ReadInto(target, item, context, depth + 1, endSection);
                    break;
                case "oMathPara" or "oMath":
                    if (ReadParagraph(new XElement(item.Name.Namespace + "p", new XElement(item)), context, depth) is { } math) target.Add(math);
                    break;
            }
        }
        return target;
    }

    private static ParagraphBlock Join(ParagraphBlock first, ParagraphBlock second)
    {
        // 前の空きと字下げは前の段落、行間と後ろの空きは後の段落の書式になる
        var format = first.Format with { After = second.Format.After, AfterAuto = second.Format.AfterAuto, AfterLines = second.Format.AfterLines, Line = second.Format.Line, LineRule = second.Format.LineRule };
        var joined = new ParagraphBlock(format, first.Style, second.Mark)
        {
            HasEastAsianMark = second.HasEastAsianMark, Left = first.Left, Right = first.Right, FirstLine = first.FirstLine, HasFields = first.HasFields || second.HasFields, PositionTabs = first.PositionTabs ?? second.PositionTabs, JoinsNext = second.JoinsNext,
        };
        joined.Inlines.AddRange(first.Inlines);
        joined.Inlines.AddRange(second.Inlines);
        return joined;
    }

    private ParagraphBlock? ReadParagraph(XElement p, BlockContext context, int depth)
    {
        var properties = p.Child("pPr");
        var styleId = properties.Val("pStyle");
        var style = _styles.ParagraphStyle(styleId);
        var direct = _styles.ReadParagraph(properties);
        var format = ParagraphFormat.Over(ParagraphFormat.Over(_styles.DefaultParagraph, context.Paragraph), style.Paragraph);

        var numberId = direct.NumberingId ?? style.Paragraph.NumberingId;
        NumberLevel? number = null;
        var level = 0;
        if (numberId is > 0)
        {
            level = direct.Level ?? (direct.NumberingId is null ? style.Paragraph.Level : null) ?? 0;
            number = _styles.Numbering.Level(numberId.Value, level);
            // 段落に直接付けた番号の字下げは、スタイルの字下げより強い
            if (number is not null && (direct.NumberingId is not null || direct.Level is not null)) format = ParagraphFormat.Over(format, number.Paragraph);
        }
        format = ParagraphFormat.Over(format, direct);

        // 太字などの打ち消し合いは、表・段落・文字のスタイルの間だけで起きる
        var styleRun = RunFormat.OverStyle(context.Run, style.Run);
        var markFormat = Resolve(styleRun, properties?.Child("rPr"));
        var onDark = format.Shade is { A: > 0 } shade ? WordColors.IsDark(shade) : context.OnDark;
        var paragraph = new ParagraphBlock(format, styleId ?? _styles.DefaultParagraphStyle, _styles.ToCharStyle(markFormat, onDark)) { HasEastAsianMark = markFormat.IsEastAsianLanguage == true };
        ReadInlines(p, new RunState(paragraph, styleRun, onDark, depth));

        if (markFormat.Hidden == true && paragraph.Inlines.Count == 0 && properties?.Child("sectPr") is null) return null;
        if (number is not null && _styles.Numbering.Next(numberId!.Value, level) is { } text) AddNumber(paragraph, number, text, markFormat, onDark);

        var firstSize = paragraph.Inlines.FirstOrDefault(i => i is TextInline)?.Style.Size ?? paragraph.Mark.Size;
        var unit = _styles.DefaultSize;
        // 数式だけの段落は、数式の側の揃え（既定は中央）で置く
        if (paragraph.Inlines.Where(i => i is not AnchorInline).ToList() is [ObjectInline { Object: MathDisplay math }]) paragraph.Format = format with { Alignment = math.Alignment };
        paragraph.Left = format.LeftChars is { } left and not 0 ? left * unit : format.Left ?? 0;
        paragraph.Right = format.RightChars is { } right and not 0 ? right * unit : format.Right ?? 0;
        paragraph.FirstLine = format.FirstLineChars is { } first and not 0 ? first * firstSize : format.FirstLine ?? 0;
        paragraph.JoinsNext = markFormat.Hidden == true && properties?.Child("sectPr") is null;
        return paragraph;
    }

    private RunFormat Resolve(RunFormat styleRun, XElement? properties)
    {
        if (properties is null) return RunFormat.Over(_styles.DefaultRun, styleRun);
        if (properties.Val("rStyle") is { } character) styleRun = RunFormat.OverStyle(styleRun, _styles.CharacterStyle(character));
        return RunFormat.Over(RunFormat.Over(_styles.DefaultRun, styleRun), _styles.ReadRun(properties));
    }

    private void AddNumber(ParagraphBlock paragraph, NumberLevel level, string text, RunFormat mark, bool onDark)
    {
        // 番号は段落記号の書式に従うが、下線・蛍光ペンは引かない
        var format = RunFormat.Over(mark with { Underline = null, Highlight = null, Shade = null, Script = null, Hidden = null, Border = null, Emphasis = null }, level.Run);
        if (format.Hidden == true) return;
        var style = _styles.ToCharStyle(format, onDark) with { NoAutoSpace = true };
        var label = new List<Inline>();
        if (level.Picture is { } picture && ReadPictureBullet(picture, style) is { } image) label.Add(new ObjectInline(image, style));
        else if (text.Length > 0) label.Add(new TextInline(text, level.Format == "bullet" ? style with { Symbol = style.Latin } : style));
        if (label.Count > 0 && level.Alignment is "right" or "end" or "center")
            label = [new ObjectInline(new ShiftedLabel(label, level.Alignment == "center" ? 0.5 : 1), style)];
        if (level.Suffix == "tab") label.Add(new TabInline(style));
        else if (level.Suffix == "space") label.Add(new TextInline(" ", style));
        paragraph.Inlines.InsertRange(0, label);
    }

    private IInlineObject? ReadPictureBullet(XElement picture, CharStyle style)
    {
        var visual = picture.Child("pict") is { } pict ? new VmlReader(this).ReadPicture(pict) : picture.Child("drawing") is { } drawing ? new DrawingReader(this).ReadPicture(drawing) : null;
        return visual is null ? null : new InlineVisual(visual, style.Size, style.Size);
    }
}
