using System.Windows;
using System.Windows.Media;
using MiruDock.Documents.Ooxml;
using MiruDock.Documents.Sheets;

namespace MiruDock.Office.Charts;

/// <summary>レーダー。</summary>
internal static class RadarPainter
{
    public static void Paint(DrawingContext dc, ChartContext context, ChartGroup group, Rect area, bool fixedArea, DataLabels labels)
    {
        var count = Math.Min(group.PointCount, 1000);
        if (count == 0) return;
        double low = double.MaxValue, high = double.MinValue;
        foreach (var value in group.Series.SelectMany(s => s.Values).Where(double.IsFinite)) (low, high) = (Math.Min(low, value), Math.Max(high, value));
        var axis = group.Value;
        var style = context.TextStyle(false, 1, axis?.Xml);
        var categoryStyle = context.TextStyle(false, 1, group.Category?.Xml);
        var source = group.Series.FirstOrDefault(s => s.Categories.Length > 0);
        var showCategories = group.Category is not { Deleted: true };
        var names = Enumerable.Range(0, count).Select(i => ChartText.Create(source is not null && i < source.Categories.Length ? source.Categories[i] : (i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), categoryStyle, context.Size.Width * 0.25)).ToList();

        var margin = fixedArea ? 0 : Units.Point(11);
        var center = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
        double halfWidth = area.Width / 2 - margin, halfHeight = area.Height / 2 - margin, radius = Math.Min(halfWidth, halfHeight);
        if (showCategories)
            for (var i = 0; i < count; i++)
            {
                double sin = Math.Abs(Math.Sin(2 * Math.PI * i / count)), cos = Math.Abs(Math.Cos(2 * Math.PI * i / count));
                if (sin > 0.05) radius = Math.Min(radius, (halfWidth - names[i].Width) / sin);
                if (cos > 0.05) radius = Math.Min(radius, (halfHeight - names[i].Height - categoryStyle.Size * 0.3) / cos);
            }
        radius = Math.Max(radius, Math.Min(area.Width, area.Height) / 6);
        if (!(radius > 1)) return;
        var scale = AxisScale.Create(low, high, axis?.Min, axis?.Max, axis?.Major, (int)Math.Clamp(radius / (style.Size * 0.7), 1, 10), axis?.LogBase);
        if (axis is not null) axis.Scale = scale;

        Point At(int i, double t)
        {
            var angle = 2 * Math.PI * i / count;
            return new Point(center.X + radius * t * Math.Sin(angle), center.Y - radius * t * Math.Cos(angle));
        }
        var ticks = scale.Ticks();
        var grid = axis?.Xml.Child("majorGridlines");
        if (grid is not null && context.Pen([grid.Child("spPr")], context.PlainLine) is { } gridPen)
            foreach (var tick in ticks) dc.DrawGeometry(null, gridPen, Shapes.Polygon([.. Enumerable.Range(0, count).Select(i => At(i, scale.Position(tick)))], true));
        if (axis is { Deleted: false } && context.Pen([axis.Xml.Child("spPr")], context.PlainLine) is { } spoke)
            for (var i = 0; i < count; i++) dc.DrawLine(spoke, center, At(i, 1));

        var filled = group.Xml.Child("radarStyle").Attr("val") == "filled";
        foreach (var series in group.Series)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var format = new SeriesFormat(context, group, series);
            var points = Enumerable.Range(0, count).Select(i => (Index: i, Value: series.Value(i))).Where(p => double.IsFinite(p.Value)).Select(p => (p.Index, At: At(p.Index, Math.Clamp(scale.Position(p.Value), 0, 1)))).ToList();
            if (points.Count == 0) continue;
            var outline = Shapes.Polygon([.. points.Select(p => p.At)], true);
            if (filled) dc.DrawGeometry(format.Fill(-1, outline.Bounds), format.Outline(-1, outline.Bounds), outline);
            else dc.DrawGeometry(null, format.Line(-1), outline);
            foreach (var (index, at) in points)
            {
                var marker = filled ? null : format.Marker(index, true);
                marker?.Draw(dc, at);
                if (labels.Read(group, series, index, "", null) is { } label) labels.PlacePoint(label, at, (marker?.Size ?? 0) / 2, "outEnd" == label.Position ? "t" : "r");
            }
        }

        if (axis is { Deleted: false } && AxisLabels.Side(axis.Xml) != "none")
        {
            var number = CartesianPlot.Format(context, axis, group.Series[0].Format);
            foreach (var tick in ticks)
            {
                var text = ChartText.Create(number.Format(tick).Text, style);
                text.DrawCentered(dc, new Point(center.X - style.Size * 0.925 - text.Width / 2, At(0, scale.Position(tick)).Y));
            }
        }
        if (!showCategories) return;
        for (var i = 0; i < count; i++)
        {
            double sin = Math.Sin(2 * Math.PI * i / count), cos = Math.Cos(2 * Math.PI * i / count);
            var edge = At(i, 1);
            names[i].DrawCentered(dc, new Point(edge.X + sin * (names[i].Width / 2 + categoryStyle.Size * 0.28), edge.Y - cos * (names[i].Height / 2 + categoryStyle.Size * 0.3)));
        }
    }
}
