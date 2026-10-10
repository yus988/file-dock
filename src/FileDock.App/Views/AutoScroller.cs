using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Views;

/// <summary>
/// 中ボタンの自動スクロール（Windows と同じ。DESIGN 4.3）。押した位置に起点の印を出し、マウスと起点の距離に比例した速さでスクロールする。
/// 押したまま動かして離すと終わる。動かさずに離すと続け、次のクリック・Esc・ホイールで終わる。
/// マウスは呼び出し側の要素（captureTarget）が捕まえる（ListBox は自分で捕まえたマウスを左ボタンが離れていると放すので、一覧には捕まえさせない）。
/// </summary>
internal sealed class AutoScroller
{
    private readonly UIElement _captureTarget;
    private readonly FrameworkElement _surface;
    private readonly Func<ScrollViewer?> _scrollViewer;
    private readonly Func<double> _verticalUnit;
    private AutoScrollAdorner? _adorner;
    private Point _origin;
    private bool _pressed;
    private bool _moved;
    private TimeSpan _lastFrame;
    private double _pendingX;
    private double _pendingY;
    private bool _forCapture;

    /// <param name="captureTarget">マウスを捕まえる要素（イベントはここに届く）。</param>
    /// <param name="surface">起点の印を出し、マウスの位置を測る要素（一覧）。</param>
    /// <param name="scrollViewer">スクロールする ScrollViewer。</param>
    /// <param name="verticalUnit">縦の位置の 1 単位のピクセル数（項目単位のスクロールなら行の高さ、ピクセル単位なら 1）。</param>
    public AutoScroller(UIElement captureTarget, FrameworkElement surface, Func<ScrollViewer?> scrollViewer, Func<double> verticalUnit)
    {
        _captureTarget = captureTarget;
        _surface = surface;
        _scrollViewer = scrollViewer;
        _verticalUnit = verticalUnit;
        captureTarget.LostMouseCapture += (_, _) => Stop();
    }

    public bool IsActive { get; private set; }

    /// <summary>ボタンを押したまま（離していない）か。</summary>
    public bool IsPressed => IsActive && _pressed;

    /// <summary>
    /// origin（surface の座標）から始める。スクロールできなければ始めない。
    /// forCapture は確認用（キャプチャモード）: マウスを捕まえず、カーソルも変えず、マウスの位置でも動かない（ユーザーの操作を奪わないように）。
    /// </summary>
    public bool Start(Point origin, bool forCapture = false)
    {
        if (IsActive || _scrollViewer() is not { } sv || (sv.ScrollableHeight <= 0 && sv.ScrollableWidth <= 0)) return false;
        if (!forCapture && !_captureTarget.CaptureMouse()) return false;
        _forCapture = forCapture;
        IsActive = true;
        _origin = origin;
        _pressed = true;
        _moved = false;
        _pendingX = _pendingY = 0;
        _lastFrame = TimeSpan.Zero;
        if (AdornerLayer.GetAdornerLayer(_surface) is { } layer)
        {
            _adorner = new AutoScrollAdorner(_surface, origin, horizontal: sv.ScrollableWidth > 0, vertical: sv.ScrollableHeight > 0);
            layer.Add(_adorner);
        }
        if (forCapture) return true;
        UpdateCursor(origin);
        CompositionTarget.Rendering += OnRendering;
        return true;
    }

    /// <summary>マウスの移動。押したまま一定以上動いたら、離したときに終わる。</summary>
    public void OnMouseMove(Point position)
    {
        if (!IsActive) return;
        if (_forCapture) return;
        if (_pressed && AutoScrollMath.Distance(position - _origin) > AutoScrollMath.DragThreshold) _moved = true;
        UpdateCursor(position);
    }

    /// <summary>中ボタンを離した。動かしていなければ続ける（次のクリックで終わる）。</summary>
    public void OnMiddleButtonUp()
    {
        if (!IsActive) return;
        _pressed = false;
        if (_moved) Stop();
    }

    public void Stop()
    {
        if (!IsActive) return;
        IsActive = false;
        CompositionTarget.Rendering -= OnRendering;
        if (_adorner is not null && AdornerLayer.GetAdornerLayer(_surface) is { } layer) layer.Remove(_adorner);
        _adorner = null;
        if (_forCapture) return;
        Mouse.OverrideCursor = null;
        if (_captureTarget.IsMouseCaptured) _captureTarget.ReleaseMouseCapture();
    }

    /// <summary>確認用（キャプチャモード）: マウスが起点から offset の位置にあるとして seconds 秒ぶんスクロールする。</summary>
    internal void AdvanceForCapture(Vector offset, double seconds) => Scroll(offset, seconds);

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsActive) return;
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        if (now == _lastFrame) return;
        var dt = _lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Clamp((now - _lastFrame).TotalSeconds, 0.001, 0.1);
        _lastFrame = now;
        Scroll(Mouse.GetPosition(_surface) - _origin, dt);
    }

    private void Scroll(Vector offset, double seconds)
    {
        if (_scrollViewer() is not { } sv) return;
        var unit = Math.Max(1, _verticalUnit());
        if (sv.ScrollableHeight > 0)
        {
            _pendingY += AutoScrollMath.Speed(offset.Y) * seconds / unit;
            // 項目単位のスクロールは端数を溜めてから動かす（小さな値は切り捨てられて動かないため）
            var step = unit > 1 ? Math.Truncate(_pendingY) : _pendingY;
            if (step != 0)
            {
                sv.ScrollToVerticalOffset(sv.VerticalOffset + step);
                _pendingY -= step;
            }
        }
        if (sv.ScrollableWidth > 0)
        {
            _pendingX += AutoScrollMath.Speed(offset.X) * seconds;
            if (Math.Abs(_pendingX) >= 1)
            {
                var step = Math.Truncate(_pendingX);
                sv.ScrollToHorizontalOffset(sv.HorizontalOffset + step);
                _pendingX -= step;
            }
        }
    }

    private void UpdateCursor(Point position)
    {
        var sv = _scrollViewer();
        var d = position - _origin;
        var dx = sv is { ScrollableWidth: > 0 } ? Math.Sign(AutoScrollMath.Speed(d.X)) : 0;
        var dy = sv is { ScrollableHeight: > 0 } ? Math.Sign(AutoScrollMath.Speed(d.Y)) : 0;
        Mouse.OverrideCursor = (dx, dy) switch
        {
            (0, < 0) => Cursors.ScrollN,
            (0, > 0) => Cursors.ScrollS,
            (< 0, 0) => Cursors.ScrollW,
            (> 0, 0) => Cursors.ScrollE,
            (< 0, < 0) => Cursors.ScrollNW,
            (> 0, < 0) => Cursors.ScrollNE,
            (< 0, > 0) => Cursors.ScrollSW,
            (> 0, > 0) => Cursors.ScrollSE,
            _ => sv is { ScrollableWidth: > 0 } && sv.ScrollableHeight > 0 ? Cursors.ScrollAll
                : sv is { ScrollableWidth: > 0 } ? Cursors.ScrollWE : Cursors.ScrollNS,
        };
    }
}

/// <summary>自動スクロールの速さ（Windows の中ボタンのスクロールに近い感じ）。</summary>
internal static class AutoScrollMath
{
    /// <summary>起点のまわりの動かない範囲（DIP）。</summary>
    public const double DeadZone = 12;

    /// <summary>押したまま、これより動かしたら「ドラッグ」（離すと終わる）。</summary>
    public const double DragThreshold = 6;

    /// <summary>起点からの距離 1 DIP あたりの速さ（DIP / 秒）。</summary>
    public const double SpeedPerDip = 9;

    public const double MaxSpeed = 6000;

    public static double Distance(Vector v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);

    /// <summary>起点からの距離（片方の軸、符号付き）からその軸の速さ（DIP / 秒、符号付き）。</summary>
    public static double Speed(double offset)
    {
        var d = Math.Abs(offset) - DeadZone;
        if (d <= 0) return 0;
        return Math.Sign(offset) * Math.Min(MaxSpeed, d * SpeedPerDip);
    }
}

/// <summary>自動スクロールの起点の印（丸と、スクロールできる向きの三角）。</summary>
internal sealed class AutoScrollAdorner : Adorner
{
    private const double Radius = 13;
    private readonly Point _origin;
    private readonly bool _horizontal;
    private readonly bool _vertical;

    public AutoScrollAdorner(UIElement adorned, Point origin, bool horizontal, bool vertical) : base(adorned)
    {
        _origin = origin;
        _horizontal = horizontal;
        _vertical = vertical;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var fill = TryFindResource("StatusBackgroundBrush") as Brush ?? Brushes.White;
        var ink = TryFindResource("GlyphBrush") as Brush ?? Brushes.Black;
        var edge = TryFindResource("HintTextBrush") as Brush ?? Brushes.Gray;
        dc.DrawEllipse(fill, new Pen(edge, 1), _origin, Radius, Radius);
        dc.DrawEllipse(ink, null, _origin, 1.6, 1.6);
        if (_vertical)
        {
            dc.DrawGeometry(ink, null, Triangle(new Vector(0, -1)));
            dc.DrawGeometry(ink, null, Triangle(new Vector(0, 1)));
        }
        if (_horizontal)
        {
            dc.DrawGeometry(ink, null, Triangle(new Vector(-1, 0)));
            dc.DrawGeometry(ink, null, Triangle(new Vector(1, 0)));
        }
    }

    /// <summary>direction の向きを指す小さな三角（丸の内側の縁の近く）。</summary>
    private Geometry Triangle(Vector direction)
    {
        var tip = _origin + direction * 9.5;
        var baseCenter = _origin + direction * 5;
        var side = new Vector(-direction.Y, direction.X) * 3.5;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(tip, isFilled: true, isClosed: true);
            ctx.LineTo(baseCenter + side, false, false);
            ctx.LineTo(baseCenter - side, false, false);
        }
        g.Freeze();
        return g;
    }
}
