using System.Globalization;

namespace FileDock.Core.Text;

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
}
