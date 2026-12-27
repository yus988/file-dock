using System.Globalization;

namespace FileDock.Office;

/// <summary>長さの単位。描画はすべて DIP（1/96 インチ）で行う。</summary>
internal static class Units
{
    public const double EmuPerDip = 914400.0 / 96;

    public static double Emu(long value) => value / EmuPerDip;

    public static double Emu(string? value, double fallback = 0) => Number(value) is { } v ? v / EmuPerDip : fallback;

    /// <summary>ポイント → DIP。</summary>
    public static double Point(double points) => points * 96 / 72;

    /// <summary>1/20 ポイント（Word の長さ）→ DIP。</summary>
    public static double Twip(double twips) => twips * 96 / 1440;

    /// <summary>1/100 ポイント（DrawingML の文字の大きさ）→ DIP。</summary>
    public static double CentiPoint(double value) => value * 96 / 7200;

    /// <summary>角度（1/60000 度）→ 度。</summary>
    public static double Angle(string? value) => (Number(value) ?? 0) / 60000;

    /// <summary>割合。「50000」（1/100000）と「50%」の両方の書き方がある。</summary>
    public static double? Percent(string? value)
    {
        if (value is null) return null;
        if (value.EndsWith('%')) return Number(value[..^1]) / 100;
        return Number(value) / 100000;
    }

    /// <summary>数。「12.7mm」のような単位付きの長さ（Strict の書き方）は EMU にする。読めない・有限でないものは null。</summary>
    public static double? Number(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return double.IsFinite(number) ? number : null;
        if (value.Length < 3 || !double.TryParse(value.AsSpan(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out number) || !double.IsFinite(number)) return null;
        return value[^2..] switch
        {
            "mm" => number * 36000,
            "cm" => number * 360000,
            "in" => number * 914400,
            "pt" => number * 12700,
            "pc" or "pi" => number * 152400,
            _ => null,
        };
    }

    public static int Int(string? value, int fallback = 0) => Number(value) is { } v ? (int)Math.Clamp(v, int.MinValue, int.MaxValue) : fallback;
}
