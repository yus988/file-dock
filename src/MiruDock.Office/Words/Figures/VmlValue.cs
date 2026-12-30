using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Office.Drawings;

namespace MiruDock.Office.Words.Figures;

/// <summary>VML の属性の値（長さ・割合・色・style の並び）の読み方。</summary>
internal static class VmlValue
{
    public static Dictionary<string, string> Style(XElement? item)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (item.W("style") ?? "").Split(';'))
        {
            var colon = part.IndexOf(':');
            if (colon > 0) result[part[..colon].Trim()] = part[(colon + 1)..].Trim();
        }
        return result;
    }

    public static bool IsOn(string? value, bool fallback) => value is null ? fallback : value is not ("f" or "false" or "0");

    /// <summary>長さ → DIP。単位が無ければピクセル。</summary>
    public static double? Length(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        double? result = value.EndsWith("px", StringComparison.Ordinal) ? Units.Number(value[..^2]) : char.IsAsciiLetter(value[^1]) ? Units.Number(value) / Units.EmuPerDip : Units.Number(value);
        return result is { } v ? Math.Clamp(v, -30_000, 30_000) : null;
    }

    /// <summary>割合。「.5」「50%」「32768f」（1/65536）。</summary>
    public static double? Fraction(string? value) =>
        string.IsNullOrEmpty(value) ? null : value[^1] switch { 'f' => Units.Number(value[..^1]) / 65536, '%' => Units.Number(value[..^1]) / 100, _ => Units.Number(value) };

    /// <summary>回転。「45」（度）か「2949120fd」（1/65536 度）。</summary>
    public static double Rotation(string? value) =>
        value is null ? 0 : (value.EndsWith("fd", StringComparison.Ordinal) ? Units.Number(value[..^2]) / 65536 : Units.Number(value)) ?? 0;

    /// <summary>「100,200」「10pt,20pt」のような 2 つ組。</summary>
    public static Point Pair(string? value, double x, double y)
    {
        var parts = value?.Split(',') ?? [];
        double Part(int i, double fallback)
        {
            if (i >= parts.Length || parts[i].Trim() is not { Length: > 0 } text) return fallback;
            return (char.IsAsciiLetter(text[^1]) ? Length(text) : Units.Number(text)) is { } number ? Math.Clamp(number, -1e9, 1e9) : fallback;
        }
        return new Point(Part(0, x), Part(1, y));
    }

    public static Thickness Insets(string? value)
    {
        var parts = value?.Split(',') ?? [];
        double Part(int i, double fallback) => i < parts.Length ? Length(parts[i].Trim()) ?? fallback : fallback;
        return new Thickness(Part(0, 9.6), Part(1, 4.8), Part(2, 9.6), Part(3, 4.8));
    }

    /// <summary>「#4472c4 [3204]」「red」「#fff」など。</summary>
    public static Color? Color(string? text)
    {
        text = text?.Split(' ')[0];
        if (string.IsNullOrEmpty(text)) return null;
        if (text[0] == '#')
        {
            var hex = text[1..];
            return ColorReader.Hex(hex.Length == 3 ? string.Concat(hex.Select(c => new string(c, 2))) : hex);
        }
        return text switch { "window" => Colors.White, "windowText" => Colors.Black, _ => ColorReader.ReadPlain(new XElement("prstClr", new XAttribute("val", text))) };
    }
}
