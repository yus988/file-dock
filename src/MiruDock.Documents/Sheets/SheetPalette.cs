using System.Globalization;

namespace MiruDock.Documents.Sheets;

/// <summary>色の指定（番号・テーマ・RGB と tint）を実際の色にする。</summary>
internal sealed class SheetPalette
{
    // Excel 97 からの既定の 56 色（番号 8〜63。0〜7 は 8〜15 と同じ）
    private static readonly uint[] DefaultColors =
    [
        0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0xFF00FF, 0x00FFFF,
        0x800000, 0x008000, 0x000080, 0x808000, 0x800080, 0x008080, 0xC0C0C0, 0x808080,
        0x9999FF, 0x993366, 0xFFFFCC, 0xCCFFFF, 0x660066, 0xFF8080, 0x0066CC, 0xCCCCFF,
        0x000080, 0xFF00FF, 0xFFFF00, 0x00FFFF, 0x800080, 0x800000, 0x008080, 0x0000FF,
        0x00CCFF, 0xCCFFFF, 0xCCFFCC, 0xFFFF99, 0x99CCFF, 0xFF99CC, 0xCC99FF, 0xFFCC99,
        0x3366FF, 0x33CCCC, 0x99CC00, 0xFFCC00, 0xFF9900, 0xFF6600, 0x666699, 0x969696,
        0x003366, 0x339966, 0x003300, 0x333300, 0x993300, 0x993366, 0x333399, 0x333333,
    ];

    // Office の既定のテーマ（テーマのファイルが無い時）。並びは SpreadsheetML の番号（0 白・1 黒・2 薄い地・3 濃い文字・4〜9 アクセント・10 リンク・11 訪問済み）
    private static readonly SheetColor[] DefaultTheme =
        [.. new uint[] { 0xFFFFFF, 0x000000, 0xEEECE1, 0x1F497D, 0x4F81BD, 0xC0504D, 0x9BBB59, 0x8064A2, 0x4BACC6, 0xF79646, 0x0000FF, 0x800080 }.Select(FromRgb)];

    public SheetColor[] Theme { get; init; } = DefaultTheme;

    /// <summary>ブックが差し替えた番号の色（無ければ空）。</summary>
    public IReadOnlyList<SheetColor> CustomIndexed { get; init; } = [];

    public static SheetColor? Indexed(int index) => index switch
    {
        >= 0 and < 8 => FromRgb(DefaultColors[index]),
        >= 8 and < 64 => FromRgb(DefaultColors[index - 8]),
        64 => SheetColor.Black, // システムの文字色
        65 => SheetColor.White, // システムの地の色
        _ => null,
    };

    /// <summary>色の要素の属性から。自動・不明は null。</summary>
    public SheetColor? Resolve(string? rgb, string? theme, string? indexed, string? tint)
    {
        SheetColor? color = null;
        if (theme is not null && int.TryParse(theme, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t >= 0 && t < Theme.Length) color = Theme[t];
        else if (rgb is not null) color = ParseRgb(rgb);
        else if (indexed is not null && int.TryParse(indexed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
            color = i >= 0 && i < CustomIndexed.Count ? CustomIndexed[i] : Indexed(i);
        if (color is { } c && tint is not null && double.TryParse(tint, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && amount != 0) return Tint(c, amount);
        return color;
    }

    /// <summary>「FFRRGGBB」か「RRGGBB」。透明度は使わない（Excel も無視する）。</summary>
    public static SheetColor? ParseRgb(string? text)
    {
        if (text is null || text.Length is not (6 or 8)) return null;
        return uint.TryParse(text.AsSpan(text.Length - 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? FromRgb(value) : null;
    }

    private static SheetColor FromRgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>明るさだけを変える（HLS の L。負で暗く、正で明るく）。</summary>
    public static SheetColor Tint(SheetColor color, double tint)
    {
        tint = Math.Clamp(tint, -1, 1);
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        double h = 0, s = 0;
        if (max > min)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = (max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4) / 6;
        }
        l = tint < 0 ? l * (1 + tint) : l * (1 - tint) + tint;
        if (s == 0) return new SheetColor(ToByte(l), ToByte(l), ToByte(l));
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        return new SheetColor(ToByte(Hue(p, q, h + 1.0 / 3)), ToByte(Hue(p, q, h)), ToByte(Hue(p, q, h - 1.0 / 3)));

        static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2) return q;
            return t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
    }
}
