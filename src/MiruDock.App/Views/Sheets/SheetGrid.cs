using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiruDock.Documents.Sheets;

namespace MiruDock.App.Views.Sheets;

/// <summary>
/// 表の格子（行番号・列の見出し・セル・画像・選択）。見えている行・列だけを自前で描く。
/// 表の地はどのテーマでも白い紙のまま（Excel の塗り・文字の色は白い地が前提）。見出しの色はテーマに従う。
/// 位置は拡大率を掛けた DIP。Offset は、固定した行・列の後ろから数えた送りの量。
/// </summary>
internal sealed partial class SheetGrid : FrameworkElement
{
    public const double MinZoom = 0.5;
    public const double MaxZoom = 3;
    private const double HeaderHeight = 20;
    // 固定した行・列がこれより広い割合を占めるなら固定しない（狭いパネルで、残りを送って見られなくなるため）
    private const double MaxFrozenShare = 0.6;

    private static readonly double[] ZoomSteps = [0.5, 0.6, 0.7, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3];

    public static readonly DependencyProperty HeaderBackgroundProperty = RegisterBrush(nameof(HeaderBackground));
    public static readonly DependencyProperty HeaderForegroundProperty = RegisterBrush(nameof(HeaderForeground));
    public static readonly DependencyProperty HeaderSelectedProperty = RegisterBrush(nameof(HeaderSelected));
    public static readonly DependencyProperty HeaderLineProperty = RegisterBrush(nameof(HeaderLine));
    public static readonly DependencyProperty AccentProperty = RegisterBrush(nameof(Accent));
    /// <summary>表の外（使わない行・列を隠したシートの、紙の外側）の地。</summary>
    public static readonly DependencyProperty OutsideProperty = RegisterBrush(nameof(Outside));

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(SheetGrid),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((SheetGrid)d)._headerTexts.Clear()));

    public Brush? HeaderBackground => (Brush?)GetValue(HeaderBackgroundProperty);
    public Brush? HeaderForeground => (Brush?)GetValue(HeaderForegroundProperty);
    public Brush? HeaderSelected => (Brush?)GetValue(HeaderSelectedProperty);
    public Brush? HeaderLine => (Brush?)GetValue(HeaderLineProperty);
    public Brush? Accent => (Brush?)GetValue(AccentProperty);
    public Brush? Outside => (Brush?)GetValue(OutsideProperty);

    private SheetLayout? _layout;
    private double _zoom = 1;
    private Vector _offset;

    public SheetGrid()
    {
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
    }

    /// <summary>送りの範囲か位置が変わった（スクロールバーの更新用）。</summary>
    public event Action? ScrollChanged;

    public event Action? SelectionChanged;

    public event Action? ZoomChanged;

    public SheetLayout? Layout => _layout;

    public double Zoom => _zoom;

    /// <summary>表を差し替える（選択は左上、位置は先頭）。</summary>
    public void SetLayout(SheetLayout? layout)
    {
        _layout = layout;
        _texts.Clear();
        _offset = default;
        _dragging = DragKind.None;
        ReleaseMouseCapture();
        ResetSelection();
        InvalidateVisual();
        ScrollChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height);

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Offset = _offset;
        ScrollChanged?.Invoke();
    }

    // ---- 寸法 ----

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    /// <summary>物理ピクセルの境目にそろえる（線がにじまないように）。</summary>
    private double Snap(double value) => Math.Round(value * PixelsPerDip) / PixelsPerDip;

    private double HeaderWidth
    {
        get
        {
            var last = _layout is null ? 1 : Math.Max(100, _layout.Sheet.RowCount);
            return 14 + 7 * last.ToString().Length;
        }
    }

    // 1 行目の上・1 列目の左の罫線が見出しの下に隠れないように、紙を 1 ピクセルずらす
    private double PaperInset => 1 / PixelsPerDip;

    private double PaperLeft => Snap(HeaderWidth) + PaperInset;

    private double PaperTop => HeaderHeight + PaperInset;

    private Size PaperSize => new(Math.Max(0, ActualWidth - PaperLeft), Math.Max(0, ActualHeight - PaperTop));

    /// <summary>今の大きさで実際に固定する行・列の数。</summary>
    internal (int Rows, int Columns) EffectiveFrozen
    {
        get
        {
            if (_layout is null) return default;
            var paper = PaperSize;
            var rows = _layout.Sheet.FrozenRows;
            var columns = _layout.Sheet.FrozenColumns;
            return (_layout.Rows.PositionOf(rows) * _zoom <= paper.Height * MaxFrozenShare ? rows : 0,
                _layout.Columns.PositionOf(columns) * _zoom <= paper.Width * MaxFrozenShare ? columns : 0);
        }
    }

    private Size FrozenSize
    {
        get
        {
            if (_layout is null) return default;
            var (rows, columns) = EffectiveFrozen;
            return new Size(Snap(_layout.Columns.PositionOf(columns) * _zoom), Snap(_layout.Rows.PositionOf(rows) * _zoom));
        }
    }

    /// <summary>送れる部分の見えている大きさ。</summary>
    public Size Viewport
    {
        get
        {
            var paper = PaperSize;
            var frozen = FrozenSize;
            return new Size(Math.Max(0, paper.Width - frozen.Width), Math.Max(0, paper.Height - frozen.Height));
        }
    }

    /// <summary>送れる部分の全体の大きさ（表の終わりに 1 行・1 列ほどの余白を付ける）。</summary>
    public Size Extent
    {
        get
        {
            if (_layout is null) return default;
            var frozen = FrozenSize;
            return new Size(
                Math.Max(0, _layout.Used.Width * _zoom - frozen.Width + _layout.Columns.DefaultSize * _zoom / 2),
                Math.Max(0, _layout.Used.Height * _zoom - frozen.Height + _layout.Rows.DefaultSize * _zoom));
        }
    }

    public Vector Offset
    {
        get => _offset;
        set
        {
            var extent = Extent;
            var viewport = Viewport;
            var next = new Vector(
                Math.Clamp(value.X, 0, Math.Max(0, extent.Width - viewport.Width)),
                Math.Clamp(value.Y, 0, Math.Max(0, extent.Height - viewport.Height)));
            if (next == _offset) return;
            _offset = next;
            InvalidateVisual();
            ScrollChanged?.Invoke();
        }
    }

    // ---- 拡大縮小 ----

    /// <summary>拡大率を変える。anchor（この要素の座標）の下のセルを動かさない。</summary>
    public void SetZoom(double zoom, Point? anchor = null)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (zoom == _zoom) return;
        var at = anchor ?? new Point(PaperLeft, PaperTop);
        var before = FrozenSize;
        var x = at.X - PaperLeft - before.Width;
        var y = at.Y - PaperTop - before.Height;
        var ratio = zoom / _zoom;
        // 固定した部分の幅も拡大率で変わるので、送れる部分の中の位置で合わせる
        var contentX = (before.Width + _offset.X + x) * ratio;
        var contentY = (before.Height + _offset.Y + y) * ratio;
        _zoom = zoom;
        _texts.Clear();
        var after = FrozenSize;
        InvalidateVisual();
        Offset = new Vector(
            x < 0 ? _offset.X * ratio : contentX - after.Width - (at.X - PaperLeft - after.Width),
            y < 0 ? _offset.Y * ratio : contentY - after.Height - (at.Y - PaperTop - after.Height));
        ScrollChanged?.Invoke();
        ZoomChanged?.Invoke();
    }

    /// <summary>1 段ずつ拡大（steps > 0）・縮小。</summary>
    public void StepZoom(int steps, Point? anchor = null)
    {
        var index = Array.FindIndex(ZoomSteps, z => z >= _zoom - 0.001);
        SetZoom(ZoomSteps[Math.Clamp(index + steps, 0, ZoomSteps.Length - 1)], anchor);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_layout is null) return;
        var notches = e.Delta / 120.0;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            StepZoom(e.Delta > 0 ? 1 : -1, e.GetPosition(this));
        }
        else
        {
            var step = notches * Math.Max(1, SystemParameters.WheelScrollLines) * 20 * _zoom;
            Offset = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? new Vector(_offset.X - step * 2, _offset.Y) : new Vector(_offset.X, _offset.Y - step);
        }
        e.Handled = true;
    }

    /// <summary>セルが見える位置まで送る。</summary>
    public void ScrollIntoView(int row, int column)
    {
        if (_layout is null) return;
        var (frozenRows, frozenColumns) = EffectiveFrozen;
        var frozen = FrozenSize;
        var viewport = Viewport;
        var next = _offset;
        if (column >= frozenColumns) next.X = Reveal(next.X, viewport.Width, _layout.Columns.PositionOf(column) * _zoom - frozen.Width, _layout.Columns.SizeOf(column) * _zoom);
        if (row >= frozenRows) next.Y = Reveal(next.Y, viewport.Height, _layout.Rows.PositionOf(row) * _zoom - frozen.Height, _layout.Rows.SizeOf(row) * _zoom);
        Offset = next;

        static double Reveal(double offset, double viewport, double start, double size)
        {
            if (start < offset) return start;
            return start + size > offset + viewport ? Math.Min(start, start + size - viewport) : offset;
        }
    }
}
