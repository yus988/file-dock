using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileDock.App.Services;

namespace FileDock.App.Views.Paged;

/// <summary>
/// ページのある文書の表示（DESIGN 4.14.3）: PDF・PDF に変換した文書（Word・PowerPoint など）・複数ページの TIFF。
/// ページ送り（ボタン・番号・PageUp / PageDown・ホイール）、拡大（ボタン・Ctrl+ホイール）、幅・ページ全体に合わせる、押したまま動かして移動、ページの一覧。
/// 矢印キーと Space は扱わない（プレビューの前後の項目・クイックルックの開閉に使う）。
/// </summary>
public partial class PagedView : UserControl
{
    private readonly PageSurface _pages = new(isStrip: false);
    private readonly PageSurface _strip = new(isStrip: true);
    private IPageSource? _source;
    private bool _settingList;

    public PagedView()
    {
        InitializeComponent();
        PagesHost.Children.Add(_pages);
        StripBorder.Child = _strip;
        _pages.CurrentPageChanged += (_, _) =>
        {
            UpdatePageText();
            if (StripBorder.Visibility == Visibility.Visible) _strip.Reveal(_pages.CurrentPage);
        };
        _pages.ScaleChanged += (_, _) => ZoomText.Text = _pages.CurrentScale.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", string.Empty);
        _strip.PageClicked += (_, index) => _pages.GoToPage(index);
        PreviousButton.Click += (_, _) => MovePage(-1);
        NextButton.Click += (_, _) => MovePage(1);
        ZoomOutButton.Click += (_, _) => ZoomBy(1 / 1.25);
        ZoomInButton.Click += (_, _) => ZoomBy(1.25);
        FitWidthButton.Click += (_, _) => _pages.SetMode(PageZoomMode.FitWidth);
        OriginalButton.Click += (_, _) =>
        {
            OriginalButton.IsEnabled = false;
            OriginalRequested?.Invoke(this, EventArgs.Empty);
        };
        FitPageButton.Click += (_, _) => _pages.SetMode(PageZoomMode.FitPage);
        ListButton.Checked += (_, _) => OnListToggled(true);
        ListButton.Unchecked += (_, _) => OnListToggled(false);
        PageBox.PreviewKeyDown += OnPageBoxKeyDown;
        PageBox.GotKeyboardFocus += (_, _) => PageBox.SelectAll();
        PageBox.LostKeyboardFocus += (_, _) => UpdatePageText();
        SizeChanged += (_, e) => FitToolbar(e.NewSize.Width);
    }

    /// <summary>「原本どおりに表示」を押した。</summary>
    public event EventHandler? OriginalRequested;

    /// <summary>「原本どおりに表示」のボタンの説明。null なら出さない。</summary>
    public string? OriginalHint
    {
        get => OriginalButton.ToolTip as string;
        set
        {
            OriginalButton.ToolTip = value;
            OriginalButton.IsEnabled = true;
            OriginalButton.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>ページの一覧を開いた・閉じた（使う側が覚える）。</summary>
    public event EventHandler<bool>? PageListToggled;

    /// <summary>ページの一覧を出すか（1 ページだけの文書では出さない）。</summary>
    public bool ShowPageList
    {
        get => ListButton.IsChecked == true;
        set
        {
            _settingList = true;
            ListButton.IsChecked = value;
            _settingList = false;
        }
    }

    /// <summary>今のページ（0 から）。</summary>
    public int CurrentPage => _pages.CurrentPage;

    /// <summary>描き終えたページの数（確認用）。</summary>
    internal int RenderedPages => _pages.RenderedPages;

    /// <summary>見えているページを描き終えた（確認用）。</summary>
    internal bool IsRenderIdle => _pages.IsRenderIdle && (StripBorder.Visibility != Visibility.Visible || _strip.IsRenderIdle);

    /// <summary>確認用: 「3/12 125% Auto」。</summary>
    internal string StateDescription => _source is null ? "-"
        : FormattableString.Invariant($"{_pages.CurrentPage + 1}/{_source.PageCount} {_pages.CurrentScale:P0} {_pages.Mode} list={StripBorder.Visibility == Visibility.Visible} rendered={_pages.RenderedPages}");

    /// <summary>文書を出す。source はこの表示が持ち、次の文書・Clear で閉じる。</summary>
    public void Show(IPageSource source)
    {
        Clear();
        _source = source;
        ShowPageCount(source);
        ApplyPageList();
        _pages.SetSource(source);
        UpdatePageText();
    }

    /// <summary>同じ文書の別の描き方に差し替える（ページ・位置・倍率を保つ）。前の source は閉じる。</summary>
    public void Replace(IPageSource source)
    {
        var old = _source;
        _source = source;
        ShowPageCount(source);
        _pages.ReplaceSource(source);
        ApplyPageList();
        UpdatePageText();
        old?.Dispose();
    }

    private void ShowPageCount(IPageSource source)
    {
        PageCountText.Text = $"/ {source.PageCount:N0}";
        var single = source.PageSizes.Count <= 1;
        ListButton.IsEnabled = PageBox.IsEnabled = !single;
        if (source.PageCount > source.PageSizes.Count)
        {
            NoteText.Text = $"先頭の {source.PageSizes.Count:N0} ページを表示（全 {source.PageCount:N0} ページ）";
            NoteBorder.Visibility = Visibility.Visible;
        }
        else
        {
            NoteBorder.Visibility = Visibility.Collapsed;
        }
    }

    public void Clear()
    {
        _pages.SetSource(null);
        _strip.SetSource(null);
        _source?.Dispose();
        _source = null;
        OriginalHint = null;
        PageBox.Text = string.Empty;
        PageCountText.Text = string.Empty;
        NoteBorder.Visibility = Visibility.Collapsed;
    }

    // ---- 操作 ----

    public void MovePage(int delta) => _pages.GoToPage(_pages.CurrentPage + delta);

    public void GoToPage(int index) => _pages.GoToPage(index);

    private void ZoomBy(double factor) => _pages.SetZoom(_pages.CurrentScale * factor);

    /// <summary>PageUp・PageDown・Home・End（ページ送り）と、Ctrl + 「+」「-」「0」（拡大・縮小・最初の大きさ）。扱ったら true。</summary>
    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (_source is null || PageBox.IsKeyboardFocusWithin) return false;
        switch (key, modifiers)
        {
            case (Key.PageUp, ModifierKeys.None): MovePage(-1); return true;
            case (Key.PageDown, ModifierKeys.None): MovePage(1); return true;
            case (Key.Home, ModifierKeys.None): GoToPage(0); return true;
            case (Key.End, ModifierKeys.None): GoToPage(int.MaxValue); return true;
            case (Key.OemPlus or Key.Add, ModifierKeys.Control): ZoomBy(1.25); return true;
            case (Key.OemMinus or Key.Subtract, ModifierKeys.Control): ZoomBy(1 / 1.25); return true;
            case (Key.D0 or Key.NumPad0, ModifierKeys.Control): _pages.SetMode(PageZoomMode.Auto); return true;
            default: return false;
        }
    }

    /// <summary>キャプチャ用: スクロール位置を全体の比（0〜1）で移す。</summary>
    internal double ScrollFractionForCapture => _pages.ScrollableHeight > 0 ? _pages.VerticalOffset / _pages.ScrollableHeight : 0;

    internal void ScrollToFraction(double fraction) => _pages.ScrollToVerticalOffset(_pages.ScrollableHeight * Math.Clamp(fraction, 0, 1));

    internal void SetModeForCapture(PageZoomMode mode) => _pages.SetMode(mode);

    internal void SetZoomForCapture(double scale) => _pages.SetZoom(scale);

    private void OnPageBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (int.TryParse(PageBox.Text.Trim(), NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var page) && page >= 1) _pages.GoToPage(page - 1);
        UpdatePageText();
        // PageUp / PageDown をすぐ使えるように、入力欄から外す（パネル・クイックルックへ）
        for (DependencyObject? d = this; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is UIElement { Focusable: true } parent && parent.Focus()) break;
        }
    }

    // ---- 表示 ----

    private void UpdatePageText()
    {
        if (_source is null) return;
        if (!PageBox.IsKeyboardFocusWithin) PageBox.Text = (_pages.CurrentPage + 1).ToString(CultureInfo.CurrentCulture);
        PreviousButton.IsEnabled = _pages.CurrentPage > 0;
        NextButton.IsEnabled = _pages.CurrentPage < _source.PageSizes.Count - 1;
    }

    private void OnListToggled(bool show)
    {
        ApplyPageList();
        if (!_settingList) PageListToggled?.Invoke(this, show);
    }

    private void ApplyPageList()
    {
        var show = ShowPageList && _source is { PageSizes.Count: > 1 };
        StripBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            _strip.SetSource(null);
            return;
        }
        _strip.SetSource(_source, PageZoomMode.FitWidth);
        // 配置が済んでから、今のページを見える所へ
        Dispatcher.InvokeAsync(() => _strip.Reveal(_pages.CurrentPage), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>狭いパネルでは、倍率の文字 → 拡大・縮小のボタンの順に省く（ページ送りは残す）。</summary>
    private void FitToolbar(double width)
    {
        ZoomText.Visibility = width >= 340 ? Visibility.Visible : Visibility.Collapsed;
        ZoomInButton.Visibility = ZoomOutButton.Visibility = width >= 296 ? Visibility.Visible : Visibility.Collapsed;
        FitWidthButton.Visibility = FitPageButton.Visibility = width >= 236 ? Visibility.Visible : Visibility.Collapsed;
    }
}
