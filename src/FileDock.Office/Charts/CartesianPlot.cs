using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Documents.Sheets;

namespace FileDock.Office.Charts;

/// <summary>縦横の軸を持つグラフの、範囲・配置・軸の描画。系列は CartesianSeries が描く。</summary>
internal sealed class CartesianPlot
{
    private readonly ChartContext _context;
    private readonly List<ChartGroup> _groups;
    private readonly List<ChartAxis> _axes;
    private readonly Dictionary<ChartAxis, ChartText> _titles = [];
    private readonly Dictionary<ChartAxis, DateScale> _dates = [];
    private readonly Dictionary<ChartAxis, int> _counts = [];
    private readonly int _most;
    private readonly DataTable? _table;

    public CartesianPlot(ChartContext context, IReadOnlyList<ChartGroup> groups, IReadOnlyList<(string Name, LegendKey Key)> entries)
    {
        _context = context;
        _groups = [.. groups];
        _axes = [.. groups.SelectMany(g => new[] { g.Category, g.Value }).OfType<ChartAxis>().Distinct()];
        _most = Math.Max(1, _groups.Max(g => g.PointCount));
        foreach (var axis in _axes)
        {
            _counts[axis] = Math.Max(1, Users(axis).Max(g => g.PointCount));
            if (axis.Kind == AxisKind.Date && DateScale.Create(context, axis, Users(axis)) is { } dates) _dates[axis] = dates;
            if (axis.Xml.Child("title") is not { } title) continue;
            var limit = axis.IsHorizontal ? context.Size.Width * 0.8 : context.Size.Height * 0.8;
            var text = context.RichText(title.Child("tx")?.Child("rich"), true, 1, limit, title)
                ?? ChartText.Create(title.Child("tx")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? "軸ラベル", context.TextStyle(true, 1, title), limit);
            _titles[axis] = text;
        }
        if (context.Data.PlotArea.Child("dTable") is { } table && _axes.FirstOrDefault(a => a is { Kind: not AxisKind.Value, IsHorizontal: true }) is { } horizontal)
            _table = new DataTable(context, table, [.. Users(horizontal).SelectMany(g => g.Series)], Names(horizontal), entries);
    }

    /// <summary>軸に囲まれた範囲。</summary>
    public Rect Inner { get; private set; }

    private IEnumerable<ChartGroup> Users(ChartAxis axis) => _groups.Where(g => g.Category == axis || g.Value == axis);

    public static NumberFormat Format(ChartContext context, ChartAxis axis, string? source)
    {
        var format = axis.Xml.Child("numFmt");
        return NumberFormat.Parse(format is null || XmlNames.IsTrue(format.Attr("sourceLinked")) ? source ?? format.Attr("formatCode") : format.Attr("formatCode"));
    }

    // ---- 位置 ----

    private int Count(ChartAxis? axis) => axis is null ? _most : _counts[axis];

    /// <summary>1 項目の幅の、軸の長さに対する割合。</summary>
    public double Slot(ChartAxis? axis)
    {
        if (axis is not null && _dates.TryGetValue(axis, out var dates)) return 1 / Math.Max(1, axis.Between ? dates.Span : dates.Span - 1);
        var count = Count(axis);
        return 1.0 / (axis is null || axis.Between ? count : Math.Max(1, count - 1));
    }

    /// <summary>項目の位置（軸の始まりが 0、終わりが 1）。</summary>
    public double CategoryPosition(ChartAxis? axis, int index)
    {
        if (axis is not null && _dates.TryGetValue(axis, out var dates)) return dates.Position(index, axis.Between);
        var count = Count(axis);
        if (axis is null || axis.Between) return (index + 0.5) / count;
        return count == 1 ? 0.5 : (double)index / (count - 1);
    }

    /// <summary>軸の割合を、描く位置にする。</summary>
    private double Place(ChartAxis axis, double t)
    {
        if (axis.Reversed) t = 1 - t;
        return axis.IsHorizontal ? Inner.X + t * Inner.Width : Inner.Bottom - t * Inner.Height;
    }

    /// <summary>項目の割合 t と値の割合 v の点。軸が無い（壊れた）ときは、横が項目・縦が値とみなす。</summary>
    public Point Map(ChartGroup group, double t, double v)
    {
        // 範囲を指定した軸の、はるか外の点。桁違いの座標を渡すと、点線などの描画が終わらなくなる
        (t, v) = (Math.Clamp(t, -20, 20), Math.Clamp(v, -20, 20));
        var category = group.Category is { } c ? Place(c, t) : Inner.X + t * Inner.Width;
        var value = group.Value is { } a ? Place(a, v) : Inner.Bottom - v * Inner.Height;
        return group.Horizontal ? new Point(value, category) : new Point(category, value);
    }

    /// <summary>この軸が、相手の軸のどこで交わるか（相手の軸の割合）。</summary>
    public double Crossing(ChartAxis axis)
    {
        if (axis.Cross is not { } cross) return 0;
        var at = Units.Number(axis.Xml.Child("crossesAt").Attr("val"));
        var kind = axis.Xml.Child("crosses").Attr("val");
        if (cross.Kind == AxisKind.Value)
        {
            var scale = cross.Scale;
            return Math.Clamp(kind switch { "max" => 1, "min" => 0, _ => scale.Position(at ?? (scale.LogBase is null ? 0 : scale.Min)) }, 0, 1);
        }
        if (kind == "max") return 1;
        if (at is not { } index || _dates.ContainsKey(cross)) return 0;
        var count = Count(cross);
        return Math.Clamp((index - 1) / Math.Max(1, cross.Between ? count : count - 1), 0, 1);
    }

    // ---- 値の範囲 ----

    private void ComputeScales(double width, double height)
    {
        foreach (var axis in _axes.Where(a => a.Kind == AxisKind.Value))
        {
            var (low, high) = CartesianSeries.Extent(_groups, axis);
            var font = _context.TextStyle(false, 1, axis.Xml).Size;
            // 目盛りの数の上限: 縦は文字の行の高さ、横は文字の大きさの 3.7 倍ごとに 1 つ（どちらも 10 まで）
            var intervals = axis.IsHorizontal ? width / (3.7 * font) : height / Math.Min(1.22 * font, font + Units.Point(2)) - 1;
            axis.Scale = AxisScale.Create(low, high, axis.Min, axis.Max, axis.Major, (int)Math.Clamp(intervals, 1, 10), axis.LogBase, Users(axis).Any(g => g.Value == axis) && Users(axis).All(g => g.Stack == StackKind.Percent),
                // バブルは、円の分を先に広げてあるので、余裕を足さない
                Users(axis).All(g => g.Kind == ChartKind.Bubble) ? 0 : 0.05);
        }
    }

    // ---- 配置 ----

    /// <summary>軸の文字の大きさを見て、軸に囲まれた範囲を決める。area は表題と凡例を除いた範囲。</summary>
    public void Arrange(Rect area)
    {
        var manual = ChartContext.Manual(_context.Data.PlotArea);
        Rect? outer = null;
        if (manual is { X: { } x, Y: { } y, W: > 0.01 and var w, H: > 0.01 and var h })
        {
            var size = _context.Size;
            var rect = new Rect(x * size.Width, y * size.Height, w * size.Width, h * size.Height);
            var target = _context.Data.PlotArea.Child("layout")!.Child("manualLayout")!.Child("layoutTarget").Attr("val");
            if (target == "inner")
            {
                Inner = rect;
                ComputeScales(rect.Width, rect.Height);
                foreach (var axis in _axes) axis.Labels = Labels(axis);
                _table?.Arrange(Inner);
                return;
            }
            outer = rect;
        }

        var frame = outer ?? area;
        // 文字の大きさは範囲で変わり、範囲は文字の大きさで変わるので、何度か繰り返して落ち着かせる。目盛りの刻みは、最初の見積もりで決める
        double font = _context.TextStyle().Size, line = ChartText.LineHeight(_context.TextStyle());
        Inner = Shrink(frame, Units.Point(6.5) + font * 1.45, Units.Point(11), Units.Point(11), Units.Point(6.5) + font * 0.64 + line);
        ComputeScales(Inner.Width, Inner.Height);
        for (var pass = 0; pass < 3; pass++)
        {
            _context.Cancellation.ThrowIfCancellationRequested();
            foreach (var axis in _axes) axis.Labels = Labels(axis);
            Inner = Fit(frame, outer is not null);
        }
        foreach (var axis in _axes) axis.Labels = Labels(axis);
        _table?.Arrange(Inner);
    }

    private static Rect Shrink(Rect frame, double left, double top, double right, double bottom)
    {
        // 文字だけで埋まってしまうときは、図の場所を 1/4 は残す
        if (left + right > frame.Width * 0.75 && left + right > 0) (left, right) = (left * frame.Width * 0.75 / (left + right), right * frame.Width * 0.75 / (left + right));
        if (top + bottom > frame.Height * 0.75 && top + bottom > 0) (top, bottom) = (top * frame.Height * 0.75 / (top + bottom), bottom * frame.Height * 0.75 / (top + bottom));
        return new Rect(frame.X + left, frame.Y + top, Math.Max(1, frame.Width - left - right), Math.Max(1, frame.Height - top - bottom));
    }

    private Rect Fit(Rect frame, bool isOuter)
    {
        double margin = isOuter ? 0 : Units.Point(11), edge = Units.Point(isOuter ? 4.2 : 6.5), titleEdge = isOuter ? edge : Units.Point(12.5), titleGap = Units.Point(2.9);
        double left = margin, top = margin, right = margin, bottom = margin;
        double overLeft = 0, overRight = 0;
        foreach (var axis in _axes)
        {
            var labels = axis.Labels;
            var (fraction, outward) = LabelSide(axis);
            var depth = labels.IsEmpty ? 0 : labels.Gap(axis.IsHorizontal) + labels.Depth(axis.IsHorizontal);
            if (_table is not null && axis is { IsHorizontal: true, Kind: not AxisKind.Value }) depth = _table.Height;
            var title = _titles.TryGetValue(axis, out var text) && ChartContext.Manual(axis.Xml.Child("title")) is null ? (Upright(axis) ? text.Width : text.Height) + titleGap : 0;
            if (depth > 0 || title > 0)
            {
                // 軸が図の途中にあるときは、図の端までの分だけ場所が足りている
                var inside = (axis.IsHorizontal ? Inner.Height : Inner.Width) * (outward > 0 ? axis.IsHorizontal ? fraction : 1 - fraction : axis.IsHorizontal ? 1 - fraction : fraction);
                var need = Math.Max(0, depth - inside) + (title > 0 ? title + titleEdge : depth > inside ? edge : 0);
                if (axis.IsHorizontal && outward > 0) bottom = Math.Max(bottom, need);
                else if (axis.IsHorizontal) top = Math.Max(top, need);
                else if (outward > 0) right = Math.Max(right, need);
                else left = Math.Max(left, need);
            }
            if (labels.IsEmpty) continue;
            if (axis.IsHorizontal)
            {
                var (l, r) = labels.Overhang(Inner.Width);
                (overLeft, overRight) = (Math.Max(overLeft, l + (labels.Angle == 0 ? margin : margin * 0.8)), Math.Max(overRight, r > 0 ? r + margin : 0));
            }
            else if (axis.Kind == AxisKind.Value)
            {
                top = Math.Max(top, labels.LineHeight / 2 + (isOuter ? 0 : Units.Point(5)));
            }
        }
        if (_table is not null) left = Math.Max(left, _table.HeaderWidth + margin);
        return Shrink(frame, Math.Max(left, overLeft), top, Math.Max(right, overRight), bottom);
    }

    private static bool Upright(ChartAxis axis) => !axis.IsHorizontal && ChartContext.Rotation(TitleBody(axis)) is 0;

    private static XElement? TitleBody(ChartAxis axis) => axis.Xml.Child("title") is { } title ? (title.Child("tx")?.Child("rich") ?? title.Child("txPr"))?.Child("bodyPr") : null;

    /// <summary>目盛りの文字を置く線（図の下・左から数えた割合）と、置く向き（下・右が +1、上・左が -1）。</summary>
    private (double Fraction, int Outward) LabelSide(ChartAxis axis)
    {
        var side = AxisLabels.Side(axis.Xml);
        var at = side switch { "high" => 1, "low" => 0, _ => Crossing(axis) };
        if (axis.Cross is { Reversed: true }) at = 1 - at;
        // 上・右の端にある軸の文字は外側（上・右）、それ以外は下・左に置く
        var far = at > 1 - 1e-6;
        return (at, axis.IsHorizontal ? far ? -1 : 1 : far ? 1 : -1);
    }

    private string[] Names(ChartAxis axis)
    {
        var count = Count(axis);
        var source = Users(axis).SelectMany(g => g.Series).FirstOrDefault(s => s.Categories.Any(c => c.Length > 0));
        return [.. Enumerable.Range(0, count).Select(i => source is null ? (i + 1).ToString(CultureInfo.CurrentCulture) : i < source.Categories.Length ? source.Categories[i] : "")];
    }

    private AxisLabels Labels(ChartAxis axis)
    {
        if (axis.Deleted || AxisLabels.Side(axis.Xml) == "none") return AxisLabels.None;
        var style = _context.TextStyle(false, 1, axis.Xml);
        var rotation = ChartContext.Rotation(axis.Xml.Child("txPr")?.Child("bodyPr"));
        var length = axis.IsHorizontal ? Inner.Width : Inner.Height;
        if (axis.Kind == AxisKind.Value)
        {
            var percent = Users(axis).Any(g => g.Value == axis && g.Stack == StackKind.Percent);
            var source = Users(axis).SelectMany(g => g.Series).Select(s => s.Format).FirstOrDefault(f => f is not null);
            var format = Format(_context, axis, percent ? "0%" : Users(axis).Any(g => g.Category == axis) ? null : source);
            var unit = DisplayUnit(axis);
            var items = axis.Scale.Ticks().Select(v => (axis.Scale.Position(v), ChartText.Create(format.Format(v / unit).Text.Trim(), style))).ToList();
            return new AxisLabels { Items = items, Angle = rotation ?? 0, FontSize = style.Size, LineHeight = ChartText.Create("0", style).Height };
        }
        if (_table is not null && axis.IsHorizontal) return AxisLabels.None;
        if (_dates.TryGetValue(axis, out var dates))
        {
            var ticks = dates.Ticks(length * Slot(axis), style.Size * 1.22 * Math.Sqrt(2));
            var number = Format(_context, axis, Users(axis).SelectMany(g => g.Series).Select(s => s.Xml.Child("cat")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "formatCode")?.Value).FirstOrDefault(f => f is not null));
            var texts = ticks.Select(t => number.Format(t.Serial, _context.Data.Date1904).Text).ToList();
            return AxisLabels.Categories(texts, i => dates.PositionOf(ticks[i].Unit, axis.Between), length / Math.Max(1, texts.Count), style, rotation, 1, axis.Labels.Angle != 0, _context.Size.Height * 0.4, _context.Cancellation);
        }
        var names = Names(axis);
        int? skip = Units.Number(axis.Xml.Child("tickLblSkip").Attr("val")) is >= 1 and var given ? (int)Math.Min(given, 100_000) : null;
        if (!axis.IsHorizontal)
        {
            // 縦に並ぶ項目名: 幅は図の 0.44 倍まで。重なるときは、いくつかおきに出す
            var step = skip ?? Math.Max(1, (int)Math.Ceiling(style.Size * 1.22 * Count(axis) / Math.Max(1, length) - 1e-6));
            var wide = rotation is null or 0 ? _context.Size.Width * 0.44 : _context.Size.Height * 0.4;
            var items = new List<(double, ChartText)>();
            for (var i = 0; i < names.Length; i += step)
                if (names[i].Length > 0) items.Add((CategoryPosition(axis, i), ChartText.Create(names[i], style, wide)));
            return new AxisLabels { Items = items, Angle = rotation ?? 0, FontSize = style.Size, LineHeight = ChartText.LineHeight(style) };
        }
        var outer = Users(axis).SelectMany(g => g.Series).FirstOrDefault(s => s.OuterLevels.Count > 0)?.OuterLevels;
        // 段に分けない指定（要素が無いときも）なら、外側の名前は、その始まりの項目の名前の下に続ける
        var flat = ChartReader.Flag(axis.Xml, "noMultiLvlLbl", true);
        if (flat)
            foreach (var (start, name) in (outer ?? []).SelectMany(level => level))
                if (start >= 0 && start < names.Length && names[start].Length < 500) names[start] += "\n" + name;
        var labels = AxisLabels.Categories(names, i => CategoryPosition(axis, i), length * Slot(axis), style, rotation, skip, axis.Labels.Angle != 0, _context.Size.Height * 0.4, _context.Cancellation);
        if (outer is null || flat) return labels;
        return labels.With([.. outer.Select(level => level.Take(500).Select((entry, i) =>
        {
            var end = i + 1 < level.Count ? level[i + 1].Start : names.Length;
            return ((double)entry.Start / names.Length, (double)end / names.Length, ChartText.Create(entry.Name, style));
        }).ToList())]);
    }

    private static double DisplayUnit(ChartAxis axis)
    {
        var units = axis.Xml.Child("dispUnits");
        if (Units.Number(units?.Child("custUnit").Attr("val")) is > 0 and var custom) return custom;
        return units?.Child("builtInUnit").Attr("val") switch
        {
            "hundreds" => 1e2, "thousands" => 1e3, "tenThousands" => 1e4, "hundredThousands" => 1e5, "millions" => 1e6, "tenMillions" => 1e7, "hundredMillions" => 1e8, "billions" => 1e9, "trillions" => 1e12, _ => 1,
        };
    }

    // ---- 描画 ----

    public void DrawBackground(DrawingContext dc) => _context.Box(dc, _context.Data.PlotArea.Child("spPr"), _context.PlotFill, null, Inner);

    /// <summary>目盛線。細かい方を先に描く。</summary>
    public void DrawGridlines(DrawingContext dc)
    {
        foreach (var minor in new[] { true, false })
        foreach (var axis in _axes)
        {
            if (axis.Xml.Child(minor ? "minorGridlines" : "majorGridlines") is not { } lines || _context.Pen([lines.Child("spPr")], _context.PlainLine) is not { } pen) continue;
            foreach (var t in TickPositions(axis, minor))
            {
                var at = Place(axis, t);
                if (axis.IsHorizontal) dc.DrawLine(pen, new Point(at, Inner.Y), new Point(at, Inner.Bottom));
                else dc.DrawLine(pen, new Point(Inner.X, at), new Point(Inner.Right, at));
            }
        }
    }

    private List<double> TickPositions(ChartAxis axis, bool minor)
    {
        var result = new List<double>();
        if (axis.Kind == AxisKind.Value)
        {
            var scale = axis.Scale;
            if (!minor) return [.. scale.Ticks().Select(scale.Position)];
            if (scale.LogBase is { } b)
            {
                foreach (var tick in scale.Ticks())
                    for (var k = 2; k < b && k < 20; k++)
                        if (scale.Position(tick * k) is > 0 and < 1 and var p) result.Add(p);
                return result;
            }
            var step = Units.Number(axis.Xml.Child("minorUnit").Attr("val")) is > 0 and var given ? given : scale.Major / 5;
            if ((scale.Max - scale.Min) / step > 1000) return result;
            for (var i = 1; scale.Min + i * step < scale.Max; i++) result.Add(scale.Position(scale.Min + i * step));
            return result;
        }
        if (minor) return result;
        if (_dates.TryGetValue(axis, out var dates))
        {
            var length = axis.IsHorizontal ? Inner.Width : Inner.Height;
            var half = axis.Between ? 0.5 / dates.Span : 0;
            foreach (var tick in dates.Ticks(length * Slot(axis), Math.Max(4, axis.Labels.FontSize * 1.22 * Math.Sqrt(2)))) result.Add(dates.PositionOf(tick.Unit, axis.Between) - half);
            if (axis.Between) result.Add(1);
            return result;
        }
        var count = Count(axis);
        var skip = Math.Max(1, Units.Int(axis.Xml.Child("tickMarkSkip").Attr("val"), 1));
        // 1 DIP より細かい目盛りは描かない
        skip = Math.Max(skip, (int)Math.Ceiling(count / Math.Max(1, axis.IsHorizontal ? Inner.Width : Inner.Height)));
        for (var i = 0; i <= (axis.Between ? count : count - 1); i += skip) result.Add(axis.Between ? (double)i / count : CategoryPosition(axis, i));
        return result;
    }

    /// <summary>軸の線・目盛り・目盛りの文字・軸の表題。</summary>
    public void DrawAxes(DrawingContext dc)
    {
        foreach (var axis in _axes)
        {
            _context.Cancellation.ThrowIfCancellationRequested();
            var (side, outward) = LabelSide(axis);
            if (!axis.Deleted)
            {
                var at = Crossing(axis);
                if (axis.Cross is { Reversed: true }) at = 1 - at;
                if (_context.Pen([axis.Xml.Child("spPr")], _context.PlainLine) is { } pen) DrawLine(dc, axis, pen, Line(axis, at), outward);
                axis.Labels.Draw(dc, axis.IsHorizontal, t => Place(axis, t), Line(axis, side), outward);
            }
            DrawTitle(dc, axis, Line(axis, side), outward);
        }
        _table?.Draw(dc);
    }

    private double Line(ChartAxis axis, double fraction) => axis.IsHorizontal ? Inner.Bottom - fraction * Inner.Height : Inner.X + fraction * Inner.Width;

    private void DrawLine(DrawingContext dc, ChartAxis axis, Pen pen, double line, int outward)
    {
        if (axis.IsHorizontal) dc.DrawLine(pen, new Point(Inner.X, line), new Point(Inner.Right, line));
        else dc.DrawLine(pen, new Point(line, Inner.Y), new Point(line, Inner.Bottom));
        foreach (var minor in new[] { true, false })
        {
            // 目盛りの既定は「外側」（要素が無いときは「交差」だが、Office は必ず書く）
            var kind = axis.Xml.Child(minor ? "minorTickMark" : "majorTickMark").Attr("val") ?? (minor ? "none" : "out");
            if (kind == "none") continue;
            var size = _context.TextStyle(false, 1, axis.Xml).Size * (minor ? 0.2 : 0.315);
            double from = kind is "in" or "cross" ? -outward * size : 0, to = kind is "out" or "cross" ? outward * size : 0;
            foreach (var t in TickPositions(axis, minor))
            {
                var at = Place(axis, t);
                if (axis.IsHorizontal) dc.DrawLine(pen, new Point(at, line + from), new Point(at, line + to));
                else dc.DrawLine(pen, new Point(line + from, at), new Point(line + to, at));
            }
        }
    }

    private void DrawTitle(DrawingContext dc, ChartAxis axis, double line, int outward)
    {
        if (!_titles.TryGetValue(axis, out var text)) return;
        var angle = ChartContext.Rotation(TitleBody(axis)) ?? (axis.IsHorizontal ? 0 : -90);
        double depth = axis.Labels.IsEmpty ? 0 : axis.Labels.Gap(axis.IsHorizontal) + axis.Labels.Depth(axis.IsHorizontal);
        if (_table is not null && axis.IsHorizontal) depth = _table.Height;
        var half = (Upright(axis) ? text.Width : text.Height) / 2;
        var offset = line + outward * (depth + Units.Point(2.9) + half);
        var center = axis.IsHorizontal ? new Point(Inner.X + Inner.Width / 2, offset) : new Point(offset, Inner.Y + Inner.Height / 2);
        if (ChartContext.Manual(axis.Xml.Child("title")) is { X: { } x, Y: { } y })
        {
            var turned = Math.Abs(angle) > 45;
            center = new Point(x * _context.Size.Width + (turned ? text.Height : text.Width) / 2, y * _context.Size.Height + (turned ? text.Width : text.Height) / 2);
        }
        text.DrawCentered(dc, center, angle);
    }
}
