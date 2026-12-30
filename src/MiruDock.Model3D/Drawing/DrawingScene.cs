using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using WpfGeometry = System.Windows.Media.Geometry;

namespace MiruDock.Model3D.Drawing;

/// <summary>見ている範囲。Center は図面の座標、Scale は図面の 1 単位の画素数。</summary>
public readonly record struct DrawingView(Point2 Center, double Scale)
{
    /// <summary>図面の全体が、余白を残して入る範囲。</summary>
    public static DrawingView Fit(DrawingBounds bounds, double width, double height)
    {
        if (bounds.IsEmpty || width <= 0 || height <= 0) return new DrawingView(default, 1);
        var margin = Math.Min(24, Math.Min(width, height) * 0.06);
        var sx = bounds.Width > 0 ? (width - margin * 2) / bounds.Width : double.PositiveInfinity;
        var sy = bounds.Height > 0 ? (height - margin * 2) / bounds.Height : double.PositiveInfinity;
        var scale = Math.Min(sx, sy);
        return new DrawingView(bounds.Center, double.IsFinite(scale) && scale > 0 ? scale : 1);
    }

    /// <summary>画面の点（左上が原点）の下にある図面の点を動かさずに、factor 倍にする。</summary>
    public DrawingView ZoomAt(double factor, double x, double y, double width, double height)
    {
        var dx = x - width / 2;
        var dy = height / 2 - y;
        var scale = Scale * factor;
        return new DrawingView(new Point2(Center.X + dx / Scale - dx / scale, Center.Y + dy / Scale - dy / scale), scale);
    }

    public DrawingView Pan(double dx, double dy) => this with { Center = new Point2(Center.X - dx / Scale, Center.Y + dy / Scale) };
}

/// <summary>地の色と、図形の色の調整。</summary>
public readonly record struct DrawingPalette(Color Background, Color Foreground)
{
    public static DrawingPalette Light { get; } = new(Colors.White, Color.FromRgb(0x1A, 0x1A, 0x1A));
    public static DrawingPalette Dark { get; } = new(Color.FromRgb(0x1F, 0x1F, 0x1F), Color.FromRgb(0xEE, 0xEE, 0xEE));

    /// <summary>
    /// 図形の色。CAD の色は黒い地で見る前提のもの（黄・水色など）が多く、白い地では読めないので、
    /// 地との明るさの比が足りないときだけ、色合いを残して暗く（黒い地では明るく）する。
    /// </summary>
    public Color Resolve(DrawingColor color)
    {
        if (color.IsForeground) return Foreground;
        var c = Color.FromRgb((byte)(color.Rgb >> 16), (byte)(color.Rgb >> 8), (byte)color.Rgb);
        var back = Luminance(Background);
        var target = back > 0.5 ? Colors.Black : Colors.White;
        for (var k = 0.0; k < 1; k += 0.05)
        {
            var mixed = Mix(c, target, k);
            var l = Luminance(mixed);
            if ((Math.Max(l, back) + 0.05) / (Math.Min(l, back) + 0.05) >= 2.6) return mixed;
        }
        return target;
    }

    private static Color Mix(Color a, Color b, double k) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));

    internal static double Luminance(Color c)
    {
        static double Linear(byte v)
        {
            var x = v / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
}

/// <summary>
/// 図面を WPF の図形（凍結したジオメトリ）にしたもの。どのスレッドでも作れて、描ける。
/// 座標は図面の中心からの差にして持つ（測量図のような大きな座標でも、描画の単精度で形が崩れないように）。
/// </summary>
public sealed class DrawingScene
{
    private sealed record Stroke(StrokeStyle Style, List<(Rect Bounds, WpfGeometry Geometry)> Chunks);

    private sealed record Shape(DrawingColor Color, bool Translucent, Rect Bounds, WpfGeometry Geometry);

    private readonly List<Stroke> _strokes = [];
    private readonly List<Shape> _fills = [];
    private readonly List<Shape> _texts = [];
    private readonly List<(Point Position, DrawingColor Color)> _points = [];
    private readonly Point2 _origin;

    private DrawingScene(DrawingModel model)
    {
        Model = model;
        _origin = model.Bounds.Center;
        Bounds = model.ShapeBounds;
    }

    public DrawingModel Model { get; }

    /// <summary>図形の全体が入る四角（図面の座標）。文字の実際の幅も入る。</summary>
    public DrawingBounds Bounds { get; private set; }

    public static DrawingScene Create(DrawingModel model, CancellationToken cancellationToken = default)
    {
        var scene = new DrawingScene(model);
        foreach (var (style, paths) in model.Strokes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scene._strokes.Add(new Stroke(style, paths.Select(p => (scene.Local(p.Bounds), (WpfGeometry)scene.ToGeometry(p, filled: false))).ToList()));
        }
        foreach (var fill in model.Fills) scene._fills.Add(new Shape(fill.Color, fill.Translucent, scene.Local(fill.Path.Bounds), scene.ToGeometry(fill.Path, filled: true)));
        foreach (var point in model.Points) scene._points.Add((scene.Local(point.Position), point.Color));
        var typeface = new Typeface(new FontFamily("Yu Gothic UI, Meiryo, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        foreach (var text in model.Texts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scene.TextGeometry(text, typeface) is not { } geometry) continue;
            var b = geometry.Bounds;
            if (b.IsEmpty) continue;
            scene._texts.Add(new Shape(text.Color, false, b, geometry));
            scene.Bounds = scene.Bounds.Include(new Point2(b.Left, b.Top) + scene._origin).Include(new Point2(b.Right, b.Bottom) + scene._origin);
        }
        return scene;
    }

    private Point Local(Point2 p) => new(p.X - _origin.X, p.Y - _origin.Y);

    private Rect Local(DrawingBounds b) => b.IsEmpty ? Rect.Empty : new Rect(Local(new Point2(b.MinX, b.MinY)), Local(new Point2(b.MaxX, b.MaxY)));

    private StreamGeometry ToGeometry(DrawingPath path, bool filled)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var context = geometry.Open())
        {
            var at = 0;
            for (var i = 0; i < path.Ops.Count; i++)
            {
                switch (path.Ops[i])
                {
                    case PathOp.Move:
                        // 閉じるかどうかは始点で決める必要があるので、次の Move までに Close があるかを見る
                        var closed = false;
                        for (var j = i + 1; j < path.Ops.Count && path.Ops[j] != PathOp.Move; j++) closed |= path.Ops[j] == PathOp.Close;
                        context.BeginFigure(Local(path.Points[at++]), filled, closed);
                        break;
                    case PathOp.Line:
                        context.LineTo(Local(path.Points[at++]), true, true);
                        break;
                    case PathOp.Cubic:
                        context.BezierTo(Local(path.Points[at]), Local(path.Points[at + 1]), Local(path.Points[at + 2]), true, true);
                        at += 3;
                        break;
                }
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private WpfGeometry? TextGeometry(DrawingText text, Typeface typeface)
    {
        const double em = 100;
        var cap = typeface.CapsHeight * em;
        var toDrawing = text.Height / cap;
        var formatted = new FormattedText(text.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, em, Brushes.Black, 1)
        {
            // 行の間隔は、文字の高さの 5/3 倍が DXF の基準
            LineHeight = cap * 5 / 3 * text.LineSpacing,
            Trimming = TextTrimming.None,
        };
        // 折り返しの幅は少し余らせる（書体が元の CAD と違い、ちょうどの幅で書いた文字が折り返さないように）
        // 幅より長い語は、途中で切らずにはみ出させる
        var box = text.WrapWidth > 0 ? Math.Max(text.WrapWidth / toDrawing * 1.08, LongestWord(text.Text, typeface, em) + 1) : formatted.WidthIncludingTrailingWhitespace + 1;
        formatted.MaxTextWidth = Math.Clamp(box, 1, 3_000_000);
        formatted.TextAlignment = (text.LineAlign ?? text.HAlign) switch { TextHAlign.Center => TextAlignment.Center, TextHAlign.Right => TextAlignment.Right, _ => TextAlignment.Left };
        var geometry = formatted.BuildGeometry(default);
        var ink = geometry.Bounds;
        if (ink.IsEmpty) return null;
        var width = formatted.WidthIncludingTrailingWhitespace;
        var lines = Math.Max(1, (int)Math.Round(formatted.Height / formatted.LineHeight));
        // 書く所の左端（行の寄せは、この幅の中でそろっている）
        var x = text.HAlign switch { TextHAlign.Center => -formatted.MaxTextWidth / 2, TextHAlign.Right => -formatted.MaxTextWidth, _ => 0 };
        var first = formatted.Baseline;
        var last = first + (lines - 1) * formatted.LineHeight;
        var y = text.VAlign switch
        {
            TextVAlign.Top => first - cap,
            TextVAlign.Middle => (first - cap + last) / 2,
            TextVAlign.Bottom when lines == 1 => first + cap * 0.3,
            _ => last,
        };
        var wide = text.FitWidth > 0 && width > 0 ? text.FitWidth / (width * toDrawing) : text.WidthFactor;
        var matrix = Matrix.Identity;
        matrix.Translate(x, -y);
        matrix.Scale(toDrawing * wide, text.FitKeepsRatio && text.FitWidth > 0 ? -toDrawing * wide : -toDrawing);
        if (text.Oblique != 0) matrix.Append(new Matrix(1, 0, Math.Tan(Math.Clamp(text.Oblique, -80, 80) * Math.PI / 180), 1, 0, 0));
        var t = text.Transform;
        matrix.Append(new Matrix(t.A, t.B, t.C, t.D, t.E - _origin.X, t.F - _origin.Y));
        if (!matrix.HasInverse) return null;
        var group = new GeometryGroup { FillRule = FillRule.Nonzero, Transform = new MatrixTransform(matrix) };
        group.Children.Add(geometry);
        group.Freeze();
        return group;
    }

    /// <summary>空白でも日本語の文字の間でも折り返せない、いちばん長い語の幅（FormattedText.MinWidth は改行のある文では小さく出る）。</summary>
    private static double LongestWord(string text, Typeface typeface, double em)
    {
        var words = new List<string>();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] < 0x2E80) continue;
            if (i > start) words.Add(text[start..i]);
            start = i + 1;
        }
        // 字数の多い 3 つだけを測る（字の幅の違いで順が入れ替わっても足りるように）
        return words.OrderByDescending(w => w.Length).Take(3)
            .Select(w => new FormattedText(w, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, em, Brushes.Black, 1).WidthIncludingTrailingWhitespace)
            .DefaultIfEmpty(0).Max();
    }

    /// <summary>width × height の画素に描く。lineWidth は細線の太さ（画素）。</summary>
    public void Draw(DrawingContext context, DrawingView view, int width, int height, double lineWidth, DrawingPalette palette)
    {
        context.DrawRectangle(Frozen(palette.Background), null, new Rect(0, 0, width, height));
        var s = view.Scale;
        var cx = view.Center.X - _origin.X;
        var cy = view.Center.Y - _origin.Y;
        var visible = new Rect(new Point(cx - (width / 2.0 + 2) / s, cy - (height / 2.0 + 2) / s), new Point(cx + (width / 2.0 + 2) / s, cy + (height / 2.0 + 2) / s));
        context.PushTransform(new MatrixTransform(s, 0, 0, -s, width / 2.0 - cx * s, height / 2.0 + cy * s));
        foreach (var fill in _fills)
        {
            if (!visible.IntersectsWith(fill.Bounds)) continue;
            var color = palette.Resolve(fill.Color);
            if (fill.Translucent) color.A = 0x40;
            context.DrawGeometry(Frozen(color), null, fill.Geometry);
        }
        foreach (var stroke in _strokes)
        {
            var pen = PenFor(stroke.Style, s, lineWidth, palette);
            // 太さのある線は、線の中心が外にあっても見えることがある
            var area = visible;
            area.Inflate(stroke.Style.Width / 2, stroke.Style.Width / 2);
            foreach (var (bounds, geometry) in stroke.Chunks)
            {
                if (area.IntersectsWith(bounds)) context.DrawGeometry(null, pen, geometry);
            }
        }
        foreach (var text in _texts)
        {
            if (visible.IntersectsWith(text.Bounds)) context.DrawGeometry(Frozen(palette.Resolve(text.Color)), null, text.Geometry);
        }
        context.Pop();
        foreach (var (position, color) in _points)
        {
            if (!visible.Contains(position)) continue;
            var pen = new Pen(Frozen(palette.Resolve(color)), lineWidth);
            var x = (position.X - cx) * s + width / 2.0;
            var y = height / 2.0 - (position.Y - cy) * s;
            context.DrawLine(pen, new Point(x - 3 * lineWidth, y), new Point(x + 3 * lineWidth, y));
            context.DrawLine(pen, new Point(x, y - 3 * lineWidth), new Point(x, y + 3 * lineWidth));
        }
    }

    private static Pen PenFor(StrokeStyle style, double scale, double lineWidth, DrawingPalette palette)
    {
        var thickness = Math.Max(lineWidth, style.Width * scale) / scale;
        var pen = new Pen(Frozen(palette.Resolve(style.Color)), thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Round };
        // 破線は、模様の 1 回分が見て分かる大きさのときだけ（全体を見ているときは実線）
        if (style.Dash.Count >= 2 && style.Dash.Sum(Math.Abs) * scale >= 6 * lineWidth)
        {
            pen.DashStyle = new DashStyle(Dashes(style.Dash, thickness), 0);
            pen.DashCap = PenLineCap.Flat;
        }
        pen.Freeze();
        return pen;
    }

    /// <summary>「正 = 線・負 = 空き・0 = 点」を、線から始まって線と空きが交互に並ぶ長さ（線の太さが 1）にする。</summary>
    internal static List<double> Dashes(IReadOnlyList<double> pattern, double thickness)
    {
        var result = new List<double>();
        foreach (var d in pattern)
        {
            var isGap = d < 0;
            var length = d == 0 ? 1 : Math.Abs(d) / thickness;
            // 同じ種類が続いたら 1 つにまとめ、空きから始まるなら長さ 0 の線を置く
            if (isGap == (result.Count % 2 == 1)) result.Add(length);
            else if (result.Count > 0) result[^1] += length;
            else result.AddRange([0, length]);
        }
        if (result.Count % 2 == 1) result.Add(0);
        return result;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// 図面を画像に描く専用のスレッド。WPF のソフトウェア描画（RenderTargetBitmap）を UI スレッドの外で行う
/// （線が多い図面でも、動かしている間に画面が固まらないように）。
/// </summary>
internal static class DrawingRenderThread
{
    private static readonly Lazy<Dispatcher> Instance = new(Start);

    [ThreadStatic] private static RenderTargetBitmap? _bitmap;

    public static Dispatcher Dispatcher => Instance.Value;

    private static Dispatcher Start()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            // ready は dispatcher を受け取った側が片付ける
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "MiruDock drawing render",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    /// <summary>描いて buffer（BGRA、幅 × 高さ以上）に写す。Dispatcher のスレッドで呼ぶ。</summary>
    public static void Render(DrawingScene? scene, DrawingView view, int width, int height, double lineWidth, DrawingPalette palette, uint[] buffer)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            if (scene is null) context.DrawRectangle(new SolidColorBrush(palette.Background), null, new Rect(0, 0, width, height));
            else scene.Draw(context, view, width, height, lineWidth, palette);
        }
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height) _bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        else _bitmap.Clear();
        _bitmap.Render(visual);
        _bitmap.CopyPixels(new Int32Rect(0, 0, width, height), buffer, width * 4, 0);
    }
}
