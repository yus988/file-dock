using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Formats;

/// <summary>スタイル（styles.xml）。basedOn をたどって重ねた結果を覚えておく。</summary>
internal sealed class StyleSheet
{
    // basedOn の輪・異常に長い連なりで止まらなくならないための上限
    private const int MaxDepth = 40;

    private readonly Dictionary<string, XElement> _styles = [];
    private readonly Dictionary<string, (ParagraphFormat Paragraph, RunFormat Run)> _paragraphs = [];
    private readonly Dictionary<string, RunFormat> _characters = [];
    private readonly Dictionary<string, TableStyle> _tables = [];
    private readonly Dictionary<(RunFormat Format, bool OnDark), CharStyle> _charStyles = [];
    private readonly Dictionary<string, RunFormat> _runs = [];
    private readonly Func<XElement, Color?> _drawingColor;
    private readonly Numbering _numbering;

    public StyleSheet(XElement? root, XElement? numbering, WordColors colors, WordFonts fonts, Func<XElement, Color?> drawingColor)
    {
        (Colors, Fonts, _drawingColor) = (colors, fonts, drawingColor);
        foreach (var style in root.Children("style").Take(20_000))
        {
            if (style.W("styleId") is not { } id) continue;
            _styles.TryAdd(id, style);
            if (!XmlNames.IsTrue(style.W("default"))) continue;
            if (style.W("type") == "paragraph") DefaultParagraphStyle ??= id;
            else if (style.W("type") == "table") DefaultTableStyle ??= id;
        }
        var defaults = root?.Child("docDefaults");
        DefaultRun = ReadRun(defaults?.Child("rPrDefault")?.Child("rPr"));
        DefaultParagraph = ParagraphFormat.Read(defaults?.Child("pPrDefault")?.Child("pPr"), colors);
        _numbering = new Numbering(numbering, this);
    }

    public WordColors Colors { get; }

    public WordFonts Fonts { get; }

    public Numbering Numbering => _numbering;

    public RunFormat DefaultRun { get; }

    public ParagraphFormat DefaultParagraph { get; }

    public string? DefaultParagraphStyle { get; }

    public string? DefaultTableStyle { get; }

    /// <summary>標準の段落スタイルの文字の大きさ（「1 字」の幅の基準）。</summary>
    public double DefaultSize => ParagraphStyle(null).Run.Size ?? DefaultRun.Size ?? Units.Point(10);

    /// <summary>w:rPr を読む。同じ書き方のもの（ほとんどの文字がそう）は読み直さない。</summary>
    public RunFormat ReadRun(XElement? element)
    {
        if (element is null || !element.HasElements) return RunFormat.Empty;
        var key = element.ToString(SaveOptions.DisableFormatting);
        if (!_runs.TryGetValue(key, out var format)) _runs[key] = format = RunFormat.Read(element, Colors, Fonts, _drawingColor);
        return format;
    }

    public ParagraphFormat ReadParagraph(XElement? element) => ParagraphFormat.Read(element, Colors);

    public string? StyleName(string? id) => id is not null && _styles.TryGetValue(id, out var style) ? style.Val("name") : null;

    private List<XElement> Chain(string? id)
    {
        var chain = new List<XElement>();
        while (id is not null && chain.Count < MaxDepth && _styles.TryGetValue(id, out var style) && !chain.Contains(style))
        {
            chain.Add(style);
            id = style.Val("basedOn");
        }
        chain.Reverse();
        return chain;
    }

    /// <summary>段落スタイル（文書の既定は含まない）。null・無い名前は標準のスタイル。</summary>
    public (ParagraphFormat Paragraph, RunFormat Run) ParagraphStyle(string? id)
    {
        if (id is null || !_styles.ContainsKey(id)) id = DefaultParagraphStyle;
        if (id is null) return (ParagraphFormat.Empty, RunFormat.Empty);
        if (_paragraphs.TryGetValue(id, out var cached)) return cached;
        var paragraph = ParagraphFormat.Empty;
        var run = RunFormat.Empty;
        foreach (var style in Chain(id))
        {
            var own = ReadParagraph(style.Child("pPr"));
            if (own.NumberingId is > 0 and var number)
            {
                // 番号の字下げは、番号を付けたスタイル自身の字下げより弱く、その元のスタイルより強い
                var level = own.Level ?? _numbering.LevelOfStyle(number, style.W("styleId")) ?? 0;
                if (_numbering.Level(number, level) is { } definition) paragraph = ParagraphFormat.Over(paragraph, definition.Paragraph);
                own = own with { Level = level };
            }
            paragraph = ParagraphFormat.Over(paragraph, own);
            run = RunFormat.Over(run, ReadRun(style.Child("rPr")));
        }
        return _paragraphs[id] = (paragraph, run);
    }

    public RunFormat CharacterStyle(string? id)
    {
        if (id is null || !_styles.TryGetValue(id, out var own) || own.W("type") is not (null or "character")) return RunFormat.Empty;
        if (_characters.TryGetValue(id, out var cached)) return cached;
        var run = RunFormat.Empty;
        foreach (var style in Chain(id)) run = RunFormat.Over(run, ReadRun(style.Child("rPr")));
        return _characters[id] = run;
    }

    public TableStyle TableStyle(string? id)
    {
        if (id is null || !_styles.ContainsKey(id)) id = DefaultTableStyle;
        if (id is null) return Formats.TableStyle.Empty;
        if (_tables.TryGetValue(id, out var cached)) return cached;
        var table = TableFormat.Empty;
        var whole = Formats.TableStyle.Empty.Whole;
        var parts = new Dictionary<string, TablePart>();
        foreach (var style in Chain(id))
        {
            table = TableFormat.Over(table, TableFormat.Read(style.Child("tblPr"), Colors));
            whole = TablePart.Over(whole, Part(style));
            foreach (var part in style.Children("tblStylePr"))
            {
                if (part.W("type") is not { } type) continue;
                if (type == "wholeTable") whole = TablePart.Over(whole, Part(part));
                else parts[type] = parts.TryGetValue(type, out var lower) ? TablePart.Over(lower, Part(part)) : Part(part);
            }
        }
        return _tables[id] = new TableStyle(table, whole, parts);

        TablePart Part(XElement e) => new(CellFormat.Read(e.Child("tcPr"), Colors), ReadParagraph(e.Child("pPr")), ReadRun(e.Child("rPr")));
    }

    /// <summary>描くための書式にする。同じ書式なら同じものを返す（字形の並びをまとめるため）。</summary>
    public CharStyle ToCharStyle(RunFormat format, bool onDark)
    {
        format = format with { IsEastAsianLanguage = null };
        if (_charStyles.TryGetValue((format, onDark), out var cached)) return cached;
        var size = Math.Clamp(format.Size ?? Units.Point(10), 0.7, 2200);
        var script = format.Script ?? 0;
        var latin = format.Ascii ?? "Times New Roman";
        // 日本語の字の無い書体が指定されていれば、Word は MS 明朝で出す
        var eastAsian = format.EastAsia ?? latin;
        if (FontCatalog.IsInstalled(eastAsian) ? !FontCatalog.Resolve(eastAsian, true, false, false).TryGetGlyph('あ', out _) && !FontCatalog.Resolve(eastAsian, true, false, false).IsEastAsian : format.EastAsia is null) eastAsian = "MS Mincho";
        var shade = format.Shade is { A: > 0 } s ? s : (Color?)null;
        var color = format.Color?.Color ?? (format.Color is null ? format.DefaultColor : null) ?? (WordColors.IsDark(shade) || shade is null && onDark ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black);
        if (format.TextFill is { } fill) color = fill;
        Pen? outline = null;
        if (format.OutlineColor is { } outlineColor)
        {
            outline = new Pen(ColorReader.Brush(outlineColor), Math.Clamp(format.OutlineWidth ?? 1, 0.25, 50));
            outline.Freeze();
        }
        var highlight = format.Highlight is { A: > 0 } h ? h : shade;
        return _charStyles[(format, onDark)] = new CharStyle
        {
            Latin = latin,
            EastAsian = eastAsian,
            // 日本語の書体に Times New Roman を指定した文字では、Word は禁則をしない
            IgnoresKinsoku = string.Equals(format.EastAsia, "Times New Roman", StringComparison.OrdinalIgnoreCase),
            Size = size,
            Bold = format.Bold ?? false,
            Italic = format.Italic ?? false,
            Underline = format.Underline ?? UnderlineKind.None,
            UnderlineBrush = format.UnderlineColor is { } underline ? ColorReader.Brush(underline) : null,
            Strike = format.DoubleStrike == true ? StrikeKind.Double : format.Strike == true ? StrikeKind.Single : StrikeKind.None,
            Fill = color.A == 0 ? null : ColorReader.Brush(color),
            Outline = outline,
            Highlight = highlight is { } mark ? ColorReader.Brush(mark) : null,
            Caps = format.Caps == true ? CapsKind.All : format.SmallCaps == true ? CapsKind.Small : CapsKind.None,
            Spacing = format.Spacing ?? 0,
            HorizontalScale = format.Scale ?? 1,
            // 上付き・下付きの大きさと位置は、Word の出力を測った値
            ScriptScale = script == 0 ? 1 : 0.65,
            Rise = (script switch { > 0 => 0.35, < 0 => -0.1, _ => 0 }) + (format.Position ?? 0) / size,
            PreferEastAsian = format.PreferEastAsian ?? false,
            PairKerning = format.Kern is > 0 and var kern && size >= kern - 0.01,
        };
    }
}
