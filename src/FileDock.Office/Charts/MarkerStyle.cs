using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Charts;

/// <summary>折れ線・散布図の点の印。</summary>
internal sealed record MarkerStyle(string Symbol, double Size, Brush? Fill, Pen? Line)
{
    // 指定が無いとき、系列の番号の順に使う形
    private static readonly string[] Automatic = ["diamond", "square", "triangle", "x", "star", "circle", "plus", "dot", "dash"];

    /// <summary>marker は c:marker（優先の順）、default が true なら、指定が無くても印を付ける。付けないなら null。</summary>
    public static MarkerStyle? Read(ChartContext context, IReadOnlyList<XElement?> markers, int index, int count, bool automatic)
    {
        var symbol = markers.Select(m => m?.Child("symbol").Attr("val")).FirstOrDefault(v => v is not null);
        if (symbol == "none" || symbol is null && !automatic) return null;
        if (symbol is null or "auto" or "picture") symbol = Automatic[index % Automatic.Length];
        var size = Units.Number(markers.Select(m => m?.Child("size").Attr("val")).FirstOrDefault(v => v is not null)) ?? (context.Style is > 24 and <= 32 ? 9 : 6);
        var properties = markers.Select(m => m?.Child("spPr")).ToList();
        var dip = Units.Point(Math.Clamp(size, 2, 72));
        var bounds = new Rect(-dip / 2, -dip / 2, dip, dip);
        var fill = symbol is "x" or "star" or "plus" ? null : context.Fill(properties, context.SeriesFill(index, count), bounds);
        var outline = context.SeriesLine(index, count);
        outline.SetAttributeValue("w", context.PlainLine.Attr("w"));
        return new MarkerStyle(symbol, dip, fill, context.Pen(properties, outline, bounds));
    }

    /// <summary>limit は大きさの上限（凡例の中で使う）。</summary>
    public void Draw(DrawingContext dc, Point at, double limit = double.PositiveInfinity)
    {
        var r = Math.Min(Size, limit) / 2;
        switch (Symbol)
        {
            case "circle":
                dc.DrawEllipse(Fill, Line, at, r, r);
                break;
            case "square":
                dc.DrawRectangle(Fill, Line, new Rect(at.X - r, at.Y - r, 2 * r, 2 * r));
                break;
            case "dash":
                dc.DrawRectangle(Fill, Line, new Rect(at.X - r, at.Y - r / 4, 2 * r, r / 2));
                break;
            case "dot":
                dc.DrawRectangle(Fill, Line, new Rect(at.X, at.Y - r / 4, r, r / 2));
                break;
            case "diamond":
                Polygon(new Point(at.X, at.Y - r), new Point(at.X + r, at.Y), new Point(at.X, at.Y + r), new Point(at.X - r, at.Y));
                break;
            case "triangle":
                Polygon(new Point(at.X, at.Y - r), new Point(at.X + r, at.Y + r), new Point(at.X - r, at.Y + r));
                break;
            default:
                if (Line is null) break;
                if (Symbol is "plus" or "star") dc.DrawLine(Line, new Point(at.X, at.Y - r), new Point(at.X, at.Y + r));
                if (Symbol is "plus") dc.DrawLine(Line, new Point(at.X - r, at.Y), new Point(at.X + r, at.Y));
                if (Symbol is "plus") break;
                dc.DrawLine(Line, new Point(at.X - r, at.Y - r), new Point(at.X + r, at.Y + r));
                dc.DrawLine(Line, new Point(at.X - r, at.Y + r), new Point(at.X + r, at.Y - r));
                break;
        }

        void Polygon(params Point[] points) => dc.DrawGeometry(Fill, Line, Shapes.Polygon(points, true));
    }
}

/// <summary>折れ線・多角形・曲線の道すじ（Freeze 済み）。</summary>
internal static class Shapes
{
    private const int MaxRun = 400;

    /// <summary>点を順に結ぶ線を描く。</summary>
    public static void DrawRun(DrawingContext dc, Pen pen, List<Point> run, bool smooth)
    {
        if (run.Count < 2) return;
        if (run.Count <= MaxRun)
        {
            dc.DrawGeometry(null, pen, smooth ? Smooth(run) : Polygon(run, false));
            return;
        }
        // 長い線を 1 つの道すじにすると、線どうしの交わりの計算で、描くのに何十秒もかかる。短く分けて、まっすぐ結ぶ（点が細かいので、曲線と見分けが付かない）
        const int Step = MaxRun / 4;
        for (var i = 0; i + 1 < run.Count; i += Step) dc.DrawGeometry(null, pen, Polygon(run.GetRange(i, Math.Min(Step + 1, run.Count - i)), false));
    }

    public static StreamGeometry Polygon(IReadOnlyList<Point> points, bool closed)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            if (points.Count > 0)
            {
                g.BeginFigure(points[0], true, closed);
                g.PolyLineTo([.. points.Skip(1)], true, true);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>点を滑らかに結ぶ。制御点は、隣の 2 点を結ぶ向きに 1/6（端では、隣の点へ 1/3）進んだところ（PowerPoint の出力で確かめた）。</summary>
    public static StreamGeometry Smooth(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            if (points.Count > 0) g.BeginFigure(points[0], false, false);
            for (var i = 0; i + 1 < points.Count; i++)
            {
                var from = i > 0 ? points[i] + (points[i + 1] - points[i - 1]) / 6 : points[i] + (points[i + 1] - points[i]) / 3;
                var to = i + 2 < points.Count ? points[i + 1] - (points[i + 2] - points[i]) / 6 : points[i + 1] - (points[i + 1] - points[i]) / 3;
                g.BezierTo(from, to, points[i + 1], true, true);
            }
        }
        geometry.Freeze();
        return geometry;
    }
}
