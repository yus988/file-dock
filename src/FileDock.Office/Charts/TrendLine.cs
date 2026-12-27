using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Documents.Sheets;

namespace FileDock.Office.Charts;

/// <summary>近似曲線（直線と移動平均だけ。ほかの種類は描かない）。</summary>
internal static class TrendLine
{
    /// <summary>最小二乗法の直線 y = slope・x + intercept と、決定係数。</summary>
    internal static (double Slope, double Intercept, double R2)? Fit(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2) return null;
        double meanX = points.Average(p => p.X), meanY = points.Average(p => p.Y);
        double sxx = points.Sum(p => (p.X - meanX) * (p.X - meanX)), sxy = points.Sum(p => (p.X - meanX) * (p.Y - meanY)), syy = points.Sum(p => (p.Y - meanY) * (p.Y - meanY));
        if (!(sxx > 0) || !double.IsFinite(sxx + sxy + syy)) return null;
        return (sxy / sxx, meanY - sxy / sxx * meanX, syy > 0 ? sxy * sxy / (sxx * syy) : 1);
    }

    public static bool IsDrawn(XElement trend) => trend.Child("trendlineType").Attr("val") is "linear" or "movingAvg";

    public static Pen? Line(ChartContext context, XElement trend) => context.Pen([trend.Child("spPr")], context.PlainLine);

    public static string Name(XElement trend, ChartSeries series) =>
        trend.Child("name")?.Value is { Length: > 0 } name ? name : trend.Child("trendlineType").Attr("val") == "movingAvg" ? $"{Units.Int(trend.Child("period").Attr("val"), 2)} 区間移動平均 ({series.Name})" : $"線形 ({series.Name})";

    public static void Paint(DrawingContext dc, ChartContext context, ChartSeries series, Func<int, double> x, Func<double, double, Point> map)
    {
        foreach (var trend in series.Xml.Children("trendline").Take(8))
        {
            if (!IsDrawn(trend) || Line(context, trend) is not { } pen) continue;
            var points = Enumerable.Range(0, series.Values.Length).Select(i => (X: x(i), Y: series.Values[i])).Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToList();
            if (trend.Child("trendlineType").Attr("val") == "movingAvg")
            {
                var period = Math.Clamp(Units.Int(trend.Child("period").Attr("val"), 2), 2, 255);
                var line = new List<Point>();
                for (var i = period - 1; i < points.Count; i++)
                {
                    if ((i & 255) == 0) context.Cancellation.ThrowIfCancellationRequested();
                    line.Add(map(points[i].X, points.GetRange(i - period + 1, period).Average(p => p.Y)));
                }
                Shapes.DrawRun(dc, pen, line, false);
                continue;
            }
            if (Fit(points) is not var (slope, intercept, r2)) continue;
            double from = points.Min(p => p.X) - Math.Clamp(Units.Number(trend.Child("backward").Attr("val")) ?? 0, 0, 1e6), to = points.Max(p => p.X) + Math.Clamp(Units.Number(trend.Child("forward").Attr("val")) ?? 0, 0, 1e6);
            dc.DrawLine(pen, map(from, slope * from + intercept), map(to, slope * to + intercept));
            var lines = new List<string>();
            var format = NumberFormat.Parse("0.####");
            if (ChartReader.Flag(trend, "dispEq", false)) lines.Add($"y = {format.Format(slope).Text}x {(intercept < 0 ? "-" : "+")} {format.Format(Math.Abs(intercept)).Text}");
            if (ChartReader.Flag(trend, "dispRSqr", false)) lines.Add($"R² = {format.Format(r2).Text}");
            if (lines.Count == 0) continue;
            var text = ChartText.Create(string.Join("\n", lines), context.TextStyle(false, 1, trend.Child("trendlineLbl")));
            var end = map(to, slope * to + intercept);
            var offset = ChartContext.Manual(trend.Child("trendlineLbl")) is { } manual ? new Vector((manual.X ?? 0) * context.Size.Width, (manual.Y ?? 0) * context.Size.Height) : default;
            text.DrawCentered(dc, new Point(end.X - text.Width * 0.6, end.Y - text.Height * 0.1) + offset);
        }
    }
}

/// <summary>誤差範囲。</summary>
internal static class ErrorBars
{
    /// <summary>vertical・horizontal は、点の番号と、誤差を足した値から、描く位置を求める。</summary>
    public static void Paint(DrawingContext dc, ChartContext context, ChartGroup group, ChartSeries series, Func<int, double, Point?> vertical, Func<int, double, Point?>? horizontal)
    {
        foreach (var bars in series.Xml.Children("errBars").Take(2))
        {
            var alongX = horizontal is not null && bars.Child("errDir").Attr("val") == "x";
            var values = alongX ? series.X ?? [] : series.Values;
            if (context.Pen([bars.Child("spPr")], context.PlainLine) is not { } pen) continue;
            var kind = bars.Child("errBarType").Attr("val");
            var (plus, minus) = Amounts(bars, values);
            var cap = ChartReader.Flag(bars, "noEndCap", false) ? 0 : Units.Point(2.3);
            var place = alongX ? horizontal! : vertical;
            for (var i = 0; i < values.Length; i++)
            {
                if ((i & 255) == 0) context.Cancellation.ThrowIfCancellationRequested();
                if (!double.IsFinite(values[i]) || place(i, values[i]) is not { } at) continue;
                if (kind is not "minus") Draw(plus(i));
                if (kind is not "plus") Draw(-minus(i));

                void Draw(double amount)
                {
                    if (!double.IsFinite(amount) || amount == 0 || place(i, values[i] + amount) is not { } end) return;
                    dc.DrawLine(pen, at, end);
                    if (cap == 0) return;
                    var side = Math.Abs(end.X - at.X) > Math.Abs(end.Y - at.Y) ? new Vector(0, cap) : new Vector(cap, 0);
                    dc.DrawLine(pen, end - side, end + side);
                }
            }
        }
    }

    private static (Func<int, double> Plus, Func<int, double> Minus) Amounts(XElement bars, double[] values)
    {
        var amount = Units.Number(bars.Child("val").Attr("val")) ?? 0;
        var known = values.Where(double.IsFinite).ToList();
        double Deviation()
        {
            if (known.Count < 2) return 0;
            var mean = known.Average();
            return Math.Sqrt(known.Sum(v => (v - mean) * (v - mean)) / (known.Count - 1));
        }
        switch (bars.Child("errValType").Attr("val"))
        {
            case "percentage":
                return (i => Math.Abs(values[i]) * amount / 100, i => Math.Abs(values[i]) * amount / 100);
            case "stdDev":
                var deviation = Deviation() * amount;
                return (_ => deviation, _ => deviation);
            case "stdErr":
                var error = known.Count > 0 ? Deviation() / Math.Sqrt(known.Count) : 0;
                return (_ => error, _ => error);
            case "cust":
                double[] plus = ChartReader.Values(bars.Child("plus")), minus = ChartReader.Values(bars.Child("minus"));
                return (i => At(plus, i), i => At(minus, i));
            default:
                return (_ => amount, _ => amount);
        }

        // 1 つだけ書いてあれば、すべての点に使う
        static double At(double[] list, int i) => list.Length == 1 ? list[0] : i < list.Length ? list[i] : double.NaN;
    }
}
