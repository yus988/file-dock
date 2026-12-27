using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings.Shapes;

namespace FileDock.Office.Drawings;

/// <summary>
/// 図形の見た目（spPr と style）。Chain は優先の順（図形自身 → レイアウト → マスター）で、塗り・線・形は、それぞれ最初に書いてあるものを使う。
/// </summary>
internal sealed record ShapeAppearance(IReadOnlyList<XElement> Chain, XElement? Style = null)
{
    public ShapeAppearance(XElement? properties, XElement? style = null) : this(properties is null ? [] : [properties], style) { }

    /// <summary>prstGeom・custGeom。</summary>
    public XElement? Geometry => Chain.Select(p => p.Elements().FirstOrDefault(e => e.Name.LocalName is "prstGeom" or "custGeom")).FirstOrDefault(g => g is not null);

    public static XElement? Transform(XElement? properties) => properties?.Child("xfrm");
}

/// <summary>図形（形・塗り・線・影・矢印）を描く。文字は描かない。回転は、呼ぶ側が座標を回しておく。</summary>
internal static class ShapePainter
{
    /// <summary>描いて、文字の入る範囲（bounds と同じ座標）を返す。</summary>
    public static Rect Paint(DrawingContext dc, ShapeAppearance shape, Rect bounds, DrawingScope scope, bool flipH = false, bool flipV = false)
    {
        var geometry = ShapeGeometry.Create(shape.Geometry, bounds.Width, bounds.Height);
        Paint(dc, geometry, shape, bounds, scope, flipH, flipV);
        var text = geometry.TextRect;
        if (flipH) text.X = bounds.Width - text.Right;
        if (flipV) text.Y = bounds.Height - text.Bottom;
        text.Offset(bounds.X, bounds.Y);
        return text;
    }

    /// <summary>
    /// 画像を描く。塗りは picture（blipFill）で、枠線は画像の外側に付ける（PowerPoint・Word と同じ。図形の線は、縁の両側に半分ずつ）。
    /// </summary>
    public static void PaintPicture(DrawingContext dc, ShapeAppearance shape, XElement picture, Rect bounds, DrawingScope scope, bool flipH = false, bool flipV = false)
    {
        // 透ける画像の下には、図形自身の塗りが見える
        var behind = shape.Chain.Select(FillReader.Find).FirstOrDefault(f => f is not null);
        XElement Without(XElement properties, params string[] names)
        {
            var copy = new XElement(properties);
            FillReader.Find(copy)?.Remove();
            foreach (var name in names) copy.Child(name)?.Remove();
            return copy;
        }
        ShapeAppearance With(XElement fill, params string[] without) => new([new XElement("spPr", new XElement(fill)), .. shape.Chain.Select(p => Without(p, without))], shape.Style);
        var none = new XElement("ln", new XElement("noFill"));
        ShapeAppearance Unlined(XElement fill)
        {
            var result = With(fill, "ln");
            result.Chain[0].Add(new XElement(none));
            return result;
        }
        if (behind is not null && behind.Name.LocalName != "noFill") Paint(dc, Unlined(behind), bounds, scope, flipH, flipV);
        Paint(dc, Unlined(picture), bounds, scope, flipH, flipV);
        if (Line(shape, scope, new Rect(0, 0, bounds.Width, bounds.Height)) is not { } line) return;
        var outer = bounds;
        outer.Inflate(line.Pen.Thickness / 2, line.Pen.Thickness / 2);
        var frame = With(new XElement("noFill"), "effectLst");
        frame.Chain[0].Add(new XElement("effectLst"));
        Paint(dc, frame, outer, scope, flipH, flipV);
    }

    /// <summary>塗り（図形の指定 → style の fillRef の順）。塗らないなら null。</summary>
    public static Brush? Fill(ShapeAppearance shape, DrawingScope scope, Rect bounds)
    {
        if (shape.Chain.Select(FillReader.Find).FirstOrDefault(f => f is not null) is { } fill) return FillReader.Create(fill, scope, bounds);
        var reference = shape.Style?.Child("fillRef");
        return FillReader.Create(scope.Theme.Fill(Units.Int(reference.Attr("idx"))), scope, bounds, scope.Color(reference));
    }

    public static LineStyle? Line(ShapeAppearance shape, DrawingScope scope, Rect bounds)
    {
        var reference = shape.Style?.Child("lnRef");
        return LineReader.Create([.. shape.Chain.Select(p => p.Child("ln")), scope.Theme.Line(Units.Int(reference.Attr("idx")))], scope, bounds, scope.Color(reference));
    }

    public static void Paint(DrawingContext dc, ShapeGeometry geometry, ShapeAppearance shape, Rect bounds, DrawingScope scope, bool flipH = false, bool flipV = false)
    {
        // 線の道すじは左上を原点にして組んであるので、座標を動かす。反転もここで済ませる（塗りのグラデーションも一緒に反転する）
        var move = new Matrix(flipH ? -1 : 1, 0, 0, flipV ? -1 : 1, flipH ? bounds.Right : bounds.X, flipV ? bounds.Bottom : bounds.Y);
        var local = new Rect(0, 0, bounds.Width, bounds.Height);
        var localScope = scope;
        if (scope.GroupFill is { } group)
        {
            var area = group.Bounds;
            area.Offset(-bounds.X, -bounds.Y);
            localScope = scope.WithGroupFill(group.Fill, area);
        }
        var fill = Fill(shape, localScope, local);
        var line = Line(shape, localScope, local);
        if (fill is null && line is null) return;
        dc.PushTransform(new MatrixTransform(move));
        Shadow(dc, geometry, shape, scope, fill is not null, line, flipH, flipV);
        foreach (var path in geometry.Paths)
        {
            if (fill is not null && path.Fill != "none")
            {
                dc.DrawGeometry(fill, null, path.Geometry);
                var shade = path.Fill switch
                {
                    "lighten" => Color.FromArgb(102, 255, 255, 255),
                    "lightenLess" => Color.FromArgb(51, 255, 255, 255),
                    "darken" => Color.FromArgb(102, 0, 0, 0),
                    "darkenLess" => Color.FromArgb(51, 0, 0, 0),
                    _ => default,
                };
                if (shade.A > 0) dc.DrawGeometry(ColorReader.Brush(shade), null, path.Geometry);
            }
            if (line is not null && path.Stroke) Stroke(dc, path.Geometry, line);
        }
        dc.Pop();
    }

    // ---- 線と矢印 ----

    public static void Stroke(DrawingContext dc, System.Windows.Media.Geometry geometry, LineStyle line)
    {
        if (line.Head.Kind == ArrowKind.None && line.Tail.Kind == ArrowKind.None)
        {
            dc.DrawGeometry(null, line.Pen, geometry);
            return;
        }
        foreach (var figure in geometry.GetFlattenedPathGeometry(0.05, ToleranceType.Absolute).Figures)
        {
            var points = new List<Point> { figure.StartPoint };
            foreach (var segment in figure.Segments)
            {
                if (segment is LineSegment one) points.Add(one.Point);
                else if (segment is PolyLineSegment many) points.AddRange(many.Points);
            }
            if (figure.IsClosed || points.Count < 2)
            {
                dc.DrawGeometry(null, line.Pen, new PathGeometry([figure]));
                continue;
            }
            // 矢印の先が線の太さで鈍らないように、線の方を矢印の中まで縮める
            var unit = Math.Max(line.Pen.Thickness, 2.0);
            Arrow(dc, line, line.Tail, points, unit);
            points.Reverse();
            Arrow(dc, line, line.Head, points, unit);
            points.Reverse();
            if (points.Count < 2) continue;
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(points[0], false, false);
                g.PolyLineTo(points.Skip(1).ToList(), true, true);
            }
            dc.DrawGeometry(null, line.Pen, path);
        }
    }

    /// <summary>points の終わりに矢印を描き、その分だけ points を縮める。</summary>
    private static void Arrow(DrawingContext dc, LineStyle line, ArrowEnd end, List<Point> points, double unit)
    {
        if (end.Kind == ArrowKind.None || points.Count < 2) return;
        double length = end.Length * unit, half = end.Width * unit / 2;
        var tip = points[^1];
        // 向きは、矢印の長さだけ戻った点から見る（曲線の終わりで傾かないように）
        var back = PointFromEnd(points, length, out _);
        var direction = tip - back;
        if (direction.Length < 1e-6) return;
        direction.Normalize();
        var side = new Vector(-direction.Y, direction.X);
        var brush = line.Pen.Brush;
        double cut;
        switch (end.Kind)
        {
            case ArrowKind.Oval:
                dc.DrawEllipse(brush, null, tip, length / 2, half);
                return;
            case ArrowKind.Diamond:
                Polygon(tip + direction * length / 2, tip + side * half, tip - direction * length / 2, tip - side * half);
                return;
            case ArrowKind.Arrow:
                var open = new StreamGeometry();
                using (var g = open.Open())
                {
                    g.BeginFigure(tip - direction * length + side * half, false, false);
                    g.PolyLineTo([tip, tip - direction * length - side * half], true, true);
                }
                dc.DrawGeometry(null, new Pen(brush, line.Pen.Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Miter }, open);
                cut = line.Pen.Thickness / 2;
                break;
            case ArrowKind.Stealth:
                Polygon(tip, tip - direction * length + side * half, tip - direction * length * 0.6, tip - direction * length - side * half);
                cut = length * 0.55;
                break;
            default:
                Polygon(tip, tip - direction * length + side * half, tip - direction * length - side * half);
                cut = length * 0.95;
                break;
        }
        var stop = PointFromEnd(points, cut, out var index);
        points.RemoveRange(index, points.Count - index);
        points.Add(stop);

        void Polygon(params Point[] corners)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(corners[0], true, true);
                g.PolyLineTo(corners[1..], true, false);
            }
            dc.DrawGeometry(brush, null, geometry);
        }
    }

    /// <summary>折れ線の終わりから distance だけ戻った点。index は、その点より後ろの最初の頂点。</summary>
    private static Point PointFromEnd(List<Point> points, double distance, out int index)
    {
        for (index = points.Count - 1; index > 0; index--)
        {
            var step = points[index - 1] - points[index];
            if (step.Length >= distance && step.Length > 0) return points[index] + step * (distance / step.Length);
            distance -= step.Length;
        }
        index = 1;
        return points[0];
    }

    // ---- 影 ----

    private static void Shadow(DrawingContext dc, ShapeGeometry geometry, ShapeAppearance shape, DrawingScope scope, bool filled, LineStyle? line, bool flipH, bool flipV)
    {
        Color? placeholder = null;
        var effects = shape.Chain.Select(p => p.Child("effectLst")).FirstOrDefault(e => e is not null);
        if (effects is null)
        {
            var reference = shape.Style?.Child("effectRef");
            effects = scope.Theme.Effect(Units.Int(reference.Attr("idx")));
            placeholder = scope.Color(reference);
        }
        if (effects?.Child("outerShdw") is not { } shadow || scope.Color(shadow, placeholder) is not { A: > 0 } color) return;
        double blur = Units.Emu(shadow.Attr("blurRad")), distance = Units.Emu(shadow.Attr("dist")), angle = Units.Angle(shadow.Attr("dir")) * Math.PI / 180;
        double dx = Math.Cos(angle) * distance * (flipH ? -1 : 1), dy = Math.Sin(angle) * distance * (flipV ? -1 : 1);
        if (distance < 0.1 && blur < 0.1) return;
        // 倒れた影（遠近の影）は、形の変え方が違うので描かない
        if (shadow.Attr("kx") is not (null or "0") || (Units.Percent(shadow.Attr("sy")) ?? 1) < 0.5) return;
        dc.PushTransform(new TranslateTransform(dx, dy));
        if (filled)
        {
            // ぼかしは、縁の内側から外側まで少しずつ大きさを変えた形を薄く重ねて近づける（ベクターのまま拡大できるように、画像の効果は使わない）
            // 広がりは正規分布にする（Steps は、その等分点の位置。外側から順に重ねる）
            double[] steps = blur < 0.5 ? [0] : [1.73, 1.15, 0.81, 0.55, 0.32, 0.105, -0.105, -0.32, -0.55, -0.81, -1.15, -1.73];
            var total = color.A / 255.0;
            for (var i = 0; i < steps.Length; i++)
            {
                var spread = blur * 0.45 * steps[i];
                var alpha = total / steps.Length / (1 - total * i / steps.Length);
                var brush = ColorReader.Brush(Color.FromArgb((byte)Math.Clamp(Math.Round(255 * alpha), 1, 255), color.R, color.G, color.B));
                foreach (var path in geometry.Paths.Where(p => p.Fill != "none")) dc.DrawGeometry(brush, null, Resize(path.Geometry, spread));
            }
        }
        else if (line is not null)
        {
            var pen = line.Pen.Clone();
            pen.Brush = ColorReader.Brush(color);
            foreach (var path in geometry.Paths.Where(p => p.Stroke)) dc.DrawGeometry(null, pen, path.Geometry);
        }
        dc.Pop();
    }

    /// <summary>縁を外へ amount だけ広げた形（負なら縮める）。</summary>
    private static System.Windows.Media.Geometry Resize(StreamGeometry geometry, double amount)
    {
        if (Math.Abs(amount) < 0.05) return geometry;
        var edge = geometry.GetWidenedPathGeometry(new Pen(Brushes.Black, Math.Abs(amount) * 2) { LineJoin = PenLineJoin.Round }, 0.2, ToleranceType.Absolute);
        return System.Windows.Media.Geometry.Combine(geometry, edge, amount > 0 ? GeometryCombineMode.Union : GeometryCombineMode.Exclude, null, 0.2, ToleranceType.Absolute);
    }
}
