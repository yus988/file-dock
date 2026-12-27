namespace FileDock.Office.Charts;

/// <summary>値の軸の範囲と目盛り。</summary>
internal sealed record AxisScale(double Min, double Max, double Major, double? LogBase = null)
{
    private const int MaxTicks = 1000;

    public static AxisScale Unit { get; } = new(0, 1, 0.1);

    /// <summary>
    /// 自動の範囲と刻み。PowerPoint の出力（大きさと値を変えた 200 個あまりのグラフ）から読んだ決まり:
    /// 値の幅が最大値の 1/6 より広ければ 0 から、狭ければ最小値より幅の半分だけ下から始め、上に 5% の余裕を付ける。
    /// 刻みは 1・2・5 の倍数で、余裕を付けた幅を maxIntervals 個より細かく分けないもの。
    /// </summary>
    public static AxisScale Create(double low, double high, double? min, double? max, double? major, int maxIntervals, double? logBase = null, bool percent = false, double padding = 0.05)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || low > high) (low, high) = (0, 1);
        if (logBase is { } b) return Logarithmic(low, high, min, max, b);
        if (min is { } a && max is { } z && a >= z) (min, max) = (null, null);
        maxIntervals = Math.Max(1, maxIntervals);
        double bottom, top;
        if (percent)
        {
            (bottom, top) = (low < 0 ? -1 : 0, high > 0 || low >= 0 ? 1 : 0);
        }
        else if (low == 0 && high == 0)
        {
            (bottom, top) = (0, 1);
        }
        else if (low >= 0)
        {
            bottom = min ?? Near(low, high);
            top = high + padding * (high - bottom);
        }
        else if (high <= 0)
        {
            top = max ?? -Near(-high, -low);
            bottom = low - padding * (top - low);
        }
        else
        {
            var margin = padding * (high - low);
            (bottom, top) = (low - margin, high + margin);
        }
        if (min is { } fixedMin) bottom = fixedMin;
        if (max is { } fixedMax) top = fixedMax;
        if (top <= bottom)
        {
            // 片方だけ指定され、値がその外にある
            if (max is null) top = bottom + Math.Max(1, Math.Abs(bottom) * 0.1);
            else bottom = top - Math.Max(1, Math.Abs(top) * 0.1);
        }
        var range = top - bottom;
        var step = major is { } m && range / m <= MaxTicks ? m : Nice(range / maxIntervals);
        if (!(step > 0) || !double.IsFinite(step)) return new AxisScale(bottom, top, range);
        if (min is null && !percent) bottom = Math.Floor(bottom / step + 1e-9) * step;
        if (max is null && !percent) top = Math.Ceiling((top - (min ?? 0)) / step - 1e-9) * step + (min ?? 0);
        return top > bottom && double.IsFinite(top - bottom) ? new AxisScale(bottom, top, step) : Unit;
    }

    private static double Near(double low, double high) => low == high || (high - low) / high > 1.0 / 6 + 1e-9 ? 0 : low - (high - low) / 2;

    private static AxisScale Logarithmic(double low, double high, double? min, double? max, double logBase)
    {
        if (!(high > 0)) (low, high) = (1, logBase);
        if (!(low > 0)) low = Math.Min(1, high);
        var bottom = min is > 0 ? min.Value : Math.Pow(logBase, Math.Floor(Math.Log(low, logBase) + 1e-9));
        var top = max is > 0 ? max.Value : Math.Pow(logBase, Math.Ceiling(Math.Log(high, logBase) - 1e-9));
        if (!(top > bottom)) top = bottom * logBase;
        return double.IsFinite(top) && bottom > 0 ? new AxisScale(bottom, top, 1, logBase) : new AxisScale(1, logBase, 1, logBase);
    }

    /// <summary>value 以上で最も小さい、1・2・5 × 10 の何乗か。</summary>
    internal static double Nice(double value)
    {
        if (!(value > 0) || !double.IsFinite(value)) return 0;
        var power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var factor in (double[])[1, 2, 5, 10])
            if (factor * power >= value * (1 - 1e-9)) return factor * power;
        return 10 * power;
    }

    /// <summary>軸の始まりを 0、終わりを 1 とした位置。</summary>
    public double Position(double value)
    {
        if (LogBase is not null) return value > 0 ? Math.Log(value / Min) / Math.Log(Max / Min) : 0;
        return (value - Min) / (Max - Min);
    }

    /// <summary>目盛りの値。</summary>
    public IReadOnlyList<double> Ticks()
    {
        var result = new List<double>();
        if (LogBase is { } b)
        {
            for (var v = Min; v <= Max * (1 + 1e-9) && result.Count <= MaxTicks; v *= b) result.Add(v);
            return result;
        }
        for (var i = 0; i <= MaxTicks; i++)
        {
            var v = Min + i * Major;
            if (v > Max + Major * 1e-6) break;
            // 0.1 を足し続けた端数を消す
            result.Add(Math.Abs(v) < Major * 1e-6 ? 0 : double.Parse(v.ToString("G12", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture));
        }
        return result;
    }
}
