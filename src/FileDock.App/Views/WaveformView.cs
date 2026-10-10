using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Views;

/// <summary>
/// 音声の波形（DESIGN 4.14）。ピーク列を上下対称の塗りで描き、再生済みの部分をアクセント色、再生位置に縦線を引く。
/// クリック・ドラッグで Seeking（ドラッグ中）/ SeekCompleted（離したとき）を出す。位置はすべて 0〜1 の比。
/// 波形の形はピーク列か大きさが変わったときだけ作り直す（再生位置の更新では縦線と塗り分けだけ描き直す）。
/// </summary>
public sealed class WaveformView : FrameworkElement
{
    // 色はテーマのリソースを参照する（DESIGN 4.12。テーマの切替で描き直す）
    public static readonly DependencyProperty PlayedBrushProperty = DependencyProperty.Register(
        nameof(PlayedBrush), typeof(Brush), typeof(WaveformView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RestBrushProperty = DependencyProperty.Register(
        nameof(RestBrush), typeof(Brush), typeof(WaveformView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlayheadBrushProperty = DependencyProperty.Register(
        nameof(PlayheadBrush), typeof(Brush), typeof(WaveformView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineBrushProperty = DependencyProperty.Register(
        nameof(BaselineBrush), typeof(Brush), typeof(WaveformView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private float[] _peaks = [];
    private double _position = -1;
    private bool _dragging;
    private Geometry? _geometry;
    private Size _geometrySize;

    /// <summary>ドラッグ中の位置（0〜1）。</summary>
    public event EventHandler<double>? Seeking;

    /// <summary>クリック・ドラッグを離した位置（0〜1）。</summary>
    public event EventHandler<double>? SeekCompleted;

    public WaveformView()
    {
        Focusable = false;
        SnapsToDevicePixels = true;
        SetResourceReference(PlayedBrushProperty, "WaveformPlayedBrush");
        SetResourceReference(RestBrushProperty, "WaveformRestBrush");
        SetResourceReference(PlayheadBrushProperty, "WaveformPlayheadBrush");
        SetResourceReference(BaselineBrushProperty, "WaveformBaselineBrush");
    }

    public Brush? PlayedBrush
    {
        get => (Brush?)GetValue(PlayedBrushProperty);
        set => SetValue(PlayedBrushProperty, value);
    }

    public Brush? RestBrush
    {
        get => (Brush?)GetValue(RestBrushProperty);
        set => SetValue(RestBrushProperty, value);
    }

    public Brush? PlayheadBrush
    {
        get => (Brush?)GetValue(PlayheadBrushProperty);
        set => SetValue(PlayheadBrushProperty, value);
    }

    public Brush? BaselineBrush
    {
        get => (Brush?)GetValue(BaselineBrushProperty);
        set => SetValue(BaselineBrushProperty, value);
    }

    /// <summary>0〜1 のピーク列（空なら基線だけ）。</summary>
    public float[] Peaks
    {
        get => _peaks;
        set
        {
            _peaks = value ?? [];
            _geometry = null;
            InvalidateVisual();
        }
    }

    /// <summary>再生位置（0〜1。負なら縦線を出さない）。ドラッグ中は外からの更新を無視する。</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (_dragging) return;
            SetPositionCore(value);
        }
    }

    public bool IsDragging => _dragging;

    private void SetPositionCore(double value)
    {
        value = value < 0 || double.IsNaN(value) ? -1 : Math.Min(value, 1);
        if (Math.Abs(value - _position) < 1e-6) return;
        _position = value;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 120 : availableSize.Height);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        // 透明でもクリックを受けるよう背景を塗る
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var mid = Math.Round(h / 2) + 0.5;
        dc.DrawLine(new Pen(BaselineBrush, 1), new Point(0, mid), new Point(w, mid));
        if (_peaks.Length > 0)
        {
            var size = new Size(w, h);
            if (_geometry is null || _geometrySize != size)
            {
                _geometry = BuildGeometry(_peaks, w, h);
                _geometrySize = size;
            }
            if (_position <= 0)
            {
                dc.DrawGeometry(RestBrush, null, _geometry);
            }
            else
            {
                var x = _position * w;
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, x, h)));
                dc.DrawGeometry(PlayedBrush, null, _geometry);
                dc.Pop();
                dc.PushClip(new RectangleGeometry(new Rect(x, 0, Math.Max(0, w - x), h)));
                dc.DrawGeometry(RestBrush, null, _geometry);
                dc.Pop();
            }
        }
        if (_position >= 0)
        {
            var x = Math.Round(_position * w) + 0.25;
            dc.DrawLine(new Pen(PlayheadBrush, 1.5), new Point(x, 0), new Point(x, h));
        }
    }

    /// <summary>1 デバイス独立ピクセルにつき 1 本の縦棒（上下対称）を 1 つの塗りの形にまとめる。</summary>
    internal static Geometry BuildGeometry(float[] peaks, double width, double height)
    {
        var columns = Math.Max(1, (int)Math.Floor(width));
        var half = height / 2;
        var top = new Point[columns];
        for (var c = 0; c < columns; c++)
        {
            // この列に入るピークの最大
            var from = (int)((long)c * peaks.Length / columns);
            var to = (int)Math.Max(from + 1, (long)(c + 1) * peaks.Length / columns);
            float peak = 0;
            for (var i = from; i < to && i < peaks.Length; i++) peak = Math.Max(peak, peaks[i]);
            var amp = Math.Max(0.5, peak * (half - 2));
            top[c] = new Point(c + 0.5, half - amp);
        }
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, half), true, true);
            ctx.PolyLineTo(top, false, false);
            ctx.LineTo(new Point(columns, half), false, false);
            var bottom = new Point[columns];
            for (var c = 0; c < columns; c++)
            {
                var p = top[columns - 1 - c];
                bottom[c] = new Point(p.X, height - p.Y);
            }
            ctx.PolyLineTo(bottom, false, false);
        }
        geometry.Freeze();
        return geometry;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (ActualWidth <= 0) return;
        _dragging = CaptureMouse();
        var p = Fraction(e);
        SetPositionCore(p);
        Seeking?.Invoke(this, p);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var p = Fraction(e);
        SetPositionCore(p);
        Seeking?.Invoke(this, p);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        var p = Fraction(e);
        _dragging = false;
        ReleaseMouseCapture();
        SetPositionCore(p);
        SeekCompleted?.Invoke(this, p);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    private double Fraction(MouseEventArgs e) => Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
}
