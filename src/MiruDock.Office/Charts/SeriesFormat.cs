using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Charts;

/// <summary>系列の塗り・線・マーカー（要素ごとの指定 c:dPt を含む）。</summary>
internal sealed class SeriesFormat
{
    private readonly ChartContext _context;
    private readonly ChartSeries _series;
    private readonly XElement? _properties;
    private readonly Dictionary<int, XElement> _points = [];
    private readonly bool _byPoint;
    private readonly int _pointCount;

    public SeriesFormat(ChartContext context, ChartGroup group, ChartSeries series)
    {
        (_context, _series) = (context, series);
        _properties = series.Xml.Child("spPr");
        foreach (var point in series.Xml.Children("dPt").Take(10_000))
            if (Units.Int(point.Child("idx").Attr("val"), -1) is >= 0 and var i && i % series.Stride == 0) _points.TryAdd(i / series.Stride, point);
        // 要素ごとに色を変えるのは、系列が 1 つのときだけ（円は、いつでも）
        _byPoint = group.VaryColors && (group.Series.Count == 1 || group.Kind is ChartKind.Pie or ChartKind.Doughnut);
        _pointCount = Math.Max(1, series.Values.Length);
    }

    public XElement? Point(int index) => _points.GetValueOrDefault(index);

    public bool HasPointLines => _points.Values.Any(p => p.Child("spPr")?.Child("ln") is not null);

    private (int Index, int Count) Color(int index) => _byPoint && index >= 0 ? (index, _pointCount) : (_series.Index, _context.ColorCount);

    /// <summary>塗り。index が -1 なら系列の塗り（凡例用）。</summary>
    public Brush? Fill(int index, Rect bounds)
    {
        var (color, count) = Color(index);
        return _context.Fill([Point(index)?.Child("spPr"), _properties], _context.SeriesFill(color, count), bounds);
    }

    /// <summary>塗りの縁の線。</summary>
    public Pen? Outline(int index, Rect bounds)
    {
        var (color, count) = Color(index);
        return _context.Pen([Point(index)?.Child("spPr"), _properties], _context.BarLine(color, count), bounds);
    }

    /// <summary>折れ線などの、線そのもの。</summary>
    public Pen? Line(int index)
    {
        var (color, count) = Color(index);
        return _context.Pen([Point(index)?.Child("spPr"), _properties], _context.SeriesLine(color, count));
    }

    /// <summary>automatic は、指定が無いときも印を付ける種類か。</summary>
    public MarkerStyle? Marker(int index, bool automatic)
    {
        var (color, count) = Color(index);
        return MarkerStyle.Read(_context, [Point(index)?.Child("marker"), _series.Xml.Child("marker")], color, count, automatic);
    }

    /// <summary>負の値で塗りと地の色を入れ替える指定（c:invertIfNegative）のときの塗りと線。入れ替えないなら null。</summary>
    public (Brush Fill, Pen? Line)? Inverted(int index)
    {
        var owner = Point(index)?.Child("invertIfNegative") is null ? _series.Xml : Point(index);
        // 要素が無いと、入れ替える扱いになる（PowerPoint の出力で確かめた）
        if (!ChartReader.Flag(owner, "invertIfNegative", true)) return null;
        if (Drawings.FillReader.Find(Point(index)?.Child("spPr")) is not null || Drawings.FillReader.Find(_properties) is { Name.LocalName: not "solidFill" }) return null;
        var custom = _series.Xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "invertSolidFillFmt")?.Child("spPr");
        if (Drawings.FillReader.Find(custom) is not null && _context.Fill([custom], null, new Rect(0, 0, 1, 1)) is { } brush) return (brush, _context.Pen([custom], null));
        return (Brushes.White, _context.Pen([_properties], _context.PlainLine));
    }

    /// <summary>凡例の印。</summary>
    public LegendKey Key(ChartKind kind, int index = -1)
    {
        var bounds = new Rect(0, 0, 10, 10);
        if (kind is ChartKind.Line or ChartKind.Scatter or ChartKind.Stock or ChartKind.Radar) return new LegendKey(null, Line(index), true, Marker(index, false));
        return new LegendKey(Fill(index, bounds), Outline(index, bounds), false, Round: kind == ChartKind.Bubble);
    }
}
