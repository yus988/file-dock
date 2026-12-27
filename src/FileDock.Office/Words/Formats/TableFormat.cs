using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Words.Formats;

internal enum WidthKind { Auto, Fixed, Percent }

/// <summary>表・セルの幅の指定。Percent の Value は割合（1 = 100%）。</summary>
internal readonly record struct WidthSpec(WidthKind Kind, double Value)
{
    public static WidthSpec? Read(XElement? element)
    {
        if (element is null) return null;
        var text = element.W("w");
        if (text is not null && text.EndsWith('%')) return new WidthSpec(WidthKind.Percent, Math.Clamp((Units.Number(text[..^1]) ?? 0) / 100, 0, 10));
        return element.W("type") switch
        {
            "pct" => new WidthSpec(WidthKind.Percent, Math.Clamp((Units.Number(text) ?? 0) / 5000, 0, 10)),
            "auto" or "nil" => new WidthSpec(WidthKind.Auto, 0),
            _ => WordXml.Length(text) is { } value and > 0 ? new WidthSpec(WidthKind.Fixed, value) : new WidthSpec(WidthKind.Auto, 0),
        };
    }

    public double? Resolve(double available) => Kind switch { WidthKind.Fixed => Value, WidthKind.Percent => available * Value, _ => null };
}

/// <summary>セルの余白。null は「書いていない」。</summary>
internal sealed record CellMargins(double? Top, double? Left, double? Bottom, double? Right)
{
    public static CellMargins Empty { get; } = new(null, null, null, null);

    public static CellMargins? Read(XElement? element)
    {
        if (element is null) return null;
        double? Side(string name, string other = "") => (element.Child(name) ?? element.Child(other)) is { } e ? Math.Max(0, e.Length("w") ?? 0) : null;
        return new CellMargins(Side("top"), Side("left", "start"), Side("bottom"), Side("right", "end"));
    }

    public static CellMargins Over(CellMargins? lower, CellMargins? upper) =>
        new(upper?.Top ?? lower?.Top, upper?.Left ?? lower?.Left, upper?.Bottom ?? lower?.Bottom, upper?.Right ?? lower?.Right);
}

/// <summary>表の書式（w:tblPr）。</summary>
internal sealed record TableFormat
{
    public static TableFormat Empty { get; } = new();

    public WidthSpec? Width { get; init; }
    public string? Alignment { get; init; }
    public double? Indent { get; init; }
    public Borders? Borders { get; init; }
    public CellMargins? Margins { get; init; }
    public bool? IsFixed { get; init; }
    public double? CellSpacing { get; init; }
    public Color? Shade { get; init; }
    public int? RowBand { get; init; }
    public int? ColumnBand { get; init; }
    public XElement? Position { get; init; }

    public static TableFormat Read(XElement? element, WordColors colors)
    {
        if (element is null) return Empty;
        return new TableFormat
        {
            Width = WidthSpec.Read(element.Child("tblW")), Alignment = element.Val("jc"), Indent = element.Child("tblInd") is { } indent && indent.W("type") is not ("pct" or "auto") ? indent.Length("w") : null,
            Borders = Formats.Borders.Read(element.Child("tblBorders"), colors), Margins = CellMargins.Read(element.Child("tblCellMar")),
            IsFixed = element.Child("tblLayout") is { } layout ? layout.W("type") == "fixed" : null, CellSpacing = element.Child("tblCellSpacing") is { } spacing ? spacing.Length("w") : null,
            Shade = colors.Shade(element.Child("shd")), RowBand = element.Child("tblStyleRowBandSize").Int("val"), ColumnBand = element.Child("tblStyleColBandSize").Int("val"), Position = element.Child("tblpPr"),
        };
    }

    public static TableFormat Over(TableFormat lower, TableFormat upper) => new()
    {
        Width = upper.Width ?? lower.Width, Alignment = upper.Alignment ?? lower.Alignment, Indent = upper.Indent ?? lower.Indent, Borders = Formats.Borders.Over(lower.Borders, upper.Borders),
        Margins = CellMargins.Over(lower.Margins, upper.Margins), IsFixed = upper.IsFixed ?? lower.IsFixed, CellSpacing = upper.CellSpacing ?? lower.CellSpacing, Shade = upper.Shade ?? lower.Shade,
        RowBand = upper.RowBand ?? lower.RowBand, ColumnBand = upper.ColumnBand ?? lower.ColumnBand, Position = upper.Position ?? lower.Position,
    };
}

/// <summary>セルの書式（w:tcPr）。</summary>
internal sealed record CellFormat
{
    public static CellFormat Empty { get; } = new();

    public WidthSpec? Width { get; init; }
    public Borders? Borders { get; init; }
    public Color? Shade { get; init; }
    public CellMargins? Margins { get; init; }
    public string? VerticalAlignment { get; init; }
    public string? TextDirection { get; init; }

    public static CellFormat Read(XElement? element, WordColors colors)
    {
        if (element is null) return Empty;
        return new CellFormat
        {
            Width = WidthSpec.Read(element.Child("tcW")), Borders = Formats.Borders.Read(element.Child("tcBorders"), colors),
            Shade = element.Child("shd") is { } shade ? colors.Shade(shade) ?? Colors.Transparent : null, Margins = CellMargins.Read(element.Child("tcMar")),
            VerticalAlignment = element.Val("vAlign"), TextDirection = element.Val("textDirection"),
        };
    }

    public static CellFormat Over(CellFormat lower, CellFormat upper) => new()
    {
        Width = upper.Width ?? lower.Width, Borders = Formats.Borders.Over(lower.Borders, upper.Borders), Shade = upper.Shade ?? lower.Shade, Margins = CellMargins.Over(lower.Margins, upper.Margins),
        VerticalAlignment = upper.VerticalAlignment ?? lower.VerticalAlignment, TextDirection = upper.TextDirection ?? lower.TextDirection,
    };
}

/// <summary>表のスタイルの、条件付きの部分（見出し行・縞など）。</summary>
internal sealed record TablePart(CellFormat Cell, ParagraphFormat Paragraph, RunFormat Run)
{
    public static TablePart Over(TablePart lower, TablePart upper) => new(CellFormat.Over(lower.Cell, upper.Cell), ParagraphFormat.Over(lower.Paragraph, upper.Paragraph), RunFormat.Over(lower.Run, upper.Run));
}

internal sealed record TableStyle(TableFormat Table, TablePart Whole, IReadOnlyDictionary<string, TablePart> Parts)
{
    public static TableStyle Empty { get; } = new(TableFormat.Empty, new TablePart(CellFormat.Empty, ParagraphFormat.Empty, RunFormat.Empty), new Dictionary<string, TablePart>());
}

/// <summary>表のスタイルの、どの部分を使うか（w:tblLook）。</summary>
internal readonly record struct TableLook(bool FirstRow, bool LastRow, bool FirstColumn, bool LastColumn, bool RowBands, bool ColumnBands)
{
    public static TableLook Read(XElement? element)
    {
        if (element is null) return new TableLook(false, false, false, false, true, true);
        var bits = int.TryParse(element.W("val"), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0;
        bool Bit(string name, int mask) => element.W(name) is { } value ? !WordXml.IsOff(value) : (bits & mask) != 0;
        return new TableLook(Bit("firstRow", 0x20), Bit("lastRow", 0x40), Bit("firstColumn", 0x80), Bit("lastColumn", 0x100), !Bit("noHBand", 0x200), !Bit("noVBand", 0x400));
    }
}
