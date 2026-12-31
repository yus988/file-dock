using System.Globalization;

namespace MiruDock.Core.Text;

public static class SizeFormatter
{
    private static readonly string[] Units = ["KB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>エクスプローラーの詳細表示と同じ: KB 単位で切り上げ、桁区切り付き（0 → "0 KB"、1 → "1 KB"、1536000 → "1,500 KB"）。</summary>
    public static string FormatKilobytes(long bytes)
    {
        if (bytes <= 0) return "0 KB";
        var kb = bytes / 1024 + (bytes % 1024 == 0 ? 0 : 1);
        return kb.ToString("#,0", CultureInfo.InvariantCulture) + " KB";
    }

    /// <summary>ステータスバー用の短い表記（"812 バイト"、"1.4 KB"、"23.5 MB"、"1.02 GB"）。</summary>
    /// <remarks>有効数字 3 桁で切り捨て（エクスプローラーと同じ）、末尾の 0 は省く。</remarks>
    public static string FormatShort(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " バイト";

        double value = bytes / 1024.0;
        var unit = 0;
        while (value >= 1000 && unit < Units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }

        var decimals = value < 10 ? 2 : value < 100 ? 1 : 0;
        var scale = Math.Pow(10, decimals);
        var truncated = Math.Floor(value * scale + 1e-9) / scale;
        return truncated.ToString(decimals switch { 2 => "0.##", 1 => "0.#", _ => "0" }, CultureInfo.InvariantCulture)
            + " " + Units[unit];
    }

    /// <summary>
    /// ドライブの使用量と全体の短い表記（「使用量/全体」。"0.01/14.6 TB"、"6.3/7.3 TB"、"788/931 GB"）。単位は合計から 1 つだけ決めて末尾に付ける
    /// （合計が 1 TB 以上なら TB、1 GB 以上なら GB、それ未満は MB。1024 進）。各数は 1 未満なら小数 2 桁、
    /// TB は小数 1 桁、GB・MB は 10 以上なら整数（桁区切り付き）・10 未満なら小数 1 桁。四捨五入。
    /// </summary>
    public static string FormatUsedOfTotal(long usedBytes, long totalBytes)
    {
        if (usedBytes < 0) usedBytes = 0;
        if (totalBytes < 0) totalBytes = 0;
        const double Gb = 1024.0 * 1024 * 1024;
        const double Tb = Gb * 1024;
        var (divisor, unit) = totalBytes >= Tb ? (Tb, "TB") : totalBytes >= Gb ? (Gb, "GB") : (1024.0 * 1024, "MB");
        var tera = unit == "TB";

        string Number(long bytes)
        {
            var value = bytes / divisor;
            if (value == 0) return "0";
            var format = value < 1 ? "0.00" : tera || value < 10 ? "0.0" : "#,0";
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        return $"{Number(usedBytes)}/{Number(totalBytes)} {unit}";
    }
}
