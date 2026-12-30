using System.Globalization;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Drawings;

/// <summary>DrawingML の色（schemeClr・srgbClr など）と、明るさ・濃さの加工。</summary>
internal static class ColorReader
{
    private static readonly HashSet<string> ColorNames = ["srgbClr", "schemeClr", "sysClr", "prstClr", "scrgbClr", "hslClr"];

    /// <summary>color の要素か、その親（solidFill・fgClr・gs など）から読む。placeholder は phClr（型の中の「呼び出し側の色」）。</summary>
    public static Color? Read(XElement? element, Theme theme, ColorMap map, Color? placeholder = null)
    {
        if (element is null) return null;
        var source = ColorNames.Contains(element.Name.LocalName) ? element : element.Elements().FirstOrDefault(e => ColorNames.Contains(e.Name.LocalName));
        if (source is null) return null;
        Color? color;
        if (source.Name.LocalName == "schemeClr")
        {
            var name = source.Attr("val") ?? "";
            color = name == "phClr" ? placeholder : theme[map[name]];
        }
        else
        {
            color = ReadPlain(source);
        }
        return color is { } c ? Transform(c, source.Elements()) : null;
    }

    /// <summary>テーマを使わない色の、加工する前の値。</summary>
    public static Color? ReadPlain(XElement source)
    {
        switch (source.Name.LocalName)
        {
            case "srgbClr":
                return Hex(source.Attr("val"));
            case "sysClr":
                return Hex(source.Attr("lastClr")) ?? (source.Attr("val") is "window" or "btnHighlight" ? Colors.White : Colors.Black);
            case "prstClr":
                return Preset(source.Attr("val"));
            case "scrgbClr":
                return Color.FromRgb(FromLinear(Units.Percent(source.Attr("r")) ?? 0), FromLinear(Units.Percent(source.Attr("g")) ?? 0), FromLinear(Units.Percent(source.Attr("b")) ?? 0));
            case "hslClr":
                return FromHsl(Units.Angle(source.Attr("hue")) / 360, Units.Percent(source.Attr("sat")) ?? 0, Units.Percent(source.Attr("lum")) ?? 0, 255);
            default:
                return null;
        }
    }

    public static Color? Hex(string? text) =>
        text is { Length: 6 } && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v) : null;

    private static Color? Preset(string? name)
    {
        if (string.IsNullOrEmpty(name) || !name.All(char.IsAsciiLetter)) return null;
        // 「dkBlue」「ltGray」「medPurple」のような省略がある
        var full = name.StartsWith("dk", StringComparison.Ordinal) && name.Length > 2 && char.IsUpper(name[2]) ? "Dark" + name[2..]
            : name.StartsWith("lt", StringComparison.Ordinal) && name.Length > 2 && char.IsUpper(name[2]) ? "Light" + name[2..]
            : name.StartsWith("med", StringComparison.Ordinal) && name.Length > 3 && char.IsUpper(name[3]) ? "Medium" + name[3..] : name;
        return typeof(Colors).GetProperty(full.Replace("Grey", "Gray", StringComparison.OrdinalIgnoreCase), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.IgnoreCase)?.GetValue(null) as Color?;
    }

    private static Color Transform(Color color, IEnumerable<XElement> steps)
    {
        double alpha = color.A / 255.0;
        foreach (var step in steps)
        {
            var value = Units.Percent(step.Attr("val")) ?? 0;
            switch (step.Name.LocalName)
            {
                case "alpha": alpha = value; break;
                case "alphaMod": alpha *= value; break;
                case "alphaOff": alpha += value; break;
                case "tint": color = Linear(color, c => c * value + (1 - value)); break;
                case "shade": color = Linear(color, c => c * value); break;
                case "gray":
                    var gray = (byte)Math.Round(0.299 * color.R + 0.587 * color.G + 0.114 * color.B);
                    color = Color.FromRgb(gray, gray, gray);
                    break;
                case "inv": color = Linear(color, c => 1 - c); break;
                case "comp": color = Hsl(color, (h, s, l) => ((h + 0.5) % 1, s, l)); break;
                case "lumMod": color = Hsl(color, (h, s, l) => (h, s, l * value)); break;
                case "lumOff": color = Hsl(color, (h, s, l) => (h, s, l + value)); break;
                case "lum": color = Hsl(color, (h, s, _) => (h, s, value)); break;
                case "satMod": color = Hsl(color, (h, s, l) => (h, s * value, l)); break;
                case "satOff": color = Hsl(color, (h, s, l) => (h, s + value, l)); break;
                case "sat": color = Hsl(color, (h, _, l) => (h, value, l)); break;
                case "hueMod": color = Hsl(color, (h, s, l) => (h * value % 1, s, l)); break;
                case "hueOff":
                    var offset = Units.Angle(step.Attr("val")) / 360;
                    color = Hsl(color, (h, s, l) => ((h + offset + 1) % 1, s, l));
                    break;
            }
        }
        color.A = (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        return color;
    }

    /// <summary>色を光の量（リニア）に直して加工する。</summary>
    private static Color Linear(Color color, Func<double, double> convert) =>
        Color.FromRgb(FromLinear(convert(ToLinear(color.R))), FromLinear(convert(ToLinear(color.G))), FromLinear(convert(ToLinear(color.B))));

    private static double ToLinear(byte value)
    {
        var c = value / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static byte FromLinear(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return (byte)Math.Round((value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055) * 255);
    }

    /// <summary>色相・彩度・明るさ（すべて 0〜1）で加工する。</summary>
    public static Color Hsl(Color color, Func<double, double, double, (double H, double S, double L)> convert)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min, l = (max + min) / 2, h = 0, s = 0;
        if (d > 0)
        {
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = (max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4) / 6;
        }
        var (h2, s2, l2) = convert(h, s, l);
        return FromHsl(h2, s2, l2, color.A);
    }

    private static Color FromHsl(double h, double s, double l, byte alpha)
    {
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        return Color.FromArgb(alpha, Channel(h + 1.0 / 3), Channel(h), Channel(h - 1.0 / 3));

        byte Channel(double t)
        {
            t = (t % 1 + 1) % 1;
            var v = t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
            return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        }
    }

    public static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
