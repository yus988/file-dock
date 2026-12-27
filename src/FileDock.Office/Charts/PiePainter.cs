using System.Windows;
using System.Windows.Media;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Charts;

/// <summary>円・ドーナツ。立体の円と、補助の付いた円（ofPie）も、ふつうの円として描く。</summary>
internal static class PiePainter
{
    public static void Paint(DrawingContext dc, ChartContext context, ChartGroup group, Rect area, bool fixedArea, DataLabels labels)
    {
        var doughnut = group.Kind == ChartKind.Doughnut;
        var series = doughnut ? group.Series : [group.Series[0]];
        if (!fixedArea)
        {
            var margin = Units.Point(11);
            area = area.Width > 2 * margin && area.Height > 2 * margin ? new Rect(area.X + margin, area.Y + margin, area.Width - 2 * margin, area.Height - 2 * margin) : area;
        }
        var center = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
        var radius = Math.Min(area.Width, area.Height) / 2;
        var explosions = series.Select(s => Explosion(s)).ToList();
        radius /= 1 + explosions.SelectMany(e => e).DefaultIfEmpty(0).Max();
        // 外側に出るかもしれないラベルの分だけ、円を小さくする
        if (!fixedArea && labels.Read(group, series[0], 0, "0", null, 0.5) is { } sample && (doughnut || sample.Position is null or "bestFit" or "outEnd")) radius -= Math.Min(radius / 3, sample.FontSize * 1.62);
        if (radius <= 0.5) return;
        var hole = doughnut ? Math.Clamp(Units.Number(group.Xml.Child("holeSize").Attr("val")) ?? 50, 1, 90) / 100 : 0;
        var first = (Units.Number(group.Xml.Child("firstSliceAng").Attr("val")) ?? 0) % 360 * Math.PI / 180;
        for (var ring = 0; ring < series.Count; ring++)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var thickness = radius * (1 - hole) / series.Count;
            var inner = doughnut ? radius * hole + ring * thickness : 0;
            Ring(dc, context, group, series[ring], center, inner, doughnut ? inner + thickness : radius, first, explosions[ring], labels);
        }
    }

    private static double[] Explosion(ChartSeries series)
    {
        var all = Units.Number(series.Xml.Child("explosion").Attr("val")) ?? 0;
        var result = new double[series.Values.Length];
        Array.Fill(result, Math.Clamp(all, 0, 400) / 100);
        foreach (var point in series.Xml.Children("dPt"))
            if (point.Child("explosion") is { } own && Units.Int(point.Child("idx").Attr("val"), -1) / series.Stride is >= 0 and var i && i < result.Length) result[i] = Math.Clamp(Units.Number(own.Attr("val")) ?? 0, 0, 400) / 100;
        return result;
    }

    private static void Ring(DrawingContext dc, ChartContext context, ChartGroup group, ChartSeries series, Point center, double inner, double outer, double angle, double[] explosion, DataLabels labels)
    {
        // 負の値は、大きさだけを見る
        var total = series.Values.Where(double.IsFinite).Sum(Math.Abs);
        if (!(total > 0) || !double.IsFinite(total)) return;
        var format = new SeriesFormat(context, group, series);
        var percents = Percents(series.Values, total);
        for (var i = 0; i < series.Values.Length; i++)
        {
            if ((i & 255) == 0) context.Cancellation.ThrowIfCancellationRequested();
            var share = Math.Abs(series.Values[i]) / total;
            if (!(share > 0)) continue;
            var sweep = share * 2 * Math.PI;
            var middle = angle + sweep / 2;
            var direction = new Vector(Math.Sin(middle), -Math.Cos(middle));
            var origin = center + direction * (outer * explosion[i]);
            var bounds = new Rect(origin.X - outer, origin.Y - outer, 2 * outer, 2 * outer);
            dc.DrawGeometry(format.Fill(i, bounds), format.Outline(i, bounds), Slice(origin, inner, outer, angle, sweep));
            angle += sweep;
            var category = i < series.Categories.Length ? series.Categories[i] : (i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture);
            if (labels.Read(group, series, i, category, format.Fill(i, new Rect(0, 0, 10, 10)), share, percents[i]) is not { } label) continue;
            if (inner > 0)
            {
                labels.Place(label, origin + direction * ((inner + outer) / 2), origin + direction * ((inner + outer) / 2));
                continue;
            }
            double half = DataLabels.Half(label, direction), gap = label.FontSize * 0.46;
            var inside = outer - half - gap;
            // 自動の配置: 扇の中に入れば縁の内側、入らなければ外側
            var fits = Fits(label.Text, inside, middle - sweep / 2, sweep) && Fits(label.Text, inside, middle + sweep / 2, sweep);
            var distance = (label.Position ?? "bestFit") switch { "ctr" => outer / 2, "inEnd" => inside, "outEnd" => outer + half + gap, _ => fits ? inside : outer + half + gap };
            labels.Place(label, origin + direction * distance, origin + direction * outer);
        }
    }

    /// <summary>
    /// 中心から distance のところに置いた文字が、扇の縁（角度 edge の半径）をまたがないか。少しのはみ出し（2 割）は許す
    /// （PowerPoint が中に置いたラベルと、外に出したラベルの大きさから決めた値）。
    /// </summary>
    private static bool Fits(ChartText text, double distance, double edge, double sweep) =>
        distance > 0 && (sweep >= Math.PI || Math.Abs(Math.Cos(edge)) * text.Width / 2 + Math.Abs(Math.Sin(edge)) * text.Height / 2 <= 1.2 * distance * Math.Sin(sweep / 2));

    /// <summary>
    /// 1% 単位の割合。足して 100% になるように、切り捨てた端数の大きいものから 1% ずつ戻す（PowerPoint の出力で、58.57% が 58% になる）。
    /// </summary>
    internal static double[] Percents(double[] values, double total)
    {
        var shares = values.Select(v => double.IsFinite(v) ? Math.Abs(v) / total * 100 : 0).ToArray();
        var result = shares.Select(s => Math.Floor(s + 1e-9)).ToArray();
        var rest = (int)Math.Round(100 - result.Sum());
        foreach (var i in Enumerable.Range(0, shares.Length).OrderByDescending(i => Math.Round(shares[i] - result[i], 9)).ThenByDescending(i => i).Take(Math.Max(0, rest))) result[i]++;
        return [.. result.Select(r => r / 100)];
    }

    private static StreamGeometry Slice(Point center, double inner, double outer, double start, double sweep)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var g = geometry.Open())
        {
            Point At(double radius, double angle) => new(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
            // 一周は、1 つの弧では描けないので 2 つに分ける
            var half = start + sweep / 2;
            var end = start + sweep;
            var whole = sweep > 2 * Math.PI - 1e-6;
            g.BeginFigure(inner > 0 || whole ? At(outer, start) : center, true, true);
            if (inner <= 0 && !whole) g.LineTo(At(outer, start), true, false);
            g.ArcTo(At(outer, half), new Size(outer, outer), 0, false, SweepDirection.Clockwise, true, false);
            g.ArcTo(At(outer, end), new Size(outer, outer), 0, false, SweepDirection.Clockwise, true, false);
            if (inner > 0)
            {
                if (whole) g.BeginFigure(At(inner, end), true, true);
                else g.LineTo(At(inner, end), true, false);
                g.ArcTo(At(inner, half), new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true, false);
                g.ArcTo(At(inner, start), new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true, false);
            }
        }
        geometry.Freeze();
        return geometry;
    }
}
