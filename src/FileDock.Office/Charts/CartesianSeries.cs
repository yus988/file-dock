using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Charts;

/// <summary>縦横の軸を持つグラフの系列（棒・面・折れ線・散布図・バブル・株価）。</summary>
internal sealed class CartesianSeries(ChartContext context, CartesianPlot plot, DataLabels labels)
{
    // ---- 値の集計 ----

    /// <summary>積み上げた値の、系列ごとの（下端, 上端）。割合の積み上げは、合計を 1 とする。</summary>
    internal static (double From, double To)[][] Stack(ChartGroup group)
    {
        var count = group.PointCount;
        var result = group.Series.Select(_ => new (double, double)[count]).ToArray();
        // 棒は正と負を別々に積み、線と面は続けて足す
        var split = group.Kind == ChartKind.Bar;
        for (var i = 0; i < count; i++)
        {
            double positive = 0, negative = 0, total = 0;
            if (group.Stack == StackKind.Percent) total = group.Series.Select(s => s.Value(i)).Where(double.IsFinite).Sum(Math.Abs);
            for (var k = 0; k < group.Series.Count; k++)
            {
                var value = group.Series[k].Value(i);
                if (group.Stack == StackKind.None)
                {
                    result[k][i] = (0, value);
                    continue;
                }
                if (!double.IsFinite(value))
                {
                    result[k][i] = split ? (double.NaN, double.NaN) : (positive, positive);
                    continue;
                }
                if (group.Stack == StackKind.Percent) value = total > 0 ? value / total : 0;
                if (split && value < 0)
                {
                    result[k][i] = (negative, negative + value);
                    negative += value;
                }
                else
                {
                    result[k][i] = (positive, positive + value);
                    positive += value;
                }
            }
        }
        return result;
    }

    /// <summary>軸を使う系列の、値の範囲。</summary>
    internal static (double Low, double High) Extent(IEnumerable<ChartGroup> groups, ChartAxis axis)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var group in groups)
        {
            // バブルは、円がはみ出さないように、幅の 0.19 倍だけ広げる
            var margin = group.Kind == ChartKind.Bubble ? 0.19 : 0;
            double from = double.PositiveInfinity, to = double.NegativeInfinity;
            void Add(double value)
            {
                if (!double.IsFinite(value) || axis.LogBase is not null && value <= 0) return;
                (from, to) = (Math.Min(from, value), Math.Max(to, value));
            }
            if (group.Value == axis)
            {
                foreach (var series in Stack(group))
                foreach (var (_, end) in series) Add(end);
            }
            else if (group.Category == axis)
            {
                foreach (var series in group.Series)
                    for (var i = 0; i < series.Values.Length; i++) Add(X(series, i));
            }
            if (from > to) continue;
            var extra = (to - from) * margin;
            (low, high) = (Math.Min(low, from - extra), Math.Max(high, to + extra));
        }
        return (low, high);
    }

    private static double X(ChartSeries series, int index) => series.X is { } x ? index < x.Length ? x[index] : double.NaN : index + 1;

    private double Position(ChartGroup group, double value) => group.Value is { } axis ? axis.Scale.Position(value) : AxisScale.Unit.Position(value);

    /// <summary>棒・面の付け根（項目の軸が、値の軸と交わるところ）。</summary>
    private double Base(ChartGroup group) => group.Category is { Cross: { } cross } category && cross == group.Value ? plot.Crossing(category) : Math.Clamp(Position(group, 0), 0, 1);

    private string Category(ChartGroup group, int index)
    {
        var source = group.Series.FirstOrDefault(s => s.Categories.Length > index && s.Categories[index].Length > 0);
        return source?.Categories[index] ?? (index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    // ---- 描画 ----

    public void Paint(DrawingContext dc, ChartGroup group)
    {
        switch (group.Kind)
        {
            case ChartKind.Bar: Bars(dc, group); break;
            case ChartKind.Area: Areas(dc, group); break;
            case ChartKind.Bubble: Bubbles(dc, group); break;
            default: Lines(dc, group); break;
        }
    }

    private void Bars(DrawingContext dc, ChartGroup group)
    {
        var stack = Stack(group);
        double gap = Math.Clamp(Units.Number(group.Xml.Child("gapWidth").Attr("val")) ?? 150, 0, 500) / 100, overlap = Math.Clamp(Units.Number(group.Xml.Child("overlap").Attr("val")) ?? 0, -100, 100) / 100;
        var count = group.Series.Count;
        var slot = plot.Slot(group.Category);
        var width = slot / (count - (count - 1) * overlap + gap);
        var root = Base(group);
        for (var k = 0; k < count; k++)
        {
            var series = group.Series[k];
            var format = new SeriesFormat(context, group, series);
            for (var i = 0; i < stack[k].Length; i++)
            {
                if ((i & 255) == 0) context.Cancellation.ThrowIfCancellationRequested();
                var (from, to) = stack[k][i];
                if (!double.IsFinite(to)) continue;
                var middle = plot.CategoryPosition(group.Category, i);
                if (!double.IsFinite(middle)) continue;
                var start = middle - slot / 2 + width * gap / 2 + k * width * (1 - overlap);
                double low = group.Stack == StackKind.None ? root : Math.Clamp(Position(group, from), 0, 1), high = Math.Clamp(Position(group, to), 0, 1);
                Point a = plot.Map(group, start, low), b = plot.Map(group, start + width, high);
                var bar = new Rect(a, b);
                var negative = series.Value(i) < 0;
                if (negative && format.Inverted(i) is { } inverted) dc.DrawRectangle(inverted.Fill, inverted.Line, bar);
                else dc.DrawRectangle(format.Fill(i, bar), format.Outline(i, bar), bar);
                var direction = b - a;
                direction = group.Horizontal ? new Vector(direction.X < 0 || direction.X == 0 && negative ? -1 : 1, 0) : new Vector(0, direction.Y > 0 || direction.Y == 0 && negative ? 1 : -1);
                if (labels.Read(group, series, i, Category(group, i), format.Fill(i, bar)) is { } label) labels.PlaceBar(label, bar, direction, group.Stack != StackKind.None);
            }
            ErrorBars.Paint(dc, context, group, series, (i, value) => plot.Map(group, plot.CategoryPosition(group.Category, i) - slot / 2 + width * (gap / 2 + k * (1 - overlap) + 0.5), Position(group, group.Stack == StackKind.None ? value : stack[k][i].To + value - series.Value(i))), null);
            TrendLine.Paint(dc, context, series, i => i + 1, (x, y) => plot.Map(group, (x - 0.5) * slot, Position(group, y)));
        }
    }

    private void Areas(DrawingContext dc, ChartGroup group)
    {
        var stack = Stack(group);
        var root = Base(group);
        for (var k = 0; k < group.Series.Count; k++)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var series = group.Series[k];
            var format = new SeriesFormat(context, group, series);
            var upper = new List<Point>();
            var lower = new List<Point>();
            for (var i = 0; i < stack[k].Length; i++)
            {
                var t = plot.CategoryPosition(group.Category, i);
                if (!double.IsFinite(t)) continue;
                var (from, to) = stack[k][i];
                upper.Add(plot.Map(group, t, Math.Clamp(double.IsFinite(to) ? Position(group, to) : root, 0, 1)));
                lower.Add(plot.Map(group, t, group.Stack == StackKind.None ? root : Math.Clamp(Position(group, from), 0, 1)));
            }
            if (upper.Count == 0) continue;
            var tops = upper.ToList();
            lower.Reverse();
            upper.AddRange(lower);
            var shape = Shapes.Polygon(upper, true);
            dc.DrawGeometry(format.Fill(-1, shape.Bounds), format.Outline(-1, shape.Bounds), shape);
            for (var i = 0; i < tops.Count; i++)
                if (labels.Read(group, series, i, Category(group, i), format.Fill(-1, shape.Bounds)) is { } label)
                    labels.Place(label, new Point(tops[i].X, (tops[i].Y + lower[tops.Count - 1 - i].Y) / 2));
        }
    }

    private void Lines(DrawingContext dc, ChartGroup group)
    {
        var scatter = group.Kind == ChartKind.Scatter;
        var stack = Stack(group);
        var positions = new List<Point?[]>();
        for (var k = 0; k < group.Series.Count; k++)
        {
            var series = group.Series[k];
            positions.Add([.. Enumerable.Range(0, stack[k].Length).Select(i =>
            {
                var value = group.Stack == StackKind.None ? series.Value(i) : stack[k][i].To;
                var t = scatter ? group.Category?.Scale.Position(X(series, i)) ?? X(series, i) : plot.CategoryPosition(group.Category, i);
                return double.IsFinite(value) && double.IsFinite(t) ? plot.Map(group, t, Position(group, value)) : (Point?)null;
            })]);
        }
        ChangeLines(dc, group, positions);

        var blanks = context.Data.Chart.Child("dispBlanksAs").Attr("val");
        var style = group.Xml.Child("scatterStyle").Attr("val");
        var automatic = group.Kind != ChartKind.Stock && (scatter ? style is null or "lineMarker" or "marker" or "smoothMarker" : ChartReader.Flag(group.Xml, "marker", true));
        for (var k = 0; k < group.Series.Count; k++)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var series = group.Series[k];
            var format = new SeriesFormat(context, group, series);
            var points = positions[k];
            if (blanks == "zero" && !scatter)
                for (var i = 0; i < points.Length; i++) points[i] ??= double.IsFinite(plot.CategoryPosition(group.Category, i)) ? plot.Map(group, plot.CategoryPosition(group.Category, i), Position(group, 0)) : null;
            // c:smooth が無いと、滑らかな線になる（PowerPoint の出力で確かめた）
            var smooth = group.Kind != ChartKind.Stock && ChartReader.Flag(series.Xml, "smooth", true);
            if (style is not "marker") Connect(dc, format, points, smooth, blanks == "span");
            ErrorBars.Paint(dc, context, group, series, (i, value) => points[i] is { } p ? new Point(p.X, plot.Map(group, 0, Position(group, group.Stack == StackKind.None ? value : stack[k][i].To + value - series.Value(i))).Y) : null,
                scatter ? (i, value) => points[i] is { } p ? new Point(plot.Map(group, group.Category?.Scale.Position(value) ?? 0, 0).X, p.Y) : null : null);
            MarkerStyle? shared = format.Marker(-1, automatic);
            for (var i = 0; i < points.Length; i++)
            {
                if (points[i] is not { } at) continue;
                var marker = format.Point(i) is null ? shared : format.Marker(i, automatic);
                marker?.Draw(dc, at);
                if (labels.Read(group, series, i, scatter ? X(series, i).ToString("G6", System.Globalization.CultureInfo.CurrentCulture) : Category(group, i), null) is { } label) labels.PlacePoint(label, at, (marker?.Size ?? 0) / 2, "r");
            }
            if (scatter) TrendLine.Paint(dc, context, series, i => X(series, i), (x, y) => plot.Map(group, group.Category?.Scale.Position(x) ?? 0, Position(group, y)));
            else TrendLine.Paint(dc, context, series, i => i + 1, (x, y) => plot.Map(group, plot.CategoryPosition(group.Category, 0) + (x - 1) * plot.Slot(group.Category), Position(group, y)));
        }
    }

    /// <summary>点を線で結ぶ。値の無いところで切る（span なら、飛ばして結ぶ）。</summary>
    private static void Connect(DrawingContext dc, SeriesFormat format, Point?[] points, bool smooth, bool span)
    {
        var pen = format.Line(-1);
        if (format.HasPointLines && !smooth)
        {
            // 要素ごとの線は、その点へ向かう区間に付く
            for (var i = 1; i < points.Length; i++)
                if (points[i - 1] is { } a && points[i] is { } b && (format.Point(i) is null ? pen : format.Line(i)) is { } own) dc.DrawLine(own, a, b);
            return;
        }
        if (pen is null) return;
        var run = new List<Point>();
        for (var i = 0; i <= points.Length; i++)
        {
            if (i < points.Length && points[i] is { } at)
            {
                run.Add(at);
                continue;
            }
            if (i < points.Length && span) continue;
            Shapes.DrawRun(dc, pen, run, smooth);
            run.Clear();
        }
    }

    /// <summary>降下線・高値安値線・ローソク（折れ線と株価のグラフに付く）。</summary>
    private void ChangeLines(DrawingContext dc, ChartGroup group, List<Point?[]> positions)
    {
        var count = group.PointCount;
        Point?[] Column(int i) => [.. positions.Select(p => i < p.Length ? p[i] : null)];
        if (group.Xml.Child("dropLines") is { } drops && context.Pen([drops.Child("spPr")], context.PlainLine) is { } dropPen)
            for (var i = 0; i < count; i++)
                if (Column(i).OfType<Point>().OrderBy(p => p.Y).Cast<Point?>().FirstOrDefault() is { } top) dc.DrawLine(dropPen, top, new Point(top.X, plot.Map(group, 0, Base(group)).Y));
        if (group.Xml.Child("hiLowLines") is { } ranges && context.Pen([ranges.Child("spPr")], context.PlainLine) is { } rangePen)
            for (var i = 0; i < count; i++)
                if (Column(i).OfType<Point>().ToList() is { Count: > 1 } column) dc.DrawLine(rangePen, new Point(column[0].X, column.Min(p => p.Y)), new Point(column[0].X, column.Max(p => p.Y)));
        if (group.Xml.Child("upDownBars") is not { } bars || positions.Count < 2) return;
        var slot = plot.Slot(group.Category);
        var width = slot / (1 + Math.Clamp(Units.Number(bars.Child("gapWidth").Attr("val")) ?? 150, 0, 500) / 100);
        for (var i = 0; i < count; i++)
        {
            // 最初の系列（始値）と最後の系列（終値）の間
            if (Column(i) is not [{ } open, .., { } close]) continue;
            var half = Math.Abs(plot.Map(group, width, 0).X - plot.Map(group, 0, 0).X) / 2;
            var up = close.Y <= open.Y;
            var box = new Rect(new Point(open.X - half, open.Y), new Point(open.X + half, close.Y));
            var properties = bars.Child(up ? "upBars" : "downBars")?.Child("spPr");
            var fill = new XElement("solidFill", new XElement("schemeClr", new XAttribute("val", up ? "bg1" : "tx1"), new XElement(up ? "shade" : "tint", new XAttribute("val", "95000"))));
            dc.DrawRectangle(context.Fill([properties], fill, box), context.Pen([properties], context.PlainLine, box), box);
        }
    }

    private void Bubbles(DrawingContext dc, ChartGroup group)
    {
        var largest = group.Series.SelectMany(s => s.Sizes ?? []).Where(double.IsFinite).Select(Math.Abs).DefaultIfEmpty(1).Max();
        if (!(largest > 0)) return;
        var scale = Math.Clamp(Units.Number(group.Xml.Child("bubbleScale").Attr("val")) ?? 100, 0, 300) / 100;
        // いちばん大きい円の直径は、軸に囲まれた範囲の短い方の 1/4
        var full = Math.Min(plot.Inner.Width, plot.Inner.Height) * 0.2425 / 2 * scale;
        var byWidth = group.Xml.Child("sizeRepresents").Attr("val") == "w";
        var negatives = ChartReader.Flag(group.Xml, "showNegBubbles", false);
        foreach (var series in group.Series)
        {
            var format = new SeriesFormat(context, group, series);
            for (var i = 0; i < series.Values.Length; i++)
            {
                if ((i & 255) == 0) context.Cancellation.ThrowIfCancellationRequested();
                var size = series.Sizes is { } sizes ? i < sizes.Length ? sizes[i] : double.NaN : 1;
                if (!double.IsFinite(size) || size == 0 || size < 0 && !negatives || !double.IsFinite(series.Value(i)) || !double.IsFinite(X(series, i))) continue;
                var share = Math.Abs(size) / largest;
                var radius = full * (byWidth ? share : Math.Sqrt(share));
                var at = plot.Map(group, group.Category?.Scale.Position(X(series, i)) ?? 0, Position(group, series.Value(i)));
                var bounds = new Rect(at.X - radius, at.Y - radius, 2 * radius, 2 * radius);
                dc.DrawEllipse(format.Fill(i, bounds), format.Outline(i, bounds), at, radius, radius);
                if (labels.Read(group, series, i, X(series, i).ToString("G6", System.Globalization.CultureInfo.CurrentCulture), format.Fill(i, bounds)) is { } label) labels.PlacePoint(label, at, radius, "r");
            }
        }
    }
}
