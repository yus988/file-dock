using System.Globalization;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Documents.Sheets;

/// <summary>書式の表（xl/styles.xml とテーマ）。</summary>
internal sealed class XlsxStyles
{
    private static readonly SheetFont FallbackFont = new("Yu Gothic UI", 11);

    public required SheetPalette Palette { get; init; }
    public required IReadOnlyList<CellStyle> Styles { get; init; }
    public required SheetFont NormalFont { get; init; }

    /// <summary>ファイルに書かれているテーブルの書式（名前 → 書式）。</summary>
    public IReadOnlyDictionary<string, TableStyle> TableStyles { get; init; } = new Dictionary<string, TableStyle>();

    public static XlsxStyles Read(OoxmlPackage package, string? stylesPart, string? themePart)
    {
        var root = stylesPart is null ? null : package.LoadXml(stylesPart);
        var palette = new SheetPalette
        {
            Theme = themePart is null ? new SheetPalette().Theme : ReadTheme(package.LoadXml(themePart)),
            CustomIndexed = [.. (root?.Child("colors")?.Child("indexedColors")).Children("rgbColor").Select(e => SheetPalette.ParseRgb(e.Attr("rgb")) ?? SheetColor.Black)],
        };
        if (root is null)
        {
            return new XlsxStyles
            {
                Palette = palette,
                NormalFont = FallbackFont,
                Styles = [new CellStyle(FallbackFont, null, CellBorders.None, NumberFormat.General)],
            };
        }

        var fonts = root.Child("fonts").Children("font").Select(e => ReadFont(e, palette)).ToList();
        var fills = root.Child("fills").Children("fill").Select(e => ReadFill(e, palette)).ToList();
        var borders = root.Child("borders").Children("border").Select(e => ReadBorders(e, palette)).ToList();
        var formats = new Dictionary<int, NumberFormat>();
        foreach (var e in root.Child("numFmts").Children("numFmt"))
        {
            if (Int(e.Attr("numFmtId")) is { } id) formats[id] = NumberFormat.Parse(e.Attr("formatCode"));
        }

        NumberFormat FormatOf(int id)
        {
            if (!formats.TryGetValue(id, out var format)) formats[id] = format = NumberFormat.BuiltIn(id);
            return format;
        }

        CellStyle ReadXf(XElement xf)
        {
            var alignment = xf.Child("alignment");
            return new CellStyle(
                At(fonts, Int(xf.Attr("fontId")) ?? 0) ?? FallbackFont,
                At(fills, Int(xf.Attr("fillId")) ?? 0),
                At(borders, Int(xf.Attr("borderId")) ?? 0) ?? CellBorders.None,
                FormatOf(Int(xf.Attr("numFmtId")) ?? 0),
                alignment.Attr("horizontal") switch
                {
                    "left" => CellHorizontalAlignment.Left,
                    "center" => CellHorizontalAlignment.Center,
                    "right" => CellHorizontalAlignment.Right,
                    "fill" => CellHorizontalAlignment.Fill,
                    "justify" => CellHorizontalAlignment.Justify,
                    "centerContinuous" => CellHorizontalAlignment.CenterContinuous,
                    "distributed" => CellHorizontalAlignment.Distributed,
                    _ => CellHorizontalAlignment.General,
                },
                alignment.Attr("vertical") switch
                {
                    "center" => CellVerticalAlignment.Center,
                    "top" => CellVerticalAlignment.Top,
                    "justify" => CellVerticalAlignment.Justify,
                    "distributed" => CellVerticalAlignment.Distributed,
                    _ => CellVerticalAlignment.Bottom,
                },
                XmlNames.IsTrue(alignment.Attr("wrapText")),
                Math.Clamp(Int(alignment.Attr("indent")) ?? 0, 0, 250),
                XmlNames.IsTrue(alignment.Attr("shrinkToFit")),
                Math.Clamp(Int(alignment.Attr("textRotation")) ?? 0, 0, 255));
        }

        var styles = root.Child("cellXfs").Children("xf").Select(ReadXf).ToList();
        if (styles.Count == 0) styles.Add(new CellStyle(fonts.Count > 0 ? fonts[0] : FallbackFont, null, CellBorders.None, NumberFormat.General));
        var normalXf = root.Child("cellStyleXfs").Children("xf").FirstOrDefault();
        return new XlsxStyles
        {
            Palette = palette,
            NormalFont = At(fonts, Int(normalXf.Attr("fontId")) ?? 0) ?? FallbackFont,
            Styles = styles,
            TableStyles = ReadTableStyles(root, palette),
        };
    }

    private static Dictionary<string, TableStyle> ReadTableStyles(XElement root, SheetPalette palette)
    {
        var result = new Dictionary<string, TableStyle>();
        var formats = root.Child("dxfs").Children("dxf").ToList();
        foreach (var e in root.Child("tableStyles").Children("tableStyle"))
        {
            if (e.Attr("name") is not { } name) continue;
            var style = new TableStyle();
            foreach (var element in e.Children("tableStyleElement"))
            {
                if (!Enum.TryParse<TableArea>(element.Attr("type"), ignoreCase: true, out var area)) continue;
                if (At(formats, Int(element.Attr("dxfId")) ?? -1) is { } format) style.Set(area, ReadTableFormat(format, palette), Math.Clamp(Int(element.Attr("size")) ?? 1, 1, 9));
            }
            result.TryAdd(name, style);
        }
        return result;
    }

    private static TableFormat ReadTableFormat(XElement element, SheetPalette palette)
    {
        var font = element.Child("font");
        var border = element.Child("border");
        var pattern = element.Child("fill")?.Child("patternFill");
        // 差分の書式の塗りは、セルの書式と逆に bgColor が塗りの色
        var fill = pattern is null || pattern.Attr("patternType") == "none" ? null : ReadColor(pattern.Child("bgColor"), palette) ?? ReadColor(pattern.Child("fgColor"), palette);
        return new TableFormat
        {
            TextColor = ReadColor(font?.Child("color"), palette),
            Bold = font?.Child("b") is { } b && (b.Attr("val") is not { } value || XmlNames.IsTrue(value)),
            Fill = fill,
            Left = ReadEdge(border?.Child("left"), palette),
            Right = ReadEdge(border?.Child("right"), palette),
            Top = ReadEdge(border?.Child("top"), palette),
            Bottom = ReadEdge(border?.Child("bottom"), palette),
            Horizontal = ReadEdge(border?.Child("horizontal"), palette),
            Vertical = ReadEdge(border?.Child("vertical"), palette),
        };
    }

    private static T? At<T>(List<T> list, int index) => index >= 0 && index < list.Count ? list[index] : default;

    private static int? Int(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>書体の要素（書式の font と、文字列の中の rPr）。</summary>
    public static SheetFont ReadFont(XElement element, SheetPalette palette)
    {
        var name = FallbackFont.Name;
        var size = FallbackFont.Size;
        bool bold = false, italic = false, underline = false, strike = false;
        SheetColor? color = null;
        foreach (var e in element.Elements())
        {
            switch (e.Name.LocalName)
            {
                case "name" or "rFont":
                    if (e.Attr("val") is { Length: > 0 and < 256 } n) name = n;
                    break;
                case "sz":
                    if (double.TryParse(e.Attr("val"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is >= 1 and <= 409) size = s;
                    break;
                case "b":
                    bold = e.Attr("val") is not { } b || XmlNames.IsTrue(b);
                    break;
                case "i":
                    italic = e.Attr("val") is not { } i || XmlNames.IsTrue(i);
                    break;
                case "strike":
                    strike = e.Attr("val") is not { } k || XmlNames.IsTrue(k);
                    break;
                case "u":
                    underline = e.Attr("val") != "none";
                    break;
                case "color":
                    color = ReadColor(e, palette);
                    break;
            }
        }
        return new SheetFont(name, size, bold, italic, underline, strike, color);
    }

    private static SheetColor? ReadColor(XElement? e, SheetPalette palette) =>
        e is null || XmlNames.IsTrue(e.Attr("auto")) ? null : palette.Resolve(e.Attr("rgb"), e.Attr("theme"), e.Attr("indexed"), e.Attr("tint"));

    /// <summary>塗り。模様は前景と地を混ぜた 1 色に、グラデーションは中間の色にする。</summary>
    private static SheetColor? ReadFill(XElement element, SheetPalette palette)
    {
        if (element.Child("gradientFill") is { } gradient)
        {
            var stops = gradient.Children("stop").Select(s => ReadColor(s.Child("color"), palette)).OfType<SheetColor>().ToList();
            return stops.Count == 0 ? null : stops[0].Mix(stops[^1], 0.5);
        }
        var pattern = element.Child("patternFill");
        var type = pattern.Attr("patternType");
        if (pattern is null || type is null or "none") return null;
        var foreground = ReadColor(pattern.Child("fgColor"), palette);
        if (type == "solid") return foreground ?? ReadColor(pattern.Child("bgColor"), palette);
        var background = ReadColor(pattern.Child("bgColor"), palette) ?? SheetColor.White;
        var density = type switch
        {
            "darkGray" or "darkHorizontal" or "darkVertical" or "darkDown" or "darkUp" or "darkGrid" => 0.75,
            "mediumGray" or "darkTrellis" => 0.5,
            "lightGray" or "lightHorizontal" or "lightVertical" or "lightDown" or "lightUp" or "lightGrid" or "lightTrellis" => 0.25,
            "gray125" => 0.125,
            "gray0625" => 0.0625,
            _ => 0.25,
        };
        return background.Mix(foreground ?? SheetColor.Black, density);
    }

    private static CellBorders ReadBorders(XElement element, SheetPalette palette)
    {
        BorderEdge Edge(string name, string? alternative = null) => ReadEdge(element.Child(name) ?? (alternative is null ? null : element.Child(alternative)), palette);

        var borders = new CellBorders(Edge("left", "start"), Edge("right", "end"), Edge("top"), Edge("bottom"), Edge("diagonal"),
            XmlNames.IsTrue(element.Attr("diagonalUp")), XmlNames.IsTrue(element.Attr("diagonalDown")));
        return borders.IsVisible ? borders : CellBorders.None;
    }

    private static BorderEdge ReadEdge(XElement? element, SheetPalette palette)
    {
        var line = element.Attr("style") switch
        {
            "hair" => BorderLine.Hair,
            "dotted" => BorderLine.Dotted,
            "dashed" => BorderLine.Dashed,
            "dashDot" => BorderLine.DashDot,
            "dashDotDot" => BorderLine.DashDotDot,
            "thin" => BorderLine.Thin,
            "mediumDashed" => BorderLine.MediumDashed,
            "mediumDashDot" => BorderLine.MediumDashDot,
            "mediumDashDotDot" => BorderLine.MediumDashDotDot,
            "slantDashDot" => BorderLine.SlantDashDot,
            "medium" => BorderLine.Medium,
            "double" => BorderLine.Double,
            "thick" => BorderLine.Thick,
            _ => BorderLine.None,
        };
        return line == BorderLine.None ? default : new BorderEdge(line, ReadColor(element!.Child("color"), palette) ?? SheetColor.Black);
    }

    /// <summary>テーマの 12 色。ファイルの並び（dk1 lt1 dk2 lt2 …）を、表の色の番号の並び（lt1 dk1 lt2 dk2 …）に直す。</summary>
    private static SheetColor[] ReadTheme(XElement? root)
    {
        var colors = (SheetColor[])new SheetPalette().Theme.Clone();
        var scheme = root?.Child("themeElements")?.Child("clrScheme");
        string[] names = ["lt1", "dk1", "lt2", "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
        for (var i = 0; i < names.Length; i++)
        {
            var color = scheme?.Child(names[i])?.Elements().FirstOrDefault();
            if (SheetPalette.ParseRgb(color.Attr("lastClr") ?? color.Attr("val")) is { } value) colors[i] = value;
        }
        return colors;
    }
}
