using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Charts;
using FileDock.Office.Drawings;
using FileDock.Office.Drawings.Texts;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Layout;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Figures;

/// <summary>図 1 つの見た目（画像・図形・グループ・グラフ）。</summary>
internal abstract class Visual
{
    /// <summary>回転（度）と反転。</summary>
    public double Rotation { get; init; }

    public bool FlipH { get; init; }

    public bool FlipV { get; init; }

    /// <summary>bounds は、回転する前の範囲。</summary>
    public void Paint(DrawingContext dc, Rect bounds)
    {
        if (bounds.IsEmpty || !double.IsFinite(bounds.Width + bounds.Height + bounds.X + bounds.Y)) return;
        if (Rotation != 0) dc.PushTransform(new RotateTransform(Rotation, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
        Draw(dc, bounds);
        if (Rotation != 0) dc.Pop();
    }

    protected abstract void Draw(DrawingContext dc, Rect bounds);

    /// <summary>中の文字に合わせて高さが決まる図形の、必要な高さ。決まっていなければ null。</summary>
    public virtual double? FitHeight(double width) => null;
}

internal sealed class PictureVisual(ShapeAppearance shape, XElement picture, DrawingScope scope) : Visual
{
    protected override void Draw(DrawingContext dc, Rect bounds)
    {
        PaintFrameShadow(dc, bounds);
        ShapePainter.PaintPicture(dc, shape, picture, bounds, scope, FlipH, FlipV, Rotation);
    }

    /// <summary>枠線の付いた画像の影は、枠線の外側から広がる。</summary>
    private void PaintFrameShadow(DrawingContext dc, Rect bounds)
    {
        if (shape.Chain.Select(p => p.Child("effectLst")).FirstOrDefault(e => e is not null)?.Child("outerShdw") is not { } shadow) return;
        if (ShapePainter.Line(shape, scope, new Rect(0, 0, bounds.Width, bounds.Height)) is not { } line || shape.Geometry is not { } geometry) return;
        bounds.Inflate(line.Pen.Thickness, line.Pen.Thickness);
        var ns = shadow.Name.Namespace;
        var fill = shape.Chain.Select(p => p.Child("ln")?.Child("solidFill")).FirstOrDefault(f => f is not null);
        if (fill is null) return;
        var frame = new XElement(ns + "spPr", new XElement(geometry), new XElement(fill), new XElement(ns + "ln", new XElement(ns + "noFill")), new XElement(ns + "effectLst", new XElement(shadow)));
        ShapePainter.Paint(dc, new ShapeAppearance(frame), bounds, scope, FlipH, FlipV, Rotation);
    }
}

internal sealed class ChartVisual(string part, DrawingScope scope, CancellationToken cancellationToken) : Visual
{
    protected override void Draw(DrawingContext dc, Rect bounds) => ChartPainter.Paint(dc, scope, part, bounds, cancellationToken);
}

/// <summary>図形の中の文字の置き方。</summary>
internal sealed record TextBoxFormat(Thickness Insets, string? Anchor = null, string? Direction = null, bool Fits = false, bool NoWrap = false)
{
    public static Thickness DefaultInsets { get; } = new(9.6, 4.8, 9.6, 4.8);
}

internal sealed class ShapeVisual(ShapeAppearance shape, DrawingScope scope) : Visual
{
    private Frame? _frame;
    private double _frameWidth;

    public WordDocument? Document { get; init; }

    public List<Block>? Text { get; init; }

    public TextBoxFormat Format { get; init; } = new(TextBoxFormat.DefaultInsets);

    /// <summary>SmartArt の中の文字（DrawingML の書き方）。</summary>
    public TextBody? DrawingText { get; init; }

    private bool IsSideways => Format.Direction is not (null or "horz");

    private Frame Layout(double width)
    {
        if (_frame is null || Math.Abs(_frameWidth - width) > 0.01)
            (_frame, _frameWidth) = (FrameLayout.Create(Document!, Text!, Format.NoWrap ? 5000 : width, vertical: Format.Direction is "eaVert" or "mongolianVert"), width);
        return _frame;
    }

    public override double? FitHeight(double width)
    {
        if (!Format.Fits || Text is null || IsSideways) return null;
        // 角の丸い形などでは、文字の入る範囲が外側より狭い
        var inner = Shapes.TextRect(shape, width, 100_000);
        return Layout(Math.Max(1, inner.Width - Format.Insets.Left - Format.Insets.Right)).Height + Format.Insets.Top + Format.Insets.Bottom + (100_000 - inner.Height);
    }

    protected override void Draw(DrawingContext dc, Rect bounds)
    {
        var area = ShapePainter.Paint(dc, shape, bounds, scope, FlipH, FlipV, Rotation);
        if (DrawingText is not null)
        {
            DrawingText.Draw(dc, area);
            return;
        }
        if (Text is not { Count: > 0 }) return;
        var insets = Format.Insets;
        var inner = new Rect(area.X + insets.Left, area.Y + insets.Top, Math.Max(1, area.Width - insets.Left - insets.Right), Math.Max(1, area.Height - insets.Top - insets.Bottom));
        dc.PushClip(new RectangleGeometry(new Rect(Math.Min(bounds.X, area.X) - 2, Math.Min(bounds.Y, area.Y) - 2, Math.Max(bounds.Width, area.Width) + 4, Math.Max(bounds.Height, area.Height) + 4)));
        if (IsSideways)
        {
            var transform = new TransformGroup();
            var up = Format.Direction == "vert270";
            transform.Children.Add(new RotateTransform(up ? -90 : 90));
            transform.Children.Add(up ? new TranslateTransform(inner.Left, inner.Bottom) : new TranslateTransform(inner.Right, inner.Top));
            dc.PushTransform(transform);
            DrawText(dc, new Rect(0, 0, inner.Height, inner.Width));
            dc.Pop();
        }
        else
        {
            DrawText(dc, inner);
        }
        dc.Pop();
    }

    private void DrawText(DrawingContext dc, Rect inner)
    {
        var frame = Layout(inner.Width);
        var y = Format.Anchor switch { "ctr" or "middle" => inner.Y + (inner.Height - frame.Height) / 2, "b" or "bottom" => inner.Bottom - frame.Height, _ => inner.Y };
        frame.Draw(dc, inner.X, y);
    }
}

/// <summary>グループ。子の位置は、グループの中の座標（inner）で書かれている。</summary>
internal sealed class GroupVisual(Rect inner, IReadOnlyList<(Visual Visual, Rect Bounds)> children) : Visual
{
    protected override void Draw(DrawingContext dc, Rect bounds)
    {
        double scaleX = inner.Width > 0 ? bounds.Width / inner.Width : 1, scaleY = inner.Height > 0 ? bounds.Height / inner.Height : 1;
        if (FlipH || FlipV) dc.PushTransform(new ScaleTransform(FlipH ? -1 : 1, FlipV ? -1 : 1, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
        foreach (var (visual, rect) in children)
        {
            // 90 度前後に回った子は、縦横の倍率が入れ替わる
            var turned = Math.Abs(visual.Rotation % 180) is > 45 and < 135;
            double sx = turned ? scaleY : scaleX, sy = turned ? scaleX : scaleY;
            double centerX = bounds.X + (rect.X + rect.Width / 2 - inner.X) * scaleX, centerY = bounds.Y + (rect.Y + rect.Height / 2 - inner.Y) * scaleY;
            visual.Paint(dc, new Rect(centerX - rect.Width * sx / 2, centerY - rect.Height * sy / 2, rect.Width * sx, rect.Height * sy));
        }
        if (FlipH || FlipV) dc.Pop();
    }
}

internal static class Shapes
{
    public static Rect TextRect(ShapeAppearance shape, double width, double height) => FileDock.Office.Drawings.Shapes.ShapeGeometry.Create(shape.Geometry, width, height).TextRect;

    /// <summary>図形の style の fontRef の色を、中の文字の既定の色にする。</summary>
    public static BlockContext TextContext(XElement? style, DrawingScope scope) =>
        scope.Color(style?.Child("fontRef")) is { } color ? BlockContext.Body with { Run = new RunFormat { DefaultColor = color } } : BlockContext.Body;
}
