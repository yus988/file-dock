using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MiruDock.App.Services;

namespace MiruDock.App.Views.Paged;

/// <summary>
/// ページを縦に並べてスクロールする面（DESIGN 4.14.3）。見えているページとその前後だけ部品を作り、画像を描く
/// （何千ページあっても部品は画面の分だけ）。PagedView の本文と、ページの一覧（小さな絵 + 番号）の両方で使う。
/// </summary>
internal sealed class PageSurface : ScrollViewer
{
    // 描いた画像を残しておく範囲（見えているページの前後）。大きく描いているときはメモリを抑えるため前後 1 ページだけ
    private const int KeepDistance = 3;
    private const int LargePixelWidth = 2000;
    // これより小さく出すページは、2 倍で描いて縮める（Windows の PDF の描画は、小さい文字がつぶれるため）
    private const int SupersampleBelow = 1000;
    private const int MaxPixelWidth = 4096;
    private const double WheelStep = 120;

    private readonly Canvas _canvas = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly Dictionary<int, Slot> _slots = [];
    private readonly DispatcherTimer _renderTimer;
    private readonly bool _isStrip;
    private IPageSource? _source;
    private CancellationTokenSource? _cts;
    private int _generation;
    private bool _rendering;
    private bool _layoutPending;
    private bool _programmaticScroll;
    private int _wheelAccumulator;
    private Point? _panStart;
    private Point _panOffset;
    private bool _panning;

    private PageZoomMode _mode = PageZoomMode.Auto;
    private double _zoom = 1;

    /// <summary>1 ページ分の枠と、描いた幅（物理ピクセル。0 = 未描画）。</summary>
    private sealed class Slot(Border frame, Image image, TextBlock? number)
    {
        public Border Frame { get; } = frame;
        public Image Image { get; } = image;
        public TextBlock? Number { get; } = number;
        public int RenderedWidth { get; set; }
        public bool Failed { get; set; }
    }

    /// <param name="isStrip">ページの一覧（番号付きの小さな絵。クリックで選ぶ）として使う。</param>
    public PageSurface(bool isStrip)
    {
        _isStrip = isStrip;
        Focusable = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = isStrip ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Content = _canvas;
        SetResourceReference(BackgroundProperty, "PdfBackgroundBrush");
        _renderTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        _renderTimer.Tick += (_, _) =>
        {
            _renderTimer.Stop();
            if (!InteractiveResize.IsActive) _ = RenderVisibleAsync();
        };
        // 大きさは ScrollViewer の外側（ActualWidth − スクロールバーの幅）から決める。ビューポートの幅に合わせると、
        // ページの高さが表示の高さに近いときに、スクロールバーの出し入れと幅の変更が止まらなくなる
        SizeChanged += (_, _) => OnViewportResized();
        ScrollChanged += OnScrollChanged;
        // この面はアプリが終わるまで使い回すので外さない
        InteractiveResize.Ended += (_, _) =>
        {
            if (_layoutPending) Relayout();
            if (_source is not null) _renderTimer.Start();
        };
    }

    public PageLayout PageLayout { get; private set; } = PageLayout.Empty;

    public PageZoomMode Mode => _mode;

    /// <summary>今のページ（0 から）。ページ送りで選んだページか、スクロール位置のページ。</summary>
    public int CurrentPage { get; private set; }

    /// <summary>今のページの倍率（1 = 実寸）。</summary>
    public double CurrentScale => _source is { } s && CurrentPage < PageLayout.Pages.Length
        ? PageLayout.Pages[CurrentPage].Width / Math.Max(1, s.PageSizes[CurrentPage].Width)
        : 1;

    /// <summary>描き終えたページの数（確認用）。</summary>
    public int RenderedPages => _slots.Values.Count(s => s.RenderedWidth > 0);

    /// <summary>見えているページを描き終えた（確認用）。</summary>
    public bool IsRenderIdle => _source is null || (!_rendering && !_renderTimer.IsEnabled && !NeedsRender());

    public event EventHandler? CurrentPageChanged;
    public event EventHandler? ScaleChanged;

    /// <summary>一覧でページを押した。</summary>
    public event EventHandler<int>? PageClicked;

    /// <summary>source は、この面では閉じない（呼び出し側が持つ）。</summary>
    public void SetSource(IPageSource? source, PageZoomMode mode = PageZoomMode.Auto)
    {
        _cts?.Cancel();
        _cts = source is null ? null : new CancellationTokenSource();
        _generation++;
        _renderTimer.Stop();
        _canvas.Children.Clear();
        _slots.Clear();
        _source = source;
        _mode = mode;
        _zoom = 1;
        _wheelAccumulator = 0;
        CurrentPage = 0;
        PageLayout = PageLayout.Empty;
        _canvas.Width = _canvas.Height = 0;
        if (source is null) return;
        ScrollToHome();
        Relayout();
        CurrentPageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 同じ文書の、別の描き方に差し替える。ページ・位置・倍率はそのままで、描き終えるまでは前の絵を出しておく（ちらつかない）。
    /// </summary>
    public void ReplaceSource(IPageSource source)
    {
        if (_source is null || PageLayout.Pages.Length == 0)
        {
            SetSource(source, _mode);
            return;
        }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _generation++;
        _renderTimer.Stop();
        _source = source;
        // 描き方が違うと、ページ数が変わることがある
        var count = source.PageSizes.Count;
        foreach (var (index, slot) in _slots.ToList())
        {
            slot.RenderedWidth = 0;
            slot.Failed = false;
            if (index < count) continue;
            _canvas.Children.Remove(slot.Frame);
            if (slot.Number is { } number) _canvas.Children.Remove(number);
            _slots.Remove(index);
        }
        if (CurrentPage >= count) CurrentPage = Math.Max(0, count - 1);
        Relayout();
        CurrentPageChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- ページ送り・拡大 ----

    public void GoToPage(int index)
    {
        if (PageLayout.Pages.Length == 0) return;
        index = Math.Clamp(index, 0, PageLayout.Pages.Length - 1);
        // 小さなページが並ぶとき・下端では、スクロール位置だけでは「今のページ」が決まらないので、選んだページを覚える
        _programmaticScroll = true;
        ScrollToVerticalOffset(PageLayout.Stops[index]);
        SetCurrentPage(index);
        // ScrollChanged は配置の後に来る。それまでの間だけ、位置からの計算をやめる
        Dispatcher.InvokeAsync(() => _programmaticScroll = false, DispatcherPriority.ContextIdle);
        Realize();
        _ = RenderVisibleAsync();
    }

    /// <summary>一覧で、選んだページを見える所へ（見えていれば動かさない）。</summary>
    public void Reveal(int index)
    {
        if (index < 0 || index >= PageLayout.Pages.Length) return;
        SetCurrentPage(index);
        var rect = PageLayout.Pages[index];
        if (rect.Top >= VerticalOffset && rect.Bottom + 20 <= VerticalOffset + ViewportHeight) return;
        ScrollToVerticalOffset(Math.Max(0, rect.Top - (ActualHeight - rect.Height) / 2));
    }

    public void SetMode(PageZoomMode mode)
    {
        if (_source is null) return;
        _mode = mode;
        var page = CurrentPage;
        Relayout(keepPosition: false);
        GoToPage(page);
        ScaleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>倍率を変える。anchor（この面の座標。無ければ表示の中央）にあるページの位置を動かさない。</summary>
    public void SetZoom(double scale, Point? anchor = null)
    {
        if (_source is null || PageLayout.Pages.Length == 0) return;
        scale = Math.Clamp(scale, 0.1, 5);
        var at = anchor ?? new Point(ViewportWidth / 2, ViewportHeight / 2);
        var content = ToCanvas(at);
        var (index, _) = PageLayout.Range(content.Y, content.Y);
        var before = PageLayout.Pages[index];
        var fx = (content.X - before.X) / before.Width;
        var fy = (content.Y - before.Y) / before.Height;
        _mode = PageZoomMode.Fixed;
        _zoom = scale;
        Relayout(keepPosition: false);
        UpdateLayout();
        var after = PageLayout.Pages[index];
        ScrollToHorizontalOffset(after.X + fx * after.Width - at.X);
        ScrollToVerticalOffset(after.Y + fy * after.Height - at.Y);
        _renderTimer.Start();
        ScaleChanged?.Invoke(this, EventArgs.Empty);
    }

    private Point ToCanvas(Point p)
    {
        // 中身が表示より狭いときは中央に置かれている
        var left = Math.Max(0, (ViewportWidth - _canvas.ActualWidth) / 2);
        return new Point(p.X + HorizontalOffset - left, p.Y + VerticalOffset);
    }

    private void SetCurrentPage(int index)
    {
        if (index == CurrentPage) return;
        var old = CurrentPage;
        CurrentPage = index;
        UpdateFrame(old);
        UpdateFrame(index);
        CurrentPageChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 配置 ----

    private void OnViewportResized()
    {
        if (_source is null) return;
        if (InteractiveResize.IsActive) _layoutPending = true;
        else Relayout();
    }

    private void Relayout(bool keepPosition = true)
    {
        _layoutPending = false;
        if (_source is not { } source) return;
        var width = Math.Floor(ActualWidth - SystemParameters.VerticalScrollBarWidth);
        var height = Math.Floor(ActualHeight);
        if (width <= 0 || height <= 0) return;

        // 大きさが変わっても、見ていたページ（の中の位置）を保つ
        var old = PageLayout;
        var page = CurrentPage;
        var within = keepPosition && page < old.Pages.Length && old.Pages[page].Height > 0
            ? (VerticalOffset - old.Stops[page]) / old.Pages[page].Height
            : 0;
        PageLayout = _isStrip
            ? PageLayout.Compute(source.PageSizes, PageZoomMode.FitWidth, 1, width, height, margin: 14, gap: 12, label: 18)
            : PageLayout.Compute(source.PageSizes, _mode, _zoom, width, height);
        _canvas.Width = PageLayout.Width;
        _canvas.Height = PageLayout.Height;
        foreach (var (index, slot) in _slots) Place(index, slot);
        if (keepPosition && old.Pages.Length > 0)
        {
            _programmaticScroll = true;
            ScrollToVerticalOffset(PageLayout.Stops[page] + within * PageLayout.Pages[page].Height);
            Dispatcher.InvokeAsync(() => _programmaticScroll = false, DispatcherPriority.ContextIdle);
        }
        Realize();
        _renderTimer.Start();
        ScaleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_source is null || !ReferenceEquals(e.OriginalSource, this)) return;
        if (!_isStrip && !_programmaticScroll && e.VerticalChange != 0)
            SetCurrentPage(PageLayout.CurrentPage(VerticalOffset, ViewportHeight));
        Realize();
        if (NeedsRender()) _renderTimer.Start();
    }

    private (int First, int Last) VisibleRange() =>
        PageLayout.Range(VerticalOffset, VerticalOffset + Math.Max(ActualHeight, 1));

    /// <summary>見えているページとその前後の部品を作り、離れたページの部品（と画像）を捨てる。</summary>
    private void Realize()
    {
        if (_source is null || PageLayout.Pages.Length == 0) return;
        var (first, last) = VisibleRange();
        var keep = PixelWidth(first) > LargePixelWidth ? 1 : KeepDistance;
        foreach (var index in _slots.Keys.Where(i => i < first - keep || i > last + keep).ToList())
        {
            _canvas.Children.Remove(_slots[index].Frame);
            if (_slots[index].Number is { } number) _canvas.Children.Remove(number);
            _slots.Remove(index);
        }
        for (var i = Math.Max(0, first - 1); i <= Math.Min(PageLayout.Pages.Length - 1, last + 1); i++)
        {
            if (_slots.ContainsKey(i)) continue;
            var slot = CreateSlot(i);
            _slots[i] = slot;
            Place(i, slot);
            UpdateFrame(i);
        }
    }

    private Slot CreateSlot(int index)
    {
        var image = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        // ページの地は紙の白のまま（テーマで変えない）。枠だけテーマの色
        var frame = new Border { Background = Brushes.White, Child = image, Tag = index };
        _canvas.Children.Add(frame);
        TextBlock? number = null;
        if (_isStrip)
        {
            frame.Cursor = Cursors.Hand;
            number = new TextBlock { Text = (index + 1).ToString("N0"), FontSize = 11, TextAlignment = TextAlignment.Center };
            _canvas.Children.Add(number);
        }
        return new Slot(frame, image, number);
    }

    private void Place(int index, Slot slot)
    {
        // 枠線はページの外側に付ける（ページの大きさを変えない）
        var rect = PageLayout.Pages[index];
        var t = slot.Frame.BorderThickness.Left;
        Canvas.SetLeft(slot.Frame, rect.X - t);
        Canvas.SetTop(slot.Frame, rect.Y - t);
        slot.Frame.Width = rect.Width + t * 2;
        slot.Frame.Height = rect.Height + t * 2;
        if (slot.Number is not { } number) return;
        Canvas.SetLeft(number, rect.X);
        Canvas.SetTop(number, rect.Bottom + 3);
        number.Width = rect.Width;
    }

    private void UpdateFrame(int index)
    {
        if (!_slots.TryGetValue(index, out var slot)) return;
        // 今のページの印: 一覧と、小さなページが並んでどれが今のページか分からないとき
        var marked = index == CurrentPage && PageLayout.Pages.Length > 1
                     && (_isStrip || (!PageLayout.SnapsToPage && index < PageLayout.Pages.Length && PageLayout.Pages[index].Height < ActualHeight * 0.6));
        slot.Frame.BorderThickness = new Thickness(marked ? 2 : 1);
        slot.Frame.SetResourceReference(Border.BorderBrushProperty, marked ? "AccentBrush" : "PdfPageBorderBrush");
        slot.Number?.SetResourceReference(TextBlock.ForegroundProperty, marked ? "TextBrush" : "SubtleTextBrush");
        if (slot.Number is { } number) number.FontWeight = marked ? FontWeights.SemiBold : FontWeights.Normal;
        Place(index, slot);
    }

    // ---- 描画 ----

    private int PixelWidth(int index)
    {
        if (index < 0 || index >= PageLayout.Pages.Length) return 0;
        return Math.Clamp((int)Math.Ceiling(PageLayout.Pages[index].Width * VisualTreeHelper.GetDpi(this).DpiScaleX), 16, MaxPixelWidth);
    }

    private bool NeedsRender(int index) =>
        _slots.TryGetValue(index, out var slot) && !slot.Failed
        && (slot.RenderedWidth <= 0 || Math.Abs(slot.RenderedWidth - PixelWidth(index)) >= PixelWidth(index) * 0.08);

    private bool NeedsRender()
    {
        if (_source is null || PageLayout.Pages.Length == 0 || !IsVisible) return false;
        return RenderOrder().Any(NeedsRender);
    }

    /// <summary>描く順: 見えているページ、次のページ、前のページ。</summary>
    private IEnumerable<int> RenderOrder()
    {
        var (first, last) = VisibleRange();
        for (var i = first; i <= last; i++) yield return i;
        if (last + 1 < PageLayout.Pages.Length) yield return last + 1;
        if (first > 0) yield return first - 1;
    }

    private async Task RenderVisibleAsync()
    {
        if (_rendering || _source is not { } source || _cts is not { } cts) return;
        var gen = _generation;
        _rendering = true;
        try
        {
            while (gen == _generation)
            {
                // 1 枚描くたびに、今の位置で次に要るページを選び直す（送っている途中のページに時間を使わない）
                var next = RenderOrder().Cast<int?>().FirstOrDefault(i => NeedsRender(i!.Value));
                if (next is not { } index) break;
                var slot = _slots[index];
                var width = PixelWidth(index);
                var bitmap = await source.RenderPageAsync(index, width < SupersampleBelow ? width * 2 : width, cts.Token);
                if (gen != _generation) return;
                if (bitmap is null)
                {
                    slot.Failed = true;
                    continue;
                }
                slot.Image.Source = bitmap;
                slot.RenderedWidth = width;
            }
        }
        finally
        {
            _rendering = false;
            if (_source is not null && NeedsRender()) _renderTimer.Start();
        }
    }

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        if (_source is not null) _renderTimer.Start();
    }

    // ---- マウス ----

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (e.Handled || _source is null) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && !_isStrip)
        {
            SetZoom(CurrentScale * Math.Pow(1.15, e.Delta / 120.0), e.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Shift && !_isStrip)
        {
            ScrollToHorizontalOffset(HorizontalOffset - e.Delta / 120.0 * WheelStep);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (PageLayout.SnapsToPage && !_isStrip)
        {
            _wheelAccumulator += e.Delta;
            var pages = _wheelAccumulator / 120;
            if (pages != 0)
            {
                _wheelAccumulator -= pages * 120;
                GoToPage(CurrentPage - pages);
            }
        }
        else
        {
            ScrollToVerticalOffset(VerticalOffset - e.Delta / 120.0 * WheelStep);
        }
        e.Handled = true;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (_source is null || e.OriginalSource is not DependencyObject hit || IsInScrollBar(hit)) return;
        if (_isStrip)
        {
            var at = ToCanvas(e.GetPosition(this));
            var (index, last) = PageLayout.Range(at.Y, at.Y);
            if (last >= index && index >= 0) PageClicked?.Invoke(this, index);
            return;
        }
        // 押したまま動かして移動
        _panStart = e.GetPosition(this);
        _panOffset = new Point(HorizontalOffset, VerticalOffset);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_panStart is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndPan();
            return;
        }
        var delta = e.GetPosition(this) - start;
        if (!_panning)
        {
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _panning = true;
            CaptureMouse();
            Cursor = Cursors.SizeAll;
        }
        ScrollToHorizontalOffset(_panOffset.X - delta.X);
        ScrollToVerticalOffset(_panOffset.Y - delta.Y);
        e.Handled = true;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        EndPan();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndPan();
    }

    private void EndPan()
    {
        _panStart = null;
        if (!_panning) return;
        _panning = false;
        ReleaseMouseCapture();
        ClearValue(CursorProperty);
        // 1 画面に 1 ページずつ置いているときは、途中で止めない
        if (PageLayout.SnapsToPage) GoToPage(CurrentPage);
    }

    private static bool IsInScrollBar(DependencyObject hit)
    {
        for (DependencyObject? d = hit; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.Primitives.ScrollBar) return true;
        }
        return false;
    }
}
