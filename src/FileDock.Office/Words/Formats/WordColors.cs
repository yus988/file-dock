using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings;

namespace FileDock.Office.Words.Formats;

/// <summary>Word の色（w:color・w:shd など）。テーマの色と、その明るさの加工を解く。</summary>
internal sealed class WordColors
{
    private static readonly Dictionary<string, string> Highlights = new()
    {
        ["black"] = "000000", ["blue"] = "0000FF", ["cyan"] = "00FFFF", ["green"] = "00FF00", ["magenta"] = "FF00FF", ["red"] = "FF0000", ["yellow"] = "FFFF00", ["white"] = "FFFFFF",
        ["darkBlue"] = "000080", ["darkCyan"] = "008080", ["darkGreen"] = "008000", ["darkMagenta"] = "800080", ["darkRed"] = "800000", ["darkYellow"] = "808000", ["darkGray"] = "808080", ["lightGray"] = "C0C0C0",
    };

    private readonly Theme _theme;

    /// <param name="mapping">settings.xml の clrSchemeMapping。</param>
    public WordColors(Theme theme, XElement? mapping)
    {
        _theme = theme;
        // DrawingML の clrMap と同じ形（bg1="lt1" など）に直して、図形と同じ読み替えを使う
        var map = new XElement("clrMap");
        foreach (var attribute in mapping?.Attributes() ?? [])
        {
            if (attribute.IsNamespaceDeclaration) continue;
            var name = attribute.Name.LocalName switch { "t1" => "tx1", "t2" => "tx2", "hyperlink" => "hlink", "followedHyperlink" => "folHlink", var other => other };
            map.SetAttributeValue(name, SchemeName(attribute.Value));
        }
        Map = new ColorMap(map);
    }

    public ColorMap Map { get; }

    private static string SchemeName(string name) => name switch
    {
        "light1" => "lt1", "dark1" => "dk1", "light2" => "lt2", "dark2" => "dk2", "hyperlink" => "hlink", "followedHyperlink" => "folHlink",
        "background1" => "bg1", "text1" => "tx1", "background2" => "bg2", "text2" => "tx2", _ => name,
    };

    /// <summary>色。属性の名前は、置かれている要素で違う（w:color は val・themeColor、w:shd の塗りは fill・themeFill）。「auto」・無しは null。</summary>
    public Color? Read(XElement? element, string value = "val", string theme = "themeColor", string tint = "themeTint", string shade = "themeShade")
    {
        if (element is null) return null;
        if (element.W(theme) is { } name && name != "none" && _theme[Map[SchemeName(name)]] is { } color)
        {
            if (Fraction(element.W(shade)) is { } dark) color = ColorReader.Hsl(color, (h, s, l) => (h, s, l * dark));
            if (Fraction(element.W(tint)) is { } light) color = ColorReader.Hsl(color, (h, s, l) => (h, s, l * light + 1 - light));
            return color;
        }
        return ColorReader.Hex(element.W(value));
    }

    private static double? Fraction(string? hex) => hex is { Length: > 0 and <= 2 } && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v / 255.0 : null;

    /// <summary>網かけ（w:shd）の色。模様は、色を混ぜた 1 色で表す。塗らないなら null。</summary>
    public Color? Shade(XElement? shd)
    {
        if (shd is null) return null;
        var fill = Read(shd, "fill", "themeFill", "themeFillTint", "themeFillShade");
        var pattern = shd.W("val");
        if (pattern is null or "nil" or "clear") return fill;
        var front = Read(shd, "color") ?? Colors.Black;
        var back = fill ?? Colors.White;
        var ratio = pattern switch
        {
            "solid" => 1,
            _ when pattern.StartsWith("pct", StringComparison.Ordinal) && Units.Number(pattern[3..]) is { } percent => percent / 100,
            _ when pattern.StartsWith("thin", StringComparison.Ordinal) => 0.25,
            _ => 0.5,
        };
        return Color.FromRgb(Mix(back.R, front.R), Mix(back.G, front.G), Mix(back.B, front.B));

        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * Math.Clamp(ratio, 0, 1));
    }

    public static Color? Highlight(string? name) => name is not null && Highlights.TryGetValue(name, out var hex) ? ColorReader.Hex(hex) : null;

    /// <summary>自動の色の文字を白にするほど暗い地か。</summary>
    public static bool IsDark(Color? color) => color is { } c && 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 0x40;
}
