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
    public static Rect Paint(DrawingContext dc, ShapeAppearance shape, Rect bounds, DrawingScope scope, bool flipH = false, bool flipV = false, double rotation = 0)
    {
        var geometry = ShapeGeometry.Create(shape.Geometry, bounds.Width, bounds.Height);
        Paint(dc, geometry, shape, bounds, scope, flipH, flipV, rotation);
        var text = geometry.TextRect;
        if (flipH) text.X = bounds.Width - text.Right;
        if (flipV) text.Y = bounds.Height - text.Bottom;
        text.Offset(bounds.X, bounds.Y);
        return text;
    }

    /// <summary>
    /// 画像を描く。塗りは picture（blipFill）で、枠線は画像の外側に付ける（PowerPoint・Word と同じ。図形の線は、縁の両側に半分ずつ）。
    /// </summary>
    public static void PaintPicture(DrawingContext dc, ShapeAppearance shape, XElement picture, Rect bounds, DrawingScope scope, bool flipH = false, bool flipV = false, double rotation = 0)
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
        if (behind is not null && behind.Name.LocalName != "noFill") Paint(dc, Unlined(behind), bounds, scope, flipH, flipV, rotation);
        Paint(dc, Unlined(picture), bounds, scope, flipH, flipV, rotation);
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
        return FillReader.Create(scope.Theme.Fill(Units.Int(reference.Attr("idx"))), scope.ForTheme, bounds, scope.Color(reference));
    }

    public static LineStyle? Line(ShapeAppearance shape, DrawingScope scope, Rect bounds)
    {
        var reference = shape.Style?.Child("lnRef");
        return LineReader.Create([.. shape.Chain.Select(p => p.Child("ln")), scope.Theme.Line(Units.Int(reference.Attr("idx")))], scope, bounds, scope.Color(reference));
    }

    public static void Paint(DrawingContext dc, ShapeGeometry geometry, ShapeAppearance shape, Rect bounds, DrawingScope scope, bool flipH = false, bool flipV = false, double rotation = 0)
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
        var (effects, placeholder) = Effects(shape, scope);
        if (EffectReader.Reflection(effects) is { } reflection) EffectReader.PaintReflection(dc, reflection, bounds.Bottom, bounds.Height, PaintBody);
        dc.PushTransform(new MatrixTransform(move));
        if (effects is not null) PaintBehind();
        dc.Pop();
        PaintBody();

        void PaintBody()
        {
            dc.PushTransform(new MatrixTransform(move));
            // 縁のぼかし: 縁から内側へ向かって、だんだん濃くなるマスクを掛ける
            var soft = fill is null || effects?.Child("softEdge") is not { } edge ? 0 : Math.Min(Units.Emu(edge.Attr("rad")), Math.Min(local.Width, local.Height) / 2);
            if (soft >= 0.5)
            {
                var mask = new DrawingGroup();
                using (var m = mask.Open())
                {
                    m.DrawRectangle(Brushes.Transparent, null, local);
                    foreach (var path in geometry.Paths.Where(p => p.Fill != "none")) EffectReader.PaintLayers(m, Colors.Black, 12, i => EffectReader.Resize(path.Geometry, -soft * (i + 0.5) / 12));
                }
                dc.PushOpacityMask(new DrawingBrush(mask) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = local, ViewportUnits = BrushMappingMode.Absolute, Viewport = local });
            }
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
                    if (effects is not null) PaintInnerShadow(path.Geometry);
                }
                if (line is not null && path.Stroke) Stroke(dc, path.Geometry, line);
            }
            if (soft >= 0.5) dc.Pop();
            dc.Pop();
        }

        void PaintBehind()
        {
            if (effects.Child("glow") is { } glow && fill is not null && scope.Color(glow, placeholder) is { A: > 0 } light && Units.Emu(glow.Attr("rad")) is > 0.5 and var radius)
                foreach (var path in geometry.Paths.Where(p => p.Fill != "none")) EffectReader.PaintLayers(dc, light, 10, i => EffectReader.Resize(path.Geometry, Math.Min(radius, 500) * (1 - i / 10.0)));
            if (EffectReader.Shadow(effects, scope, local, placeholder, rotation) is not { } shadow) return;
            dc.PushTransform(new TranslateTransform(shadow.Offset.X * (flipH ? -1 : 1), shadow.Offset.Y * (flipV ? -1 : 1)));
            if (fill is not null)
            {
                foreach (var path in geometry.Paths.Where(p => p.Fill != "none")) EffectReader.PaintBlurred(dc, EffectReader.Transformed(path.Geometry, shadow.Transform), shadow.Color, shadow.Blur);
            }
            else if (line is not null)
            {
                var pen = line.Pen.Clone();
                pen.Brush = ColorReader.Brush(shadow.Color);
                foreach (var path in geometry.Paths.Where(p => p.Stroke)) dc.DrawGeometry(null, pen, EffectReader.Transformed(path.Geometry, shadow.Transform));
            }
            dc.Pop();
        }

        void PaintInnerShadow(System.Windows.Media.Geometry path)
        {
            if (EffectReader.Shadow(effects, scope, local, placeholder, rotation, "innerShdw") is not { } inner) return;
            var moved = EffectReader.Transformed(path, new Matrix(1, 0, 0, 1, inner.Offset.X * (flipH ? -1 : 1), inner.Offset.Y * (flipV ? -1 : 1)));
            var count = inner.Blur < 0.5 ? 1 : 8;
            EffectReader.PaintLayers(dc, inner.Color, count, i => System.Windows.Media.Geometry.Combine(path, EffectReader.Resize(moved, count == 1 ? 0 : -inner.Blur * (i + 0.5) / count), GeometryCombineMode.Exclude, null));
        }
    }

    /// <summary>効果（図形の effectLst → style の effectRef の順）。</summary>
    private static (XElement? Effects, Color? Placeholder) Effects(ShapeAppearance shape, DrawingScope scope)
    {
        if (shape.Chain.Select(p => p.Child("effectLst")).FirstOrDefault(e => e is not null) is { } own) return (own, null);
        var reference = shape.Style?.Child("effectRef");
        return (scope.Theme.Effect(Units.Int(reference.Attr("idx"))), scope.Color(reference));
    }

    /// <summary>塗りも線も無い図形に付けた効果は、中の文字に付く。それ以外は null。</summary>
    public static XElement? EffectsForText(ShapeAppearance shape, DrawingScope scope)
    {
        if (shape.Chain.Select(p => p.Child("effectLst")).FirstOrDefault(e => e is not null) is not { HasElements: true } own) return null;
        var unit = new Rect(0, 0, 1, 1);
        return Fill(shape, scope, unit) is null && Line(shape, scope, unit) is null ? own : null;
    }

    // ---- 線と矢印 ----

    public static void Stroke(DrawingContext dc, System.Windows.Media.Geometry geometry, LineStyle line)
    {
        if (line.Compound is { } parts && line.Head.Kind == ArrowKind.None && line.Tail.Kind == ArrowKind.None)
        {
            StrokeCompound(dc, geometry, line.Pen, parts);
            return;
        }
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

    /// <summary>二重線・三重線。太さの違う帯を引き算して、線を分ける（太さの違う二重線は、真ん中で分かれた二重線で近づける）。</summary>
    private static void StrokeCompound(DrawingContext dc, System.Windows.Media.Geometry geometry, Pen pen, double[] parts)
    {
        System.Windows.Media.Geometry Band(double share)
        {
            var part = pen.Clone();
            part.Thickness = pen.Thickness * share;
            return geometry.GetWidenedPathGeometry(part, 0.05, ToleranceType.Absolute);
        }
        var gap = parts.Length == 3 ? parts[1] : parts[2] + parts[1] * 2;
        dc.DrawGeometry(pen.Brush, null, System.Windows.Media.Geometry.Combine(Band(1), Band(gap), GeometryCombineMode.Exclude, null, 0.05, ToleranceType.Absolute));
        if (parts.Length == 3) return;
        var middle = pen.Clone();
        middle.Thickness = pen.Thickness * parts[2];
        dc.DrawGeometry(null, middle, geometry);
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
}
