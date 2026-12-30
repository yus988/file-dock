using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Drawings.Shapes;

/// <summary>形の 1 本の道すじ（左上が原点の DIP）。</summary>
internal sealed record ShapePath(StreamGeometry Geometry, string Fill, bool Stroke);

/// <summary>大きさを決めた後の形。TextRect は文字の入る範囲。</summary>
internal sealed record ShapeGeometry(IReadOnlyList<ShapePath> Paths, Rect TextRect)
{
    /// <summary>spPr の prstGeom・custGeom から。無い・知らない形は四角形。</summary>
    public static ShapeGeometry Create(XElement? geometry, double width, double height)
    {
        width = Math.Max(0, width);
        height = Math.Max(0, height);
        try
        {
            if (geometry?.Name.LocalName == "custGeom") return Build(ShapeDefinition.FromXml(geometry), [], width, height);
            var definition = ShapeDefinition.Preset(geometry.Attr("prst")) ?? ShapeDefinition.Preset("rect")!;
            return Build(definition, ShapeDefinition.Formulas(geometry?.Child("avLst")), width, height);
        }
        catch (FormatException)
        {
            return Build(ShapeDefinition.Preset("rect")!, [], width, height);
        }
    }

    public static ShapeGeometry Preset(string name, double width, double height, params (string Name, double Value)[] adjusts) =>
        Build(ShapeDefinition.Preset(name) ?? ShapeDefinition.Preset("rect")!, [.. adjusts.Select(a => (a.Name, "val " + a.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))], width, height);

    private static ShapeGeometry Build(ShapeDefinition shape, IReadOnlyList<(string Name, string Formula)> adjusts, double width, double height)
    {
        // 式は EMU で書かれている（custGeom の決まった値の都合）ので、EMU で計算して、最後に DIP にする
        double w = width * Units.EmuPerDip, h = height * Units.EmuPerDip;
        var guides = new GuideEvaluator(w, h);
        foreach (var (name, formula) in shape.Adjusts) guides.Define(name, formula);
        foreach (var (name, formula) in adjusts) guides.Define(name, formula);
        foreach (var (name, formula) in shape.Guides) guides.Define(name, formula);

        var paths = new List<ShapePath>();
        foreach (var path in shape.Paths)
        {
            double scaleX = (path.Width > 0 ? w / path.Width : 1) / Units.EmuPerDip, scaleY = (path.Height > 0 ? h / path.Height : 1) / Units.EmuPerDip;
            var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using (var g = geometry.Open()) Trace(g, path, guides, scaleX, scaleY);
            geometry.Freeze();
            paths.Add(new ShapePath(geometry, path.Fill, path.Stroke));
        }
        double left = guides.Value(shape.TextRect[0]) / Units.EmuPerDip, top = guides.Value(shape.TextRect[1]) / Units.EmuPerDip;
        double right = guides.Value(shape.TextRect[2]) / Units.EmuPerDip, bottom = guides.Value(shape.TextRect[3]) / Units.EmuPerDip;
        var rect = right >= left && bottom >= top ? new Rect(left, top, right - left, bottom - top) : new Rect(0, 0, width, height);
        return new ShapeGeometry(paths, rect);
    }

    private static void Trace(StreamGeometryContext g, PathDefinition path, GuideEvaluator guides, double scaleX, double scaleY)
    {
        // 図形ごとに「閉じるか」を先に決める必要がある
        var steps = path.Steps;
        double x = 0, y = 0, startX = 0, startY = 0;
        var open = false;
        for (var i = 0; i < steps.Count; i++)
        {
            var (command, arguments) = steps[i];
            if (command is not ('M' or 'Z') && !open) Begin(x, y, i);
            switch (command)
            {
                case 'M':
                    (x, y) = Point(arguments, 0);
                    open = false;
                    break;
                case 'L':
                    (x, y) = Point(arguments, 0);
                    g.LineTo(new Point(x, y), true, false);
                    break;
                case 'Q':
                {
                    var (cx, cy) = Point(arguments, 0);
                    (x, y) = Point(arguments, 2);
                    g.QuadraticBezierTo(new Point(cx, cy), new Point(x, y), true, false);
                    break;
                }
                case 'C':
                {
                    var (x1, y1) = Point(arguments, 0);
                    var (x2, y2) = Point(arguments, 2);
                    (x, y) = Point(arguments, 4);
                    g.BezierTo(new Point(x1, y1), new Point(x2, y2), new Point(x, y), true, false);
                    break;
                }
                case 'A':
                    (x, y) = Arc(g, x, y, guides.Value(arguments[0]), guides.Value(arguments[1]), guides.Value(arguments[2]), guides.Value(arguments[3]), scaleX, scaleY);
                    break;
                case 'Z':
                    (x, y) = (startX, startY);
                    open = false;
                    break;
            }
        }

        void Begin(double fromX, double fromY, int index)
        {
            var closed = false;
            for (var k = index; k < steps.Count && steps[k].Command != 'M' && !closed; k++) closed = steps[k].Command == 'Z';
            (startX, startY) = (fromX, fromY);
            g.BeginFigure(new Point(fromX, fromY), true, closed);
            open = true;
        }

        (double, double) Point(string[] arguments, int at) => (guides.Value(arguments[at]) * scaleX, guides.Value(arguments[at + 1]) * scaleY);
    }

    /// <summary>
    /// 楕円の弧。角度は「その向きに見える点」で書かれているので、楕円の媒介変数に直す。
    /// 見える向きは、道すじ自身の座標（path の w・h）でのもの（図形の大きさに合わせて伸ばす前。PowerPoint の出力で確かめた）。
    /// </summary>
    private static (double X, double Y) Arc(StreamGeometryContext g, double x, double y, double pathRadiusX, double pathRadiusY, double start, double sweep, double scaleX, double scaleY)
    {
        pathRadiusX = Math.Abs(pathRadiusX);
        pathRadiusY = Math.Abs(pathRadiusY);
        double radiusX = pathRadiusX * scaleX, radiusY = pathRadiusY * scaleY;
        sweep = Math.Clamp(sweep, -21_600_000, 21_600_000);
        if (sweep == 0) return (x, y);
        double from = Parameter(start), to = Parameter(start + sweep);
        // Parameter は 1 周ごとに折り返すので、向きと周回数を合わせる
        while (sweep > 0 && to <= from + 1e-9) to += 2 * Math.PI;
        while (sweep < 0 && to >= from - 1e-9) to -= 2 * Math.PI;
        double centerX = x - radiusX * Math.Cos(from), centerY = y - radiusY * Math.Sin(from);
        var pieces = (int)Math.Ceiling(Math.Abs(to - from) / (Math.PI / 2) - 1e-9);
        var step = (to - from) / Math.Max(1, pieces);
        var k = 4.0 / 3 * Math.Tan(step / 4);
        for (var i = 0; i < pieces; i++)
        {
            double a = from + step * i, b = a + step;
            var end = new Point(centerX + radiusX * Math.Cos(b), centerY + radiusY * Math.Sin(b));
            g.BezierTo(
                new Point(centerX + radiusX * (Math.Cos(a) - k * Math.Sin(a)), centerY + radiusY * (Math.Sin(a) + k * Math.Cos(a))),
                new Point(end.X + radiusX * k * Math.Sin(b), end.Y - radiusY * k * Math.Cos(b)), end, true, i > 0);
            (x, y) = (end.X, end.Y);
        }
        return (x, y);

        double Parameter(double angle)
        {
            var radians = angle / 60000 * Math.PI / 180;
            return pathRadiusX == 0 || pathRadiusY == 0 ? radians : Math.Atan2(pathRadiusX * Math.Sin(radians), pathRadiusY * Math.Cos(radians));
        }
    }
}
