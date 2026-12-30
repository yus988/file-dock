using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Formats;

internal enum LineRule { Auto, AtLeast, Exact }

/// <summary>段落の書式（w:pPr）。null は「書いていない」。長さは DIP、「…Chars」「…Lines」は 1/100 字・行。</summary>
internal sealed record ParagraphFormat
{
    public static ParagraphFormat Empty { get; } = new();

    public string? Alignment { get; init; }
    public double? Left { get; init; }
    public double? Right { get; init; }

    /// <summary>1 行目の字下げ（負ならぶら下げ）。</summary>
    public double? FirstLine { get; init; }

    public double? LeftChars { get; init; }
    public double? RightChars { get; init; }
    public double? FirstLineChars { get; init; }
    public double? Before { get; init; }
    public double? After { get; init; }
    public double? BeforeLines { get; init; }
    public double? AfterLines { get; init; }
    public bool? BeforeAuto { get; init; }
    public bool? AfterAuto { get; init; }

    /// <summary>行間。Auto なら倍率、ほかは DIP。</summary>
    public double? Line { get; init; }

    public LineRule? LineRule { get; init; }
    public bool? ContextualSpacing { get; init; }
    public bool? KeepNext { get; init; }
    public bool? KeepLines { get; init; }
    public bool? PageBreakBefore { get; init; }
    public bool? WidowControl { get; init; }
    public bool? SnapToGrid { get; init; }
    public bool? Kinsoku { get; init; }
    public bool? OverflowPunctuation { get; init; }
    public bool? AutoSpaceLatin { get; init; }
    public bool? AutoSpaceDigit { get; init; }
    public Borders? Borders { get; init; }
    public Color? Shade { get; init; }

    /// <summary>タブの位置（位置 → 種類。null は「この位置のタブを消す」）。</summary>
    public IReadOnlyDictionary<double, TabStop?>? Tabs { get; init; }

    public int? NumberingId { get; init; }
    public int? Level { get; init; }

    /// <summary>位置を決めて置く段落（w:framePr）。</summary>
    public XElement? Frame { get; init; }

    public static ParagraphFormat Read(XElement? element, WordColors colors)
    {
        if (element is null || !element.HasElements) return Empty;
        var r = new ParagraphFormat();
        foreach (var item in element.Elements())
        {
            var value = item.W("val");
            var on = !WordXml.IsOff(value);
            switch (item.Name.LocalName)
            {
                case "jc": r = r with { Alignment = value }; break;
                case "ind":
                    r = r with
                    {
                        Left = item.Length("left") ?? item.Length("start"), Right = item.Length("right") ?? item.Length("end"),
                        FirstLine = item.Length("hanging") is { } hanging ? -hanging : item.Length("firstLine"),
                        LeftChars = Hundredths(item, "leftChars") ?? Hundredths(item, "startChars"), RightChars = Hundredths(item, "rightChars") ?? Hundredths(item, "endChars"),
                        FirstLineChars = Hundredths(item, "hangingChars") is { } hangingChars and not 0 ? -hangingChars : Hundredths(item, "firstLineChars") ?? Hundredths(item, "hangingChars"),
                    };
                    break;
                case "spacing":
                    var rule = item.W("lineRule") switch { "exact" => Formats.LineRule.Exact, "atLeast" => Formats.LineRule.AtLeast, _ => Formats.LineRule.Auto };
                    double? line = item.W("line") is null ? null : rule == Formats.LineRule.Auto ? Math.Clamp((item.Int("line") ?? 240) / 240.0, 0.01, 132) : Math.Max(0.1, Math.Abs(item.Length("line") ?? 16));
                    r = r with
                    {
                        Before = item.Length("before"), After = item.Length("after"), BeforeLines = Hundredths(item, "beforeLines"), AfterLines = Hundredths(item, "afterLines"),
                        BeforeAuto = item.W("beforeAutospacing") is { } b ? !WordXml.IsOff(b) : null, AfterAuto = item.W("afterAutospacing") is { } a ? !WordXml.IsOff(a) : null,
                        Line = line, LineRule = line is null ? null : rule,
                    };
                    break;
                case "contextualSpacing": r = r with { ContextualSpacing = on }; break;
                case "keepNext": r = r with { KeepNext = on }; break;
                case "keepLines": r = r with { KeepLines = on }; break;
                case "pageBreakBefore": r = r with { PageBreakBefore = on }; break;
                case "widowControl": r = r with { WidowControl = on }; break;
                case "snapToGrid": r = r with { SnapToGrid = on }; break;
                case "kinsoku": r = r with { Kinsoku = on }; break;
                case "overflowPunct": r = r with { OverflowPunctuation = on }; break;
                case "autoSpaceDE": r = r with { AutoSpaceLatin = on }; break;
                case "autoSpaceDN": r = r with { AutoSpaceDigit = on }; break;
                case "pBdr": r = r with { Borders = Formats.Borders.Read(item, colors) }; break;
                case "shd": r = r with { Shade = colors.Shade(item) ?? Colors.Transparent }; break;
                case "tabs": r = r with { Tabs = ReadTabs(item) }; break;
                case "numPr":
                    r = r with { NumberingId = item.Child("numId").Int("val"), Level = item.Child("ilvl").Int("val") is { } level ? Math.Clamp(level, 0, 8) : null };
                    break;
                case "framePr": r = r with { Frame = item }; break;
            }
        }
        return r;
    }

    private static double? Hundredths(XElement element, string name) => element.Int(name) is { } value ? value / 100.0 : null;

    private static Dictionary<double, TabStop?> ReadTabs(XElement element)
    {
        var result = new Dictionary<double, TabStop?>();
        foreach (var tab in element.Children("tab").Take(100))
        {
            var position = Math.Round(tab.Length("pos") ?? 0, 2);
            var kind = tab.W("val");
            if (kind == "clear")
            {
                result[position] = null;
                continue;
            }
            var alignment = kind switch { "center" => TabAlignment.Center, "right" or "end" => TabAlignment.Right, "decimal" => TabAlignment.Decimal, "bar" => TabAlignment.Bar, _ => TabAlignment.Left };
            result[position] = new TabStop(position, alignment, tab.W("leader") switch { "dot" => '.', "hyphen" => '-', "underscore" or "heavy" => '_', "middleDot" => '·', _ => '\0' });
        }
        return result;
    }

    /// <summary>upper に書いてあるものを優先して重ねる。</summary>
    public static ParagraphFormat Over(ParagraphFormat lower, ParagraphFormat upper)
    {
        if (ReferenceEquals(upper, Empty)) return lower;
        if (ReferenceEquals(lower, Empty)) return upper;
        IReadOnlyDictionary<double, TabStop?>? tabs = upper.Tabs ?? lower.Tabs;
        if (upper.Tabs is not null && lower.Tabs is not null)
        {
            var merged = new Dictionary<double, TabStop?>(lower.Tabs);
            foreach (var (position, stop) in upper.Tabs) merged[position] = stop;
            tabs = merged;
        }
        return new ParagraphFormat
        {
            Alignment = upper.Alignment ?? lower.Alignment, Left = upper.Left ?? lower.Left, Right = upper.Right ?? lower.Right, FirstLine = upper.FirstLine ?? lower.FirstLine,
            LeftChars = upper.LeftChars ?? lower.LeftChars, RightChars = upper.RightChars ?? lower.RightChars, FirstLineChars = upper.FirstLineChars ?? lower.FirstLineChars,
            Before = upper.Before ?? lower.Before, After = upper.After ?? lower.After, BeforeLines = upper.BeforeLines ?? lower.BeforeLines, AfterLines = upper.AfterLines ?? lower.AfterLines,
            BeforeAuto = upper.BeforeAuto ?? lower.BeforeAuto, AfterAuto = upper.AfterAuto ?? lower.AfterAuto, Line = upper.Line ?? lower.Line, LineRule = upper.LineRule ?? lower.LineRule,
            ContextualSpacing = upper.ContextualSpacing ?? lower.ContextualSpacing, KeepNext = upper.KeepNext ?? lower.KeepNext, KeepLines = upper.KeepLines ?? lower.KeepLines,
            PageBreakBefore = upper.PageBreakBefore ?? lower.PageBreakBefore, WidowControl = upper.WidowControl ?? lower.WidowControl, SnapToGrid = upper.SnapToGrid ?? lower.SnapToGrid,
            Kinsoku = upper.Kinsoku ?? lower.Kinsoku, OverflowPunctuation = upper.OverflowPunctuation ?? lower.OverflowPunctuation, AutoSpaceLatin = upper.AutoSpaceLatin ?? lower.AutoSpaceLatin,
            AutoSpaceDigit = upper.AutoSpaceDigit ?? lower.AutoSpaceDigit, Borders = Formats.Borders.Over(lower.Borders, upper.Borders), Shade = upper.Shade ?? lower.Shade, Tabs = tabs,
            NumberingId = upper.NumberingId ?? lower.NumberingId, Level = upper.Level ?? lower.Level, Frame = upper.Frame ?? lower.Frame,
        };
    }
}
