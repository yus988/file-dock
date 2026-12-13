using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using FileDock.App.Services;

namespace FileDock.App.Docking;

/// <summary>タイトルバーの最小化・最大化・閉じるボタン。最大化ボタンは非クライアント領域として扱うので、ホバー・押下を自前で持つ。</summary>
public sealed class CaptionButton : Button
{
    public static readonly DependencyProperty IsNcHoverProperty =
        DependencyProperty.Register(nameof(IsNcHover), typeof(bool), typeof(CaptionButton), new PropertyMetadata(false));

    public static readonly DependencyProperty IsNcPressedProperty =
        DependencyProperty.Register(nameof(IsNcPressed), typeof(bool), typeof(CaptionButton), new PropertyMetadata(false));

    public static readonly DependencyProperty IsWindowActiveProperty =
        DependencyProperty.Register(nameof(IsWindowActive), typeof(bool), typeof(CaptionButton), new PropertyMetadata(true));

    public bool IsNcHover
    {
        get => (bool)GetValue(IsNcHoverProperty);
        set => SetValue(IsNcHoverProperty, value);
    }

    public bool IsNcPressed
    {
        get => (bool)GetValue(IsNcPressedProperty);
        set => SetValue(IsNcPressedProperty, value);
    }

    public bool IsWindowActive
    {
        get => (bool)GetValue(IsWindowActiveProperty);
        set => SetValue(IsWindowActiveProperty, value);
    }
}

/// <summary>
/// 自前のタイトルバー（DESIGN 4.1）: アプリアイコン / メニュー / タイトル（ドラッグ可能な空き領域）/ 最小化・最大化・閉じる。高さ 32px。
/// Attach でウィンドウに WindowChrome を付け、スナップレイアウト（最大化ボタン上の HTMAXBUTTON）と最大化時の余白を扱う。
/// </summary>
public sealed class WindowTitleBar : Grid
{
    public const double BarHeight = 32;

    private const int WmWindowPosChanging = 0x0046;
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcMouseMove = 0x00A0;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int WmNcLButtonDblClk = 0x00A3;
    private const int WmSizing = 0x0214;
    private const int WmNcMouseLeave = 0x02A2;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;
    private const int HtMaxButton = 9;

    private readonly Image _icon;
    private readonly ContentControl _menuHost;
    private readonly TextBlock _title;
    private readonly Button _copyPath;
    private readonly ContentControl _noticeHost;
    private readonly CaptionButton _minimize;
    private readonly CaptionButton _maximize;
    private readonly CaptionButton _close;
    private Window? _window;
    private FrameworkElement? _root;
    private WindowChrome? _chrome;
    private ResizeThrottle? _resizeThrottle;

    public WindowTitleBar()
    {
        Height = BarHeight;
        SetResourceReference(BackgroundProperty, "TitleBarBrush");
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _icon = new Image
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(10, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Source = LoadIcon(16),
        };
        // モニターの拡大率に合ったフレームを使う（100% なら 16px、125% なら 20px …）
        Loaded += (_, _) => UpdateIcon(VisualTreeHelper.GetDpi(this).DpiScaleX);
        RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
        Children.Add(_icon);

        _menuHost = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        WindowChrome.SetIsHitTestVisibleInChrome(_menuHost, true);
        SetColumn(_menuHost, 1);
        Children.Add(_menuHost);

        _title = new TextBlock
        {
            Margin = new Thickness(12, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            IsHitTestVisible = false,
        };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "DockGlyphBrush");
        // パスの左にコピーボタン（タブ内のアドレスバーが狭いときも、横に長いタイトルバーからフルパスをコピーできるように）
        _copyPath = new Button
        {
            Content = "",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Width = 26,
            Height = 24,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = "パスをコピー",
            Focusable = false,
            Cursor = System.Windows.Input.Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        _copyPath.SetResourceReference(Control.ForegroundProperty, "DockGlyphBrush");
        WindowChrome.SetIsHitTestVisibleInChrome(_copyPath, true);
        _copyPath.Click += (_, _) => CopyPathRequested?.Invoke(this, EventArgs.Empty);
        var titleArea = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_copyPath, Dock.Left);
        titleArea.Children.Add(_copyPath);
        titleArea.Children.Add(_title);
        SetColumn(titleArea, 2);
        Children.Add(titleArea);

        _noticeHost = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        WindowChrome.SetIsHitTestVisibleInChrome(_noticeHost, true);
        SetColumn(_noticeHost, 3);
        Children.Add(_noticeHost);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        _minimize = Caption("\uE921", "最小化", "CaptionButton");
        _maximize = Caption("\uE922", "最大化", "CaptionButton");
        _close = Caption("\uE8BB", "閉じる", "CaptionCloseButton");
        buttons.Children.Add(_minimize);
        buttons.Children.Add(_maximize);
        buttons.Children.Add(_close);
        SetColumn(buttons, 4);
        Children.Add(buttons);

        _minimize.Click += (_, _) => { if (_window is { } w) SystemCommands.MinimizeWindow(w); };
        _maximize.Click += (_, _) => ToggleMaximize();
        _close.Click += (_, _) => _window?.Close();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateIcon(newDpi.DpiScaleX);
    }

    private void UpdateIcon(double scale)
    {
        if (LoadIcon((int)Math.Ceiling(16 * scale)) is { } icon) _icon.Source = icon;
    }

    /// <summary>表示する大きさ（物理ピクセル）以上で最小のフレーム（縮小でぼやけないように）。無ければ最大のフレーム。</summary>
    private static ImageSource? LoadIcon(int pixels)
    {
        try
        {
            var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/FileDock.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.Where(f => f.PixelWidth >= pixels).OrderBy(f => f.PixelWidth).FirstOrDefault()
                   ?? decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static CaptionButton Caption(string glyph, string tip, string styleKey)
    {
        var b = new CaptionButton { Content = glyph, ToolTip = tip };
        b.SetResourceReference(StyleProperty, styleKey);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }

    /// <summary>メニュー（ファイル・表示）。フローティングウィンドウでは null。</summary>
    public UIElement? Menu
    {
        get => _menuHost.Content as UIElement;
        set => _menuHost.Content = value;
    }

    /// <summary>
    /// キャプションボタンの左に置く知らせ（メインウィンドウの「更新があります」。DESIGN 8.1）。知らせが無いときも場所を取ったまま
    /// （Visibility.Hidden）にして、出たときにタイトルを動かさないようにする。フローティングウィンドウでは null。
    /// </summary>
    public UIElement? Notice
    {
        get => _noticeHost.Content as UIElement;
        set => _noticeHost.Content = value;
    }

    public string Title
    {
        get => _title.Text;
        set
        {
            _title.Text = value;
            _copyPath.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>タイトル横のコピーボタンが押された。</summary>
    public event EventHandler? CopyPathRequested;

    internal CaptionButton MaximizeButton => _maximize;

    /// <summary>
    /// ウィンドウにタイトルバーを結びつける。root はウィンドウの中身の最上位（最大化時の余白を付ける）。
    /// allowMinimize=false は最小化ボタンを出さない（タスクバーに出ないフローティングウィンドウ。最小化すると戻しにくい）。
    /// </summary>
    public void Attach(Window window, FrameworkElement root, bool allowMinimize = true)
    {
        _window = window;
        _minimize.Visibility = allowMinimize ? Visibility.Visible : Visibility.Collapsed;
        _root = root;
        _chrome = new WindowChrome
        {
            GlassFrameThickness = new Thickness(0, 0, 0, 1), // 影と角丸（DWM）を残す
            UseAeroCaptionButtons = false,
            CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = ResizeBorder,
            NonClientFrameEdges = NonClientFrameEdges.None,
        };
        WindowChrome.SetWindowChrome(window, _chrome);
        window.StateChanged += (_, _) => UpdateState();
        window.Activated += (_, _) => SetActiveLook(true);
        window.Deactivated += (_, _) => SetActiveLook(false);
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            var preference = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
            _resizeThrottle = new ResizeThrottle(hwnd, Dispatcher);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            UpdateState();
        };
        UpdateState();
    }

    private void SetActiveLook(bool active)
    {
        _minimize.IsWindowActive = active;
        _maximize.IsWindowActive = active;
        _close.IsWindowActive = active;
        _title.Opacity = active ? 1 : 0.7;
        _copyPath.Opacity = active ? 1 : 0.7;
    }

    private void ToggleMaximize()
    {
        if (_window is not { } w) return;
        if (w.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(w);
        else SystemCommands.MaximizeWindow(w);
    }

    private void UpdateState()
    {
        if (_window is not { } w || _chrome is null) return;
        var maximized = w.WindowState == WindowState.Maximized;
        _maximize.Content = maximized ? "\uE923" : "\uE922";
        _maximize.ToolTip = maximized ? "元に戻す" : "最大化";
        // 最大化するとウィンドウの枠の分だけ画面外へはみ出すので、その分だけ中身を内側へ寄せる
        // 自動的に隠れるタスクバーがあるモニターでは、クライアント領域を作業領域に収める（WM_NCCALCSIZE）ので余白は要らない
        var frame = maximized && !HasAutoHideTaskbar(w) ? FrameThickness(w) : new Thickness(0);
        if (_root is not null) _root.Margin = frame;
        _chrome.ResizeBorderThickness = maximized ? new Thickness(0) : ResizeBorder;
        // キャプション（ドラッグできる帯）はリサイズ枠の下から数える。最大化時は枠が無く、中身が枠の分だけ下がる
        _chrome.CaptionHeight = maximized ? BarHeight + frame.Top : Math.Max(0, BarHeight - _chrome.ResizeBorderThickness.Top);
    }

    private static bool HasAutoHideTaskbar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        return hwnd != IntPtr.Zero && AutoHideEdges(hwnd, out _) != 0;
    }

    /// <summary>ウィンドウのあるモニターで、自動的に隠れるタスクバーがある辺（ビット: 1=左 2=上 4=右 8=下）。</summary>
    private static int AutoHideEdges(IntPtr hwnd, out RECT work)
    {
        work = default;
        var monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return 0;
        work = info.rcWork;
        var edges = 0;
        for (uint edge = 0; edge < 4; edge++) // ABE_LEFT, ABE_TOP, ABE_RIGHT, ABE_BOTTOM
        {
            var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), uEdge = edge, rc = info.rcMonitor };
            if (SHAppBarMessage(0x0000000B, ref data) != IntPtr.Zero) edges |= 1 << (int)edge; // ABM_GETAUTOHIDEBAREX
        }
        return edges;
    }

    /// <summary>
    /// 最大化時、自動的に隠れるタスクバーがあるモニターでは、クライアント領域を作業領域から隠れる辺を 1px 引いた大きさにする。
    /// クライアント領域がモニター全体を覆うと全画面とみなされ、タスクバーが出てこなくなるため。
    /// </summary>
    private static bool AdjustMaximizedClient(IntPtr hwnd, IntPtr lParam)
    {
        if (!IsZoomed(hwnd)) return false;
        var edges = AutoHideEdges(hwnd, out var work);
        if (edges == 0) return false;
        if ((edges & 1) != 0) work.Left += 1;
        if ((edges & 2) != 0) work.Top += 1;
        if ((edges & 4) != 0) work.Right -= 1;
        if ((edges & 8) != 0) work.Bottom -= 1;
        Marshal.StructureToPtr(work, lParam, false); // NCCALCSIZE_PARAMS.rgrc[0]
        return true;
    }

    /// <summary>最大化時にはみ出す枠の太さ（DIP）。</summary>
    private static Thickness FrameThickness(Window w)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var dpi = GetDpiForWindow(hwnd);
                if (dpi > 0)
                {
                    var x = GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi); // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
                    var y = GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi); // SM_CYSIZEFRAME + SM_CXPADDEDBORDER
                    var scale = dpi / 96.0;
                    return new Thickness(x / scale, y / scale, x / scale, y / scale);
                }
            }
        }
        catch (Exception)
        {
            // 取れなければ WPF の値で代用
        }
        return SystemParameters.WindowResizeBorderThickness;
    }

    // ---- スナップレイアウト: 最大化ボタンの上では HTMAXBUTTON を返す ----

    private bool IsOverMaximize(IntPtr lParam)
    {
        if (!_maximize.IsVisible) return false;
        var x = unchecked((short)(long)lParam);
        var y = unchecked((short)((long)lParam >> 16));
        try
        {
            var p = _maximize.PointFromScreen(new Point(x, y));
            return p.X >= 0 && p.Y >= 0 && p.X < _maximize.ActualWidth && p.Y < _maximize.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>リサイズ枠の太さ（辺）。システムの値が小さいとつかみにくいので、最低 WindowResizeZones.Edge にする。</summary>
    private static Thickness ResizeBorder
    {
        get
        {
            var system = SystemParameters.WindowResizeBorderThickness;
            var edge = WindowResizeZones.Edge;
            return new Thickness(Math.Max(system.Left, edge), Math.Max(system.Top, edge), Math.Max(system.Right, edge), Math.Max(system.Bottom, edge));
        }
    }

    /// <summary>
    /// リサイズ枠の当たり判定（最大化していないとき。WindowResizeZones）。四隅は大きめの正方形、上端・キャプションの右端は
    /// キャプションボタン（WindowChrome は IsHitTestVisibleInChrome の要素を枠より優先する）の上でも枠にする。
    /// 該当しなければ null（左・右・下の辺は WindowChrome に任せる）。
    /// </summary>
    private IntPtr? ResizeHitTest(IntPtr hwnd, IntPtr lParam)
    {
        if (_window is not { } w || w.WindowState != WindowState.Normal || _chrome is null || w.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize) return null;
        if (!GetWindowRect(hwnd, out var rc)) return null;
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var x = unchecked((short)(long)lParam);
        var y = unchecked((short)((long)lParam >> 16));
        var hit = WindowResizeZones.Hit(x - rc.Left, y - rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top, _chrome.ResizeBorderThickness, BarHeight, scale);
        return hit is { } h ? h : null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmNcCalcSize when wParam != IntPtr.Zero:
                if (AdjustMaximizedClient(hwnd, lParam))
                {
                    handled = true;
                    return IntPtr.Zero;
                }
                break;
            case WmEnterSizeMove:
                _resizeThrottle?.EnterSizeMove();
                InteractiveResize.Begin();
                break;
            case WmSizing:
                _resizeThrottle?.Sizing();
                break;
            case WmWindowPosChanging:
                _resizeThrottle?.WindowPosChanging(lParam);
                break;
            case WmExitSizeMove:
                // 止めていた最後の大きさを当ててから、控えていた処理を最後の大きさで行う
                _resizeThrottle?.ExitSizeMove();
                InteractiveResize.End();
                break;
            case WmNcHitTest:
                if (ResizeHitTest(hwnd, lParam) is { } edge)
                {
                    handled = true;
                    return edge;
                }
                if (IsOverMaximize(lParam))
                {
                    handled = true;
                    return HtMaxButton;
                }
                break;
            case WmNcMouseMove:
                _maximize.IsNcHover = wParam.ToInt64() == HtMaxButton;
                if (!_maximize.IsNcHover) _maximize.IsNcPressed = false;
                break;
            case WmNcMouseLeave:
                _maximize.IsNcHover = false;
                _maximize.IsNcPressed = false;
                break;
            case WmNcLButtonDown or WmNcLButtonDblClk when wParam.ToInt64() == HtMaxButton:
                _maximize.IsNcPressed = true;
                handled = true;
                return IntPtr.Zero;
            case WmNcLButtonUp when wParam.ToInt64() == HtMaxButton:
                if (_maximize.IsNcPressed) Dispatcher.InvokeAsync(ToggleMaximize);
                _maximize.IsNcPressed = false;
                handled = true;
                return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    /// <summary>キャプチャの自己確認用: スクリーン座標の点で WM_NCHITTEST を送った結果。</summary>
    internal static int HitTest(Window window, Point screenPoint)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var lParam = (IntPtr)(((int)screenPoint.Y << 16) | ((int)screenPoint.X & 0xFFFF));
        return (int)SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, lParam);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}

/// <summary>
/// ウィンドウのリサイズの当たり判定（WM_NCHITTEST の値）。座標はウィンドウの左上からの物理ピクセル、長さは DIP × scale。
/// 四隅は約 22 DIP の正方形（タイトルバーのアプリのアイコンくらい）で斜めのリサイズにする。
/// 右上だけはキャプションボタン（スナップ レイアウトの最大化・閉じる）を残すため、外側の帯（上端・右端から Edge + 12）だけを角にする。
/// 辺の帯（Edge）は細めにする（一覧の縦のスクロールバーが右端に来ても押せるように）。
/// </summary>
internal static class WindowResizeZones
{
    public const int HtLeft = 10;
    public const int HtRight = 11;
    public const int HtTop = 12;
    public const int HtTopLeft = 13;
    public const int HtTopRight = 14;
    public const int HtBottom = 15;
    public const int HtBottomLeft = 16;
    public const int HtBottomRight = 17;

    /// <summary>辺の帯の太さ（DIP）。</summary>
    public const double Edge = 7;

    /// <summary>四隅（右上以外）の正方形の一辺（DIP）。</summary>
    public const double Corner = 22;

    /// <summary>右上の角として扱う、帯の先の長さ（DIP）。</summary>
    public const double TopRightAllowance = 12;

    /// <summary>
    /// 枠の当たり。該当しなければ null。左・右・下の辺（四隅以外）は WindowChrome が同じ太さで返すので、ここでは返さない
    /// （キャプションの右端だけはキャプションボタンが WindowChrome の枠より優先されるので、ここで返す）。
    /// </summary>
    public static int? Hit(double x, double y, double width, double height, Thickness border, double captionHeight, double scale)
    {
        if (x < 0 || y < 0 || x >= width || y >= height) return null;
        var top = border.Top * scale;
        var right = border.Right * scale;
        var corner = Corner * scale;
        var nearTop = y < top;
        var nearRight = x >= width - right;

        // 右上: キャプションボタンの上なので外側の帯だけ
        var topRight = (border.Right + TopRightAllowance) * scale;
        if ((nearTop && x >= width - topRight) || (nearRight && y < topRight)) return HtTopRight;
        // ほかの三隅は正方形
        if (x < corner && y < corner) return HtTopLeft;
        if (x < corner && y >= height - corner) return HtBottomLeft;
        if (x >= width - corner && y >= height - corner) return HtBottomRight;
        if (nearTop) return HtTop;
        if (nearRight && y < captionHeight * scale) return HtRight;
        return null;
    }
}
