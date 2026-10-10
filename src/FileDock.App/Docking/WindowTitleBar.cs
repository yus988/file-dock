using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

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

    private const int WmNcHitTest = 0x0084;
    private const int WmNcMouseMove = 0x00A0;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int WmNcLButtonDblClk = 0x00A3;
    private const int WmNcMouseLeave = 0x02A2;
    private const int HtMaxButton = 9;

    private readonly Image _icon;
    private readonly ContentControl _menuHost;
    private readonly TextBlock _title;
    private readonly CaptionButton _minimize;
    private readonly CaptionButton _maximize;
    private readonly CaptionButton _close;
    private Window? _window;
    private FrameworkElement? _root;
    private WindowChrome? _chrome;

    public WindowTitleBar()
    {
        Height = BarHeight;
        SetResourceReference(BackgroundProperty, "TitleBarBrush");
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _icon = new Image
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(10, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Source = LoadIcon(),
        };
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
            Foreground = new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x56)),
            FontSize = 12,
            IsHitTestVisible = false,
        };
        SetColumn(_title, 2);
        Children.Add(_title);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        _minimize = Caption("\uE921", "最小化", "CaptionButton");
        _maximize = Caption("\uE922", "最大化", "CaptionButton");
        _close = Caption("\uE8BB", "閉じる", "CaptionCloseButton");
        buttons.Children.Add(_minimize);
        buttons.Children.Add(_maximize);
        buttons.Children.Add(_close);
        SetColumn(buttons, 3);
        Children.Add(buttons);

        _minimize.Click += (_, _) => { if (_window is { } w) SystemCommands.MinimizeWindow(w); };
        _maximize.Click += (_, _) => ToggleMaximize();
        _close.Click += (_, _) => _window?.Close();
    }

    private static ImageSource? LoadIcon()
    {
        try
        {
            var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/FileDock.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            // 16px に近いフレームを使う（縮小でぼやけないように）
            return decoder.Frames.OrderBy(f => Math.Abs(f.PixelWidth - 32)).FirstOrDefault();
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

    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    internal CaptionButton MaximizeButton => _maximize;

    /// <summary>ウィンドウにタイトルバーを結びつける。root はウィンドウの中身の最上位（最大化時の余白を付ける）。</summary>
    public void Attach(Window window, FrameworkElement root)
    {
        _window = window;
        _root = root;
        _chrome = new WindowChrome
        {
            GlassFrameThickness = new Thickness(0, 0, 0, 1), // 影と角丸（DWM）を残す
            UseAeroCaptionButtons = false,
            CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = SystemParameters.WindowResizeBorderThickness,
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
        var frame = FrameThickness(w);
        if (_root is not null) _root.Margin = maximized ? frame : new Thickness(0);
        _chrome.ResizeBorderThickness = maximized ? new Thickness(0) : SystemParameters.WindowResizeBorderThickness;
        // キャプション（ドラッグできる帯）はリサイズ枠の下から数える。最大化時は枠が無く、中身が枠の分だけ下がる
        _chrome.CaptionHeight = maximized ? BarHeight + frame.Top : Math.Max(0, BarHeight - _chrome.ResizeBorderThickness.Top);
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

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmNcHitTest:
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

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
