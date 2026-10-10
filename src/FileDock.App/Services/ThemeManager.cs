using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FileDock.Core.Settings;
using Microsoft.Win32;

namespace FileDock.App.Services;

/// <summary>
/// ライト / ダークのテーマ（DESIGN 4.12）。色のブラシは Themes/Light.xaml と Themes/Dark.xaml に同じキーで持ち、
/// Application.Resources のテーマの辞書を差し替えて、DynamicResource 経由ですべてのウィンドウへ即時に反映する。
/// 設定（AppSettings.Theme）の変更とシステムの切替（WM_SETTINGCHANGE の "ImmersiveColorSet"）を見て解き直す。
/// ウィンドウ枠（DWMWA_USE_IMMERSIVE_DARK_MODE）とシェルの右クリックメニュー（uxtheme の非公開 API）もそろえる。
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int WmSettingChange = 0x001A;
    private const int DwmUseImmersiveDarkMode = 20;
    private const string LightSource = "Themes/Light.xaml";
    private const string DarkSource = "Themes/Dark.xaml";

    /// <summary>SetPreferredAppMode の値（uxtheme の PreferredAppMode）。</summary>
    internal enum PreferredAppMode { Default = 0, AllowDark = 1, ForceDark = 2, ForceLight = 3 }

    private static bool _classHandlerRegistered;

    private readonly AppServices _services;
    private Application? _app;
    private AppTheme? _fixedTheme;
    private ResourceDictionary? _current;
    private PreferredAppMode? _appliedMenuMode;

    internal ThemeManager(AppServices services)
    {
        _services = services;
    }

    /// <summary>いまダークテーマか。</summary>
    public bool IsDark { get; private set; }

    /// <summary>テーマが切り替わった（UI スレッド。辞書の差し替え後）。コードで作る画像など、リソース参照で追従しないものを作り直す。</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// アプリのリソースへテーマを入れ、以降の切替を見始める。ウィンドウを作る前に 1 回呼ぶ。
    /// fixedTheme はキャプチャモードの --theme（設定・システムより優先し、保存しない）。
    /// </summary>
    public void Attach(Application app, AppTheme? fixedTheme)
    {
        _app = app;
        _fixedTheme = fixedTheme;
        if (!_classHandlerRegistered)
        {
            // 設定画面・ダイアログ・フローティングを含む全ウィンドウの枠と WM_SETTINGCHANGE を扱う
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
            _classHandlerRegistered = true;
        }
        _services.SettingsChanged += OnSettingsChanged;
        Refresh(force: true);
    }

    /// <summary>設定の値と AppsUseLightTheme（null = 値が無い）から、ダークにするかを決める。値が無ければライト。</summary>
    internal static bool ResolveIsDark(AppTheme theme, int? appsUseLightTheme) => theme switch
    {
        AppTheme.Light => false,
        AppTheme.Dark => true,
        _ => appsUseLightTheme == 0,
    };

    /// <summary>シェルのメニューに渡すモード。システムに合わせるときは AllowDark（システムのアプリのモードに従う）。</summary>
    internal static PreferredAppMode MenuModeFor(AppTheme theme) => theme switch
    {
        AppTheme.Light => PreferredAppMode.ForceLight,
        AppTheme.Dark => PreferredAppMode.ForceDark,
        _ => PreferredAppMode.AllowDark,
    };

    /// <summary>WM_SETTINGCHANGE の lParam がテーマ（アプリのモード）の変更か。</summary>
    internal static bool IsImmersiveColorSetChange(string? area) => string.Equals(area, "ImmersiveColorSet", StringComparison.Ordinal);

    /// <summary>HKCU の AppsUseLightTheme（0 = ダーク、1 = ライト）。読めなければ null。</summary>
    internal static int? ReadAppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value ? value : null;
        }
        catch (Exception ex)
        {
            AppLog.Error("AppsUseLightTheme を読めませんでした", ex);
            return null;
        }
    }

    /// <summary>テーマのブラシ（コードで描く・画像を作るとき用）。見つからなければ透明。</summary>
    public static Brush FindBrush(FrameworkElement? scope, string key) =>
        (scope?.TryFindResource(key) ?? Application.Current?.TryFindResource(key)) as Brush ?? Brushes.Transparent;

    private AppTheme EffectiveSetting => _fixedTheme ?? _services.Settings.Theme;

    private void OnSettingsChanged(object? sender, EventArgs e) => Refresh(force: false);

    private void Refresh(bool force)
    {
        if (_app is null) return;
        var setting = EffectiveSetting;
        var dark = ResolveIsDark(setting, setting == AppTheme.System ? ReadAppsUseLightTheme() : null);
        // シェルのメニューは、ダークの解き直しが同じでもモード（AllowDark ↔ Force*）の変更とシステムの切替で更新が要る
        ApplyMenuMode(_fixedTheme is { } f ? MenuModeFor(f) : MenuModeFor(setting), flush: force || dark != IsDark || setting == AppTheme.System);
        if (!force && dark == IsDark) return;
        IsDark = dark;
        SwapDictionary(dark);
        foreach (Window window in _app.Windows) ApplyWindowFrame(window, dark);
        AppLog.Info($"テーマ: {(dark ? "ダーク" : "ライト")}（設定 {setting}{(_fixedTheme is null ? string.Empty : "、--theme で固定")}）");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SwapDictionary(bool dark)
    {
        var merged = _app!.Resources.MergedDictionaries;
        var index = _current is null ? -1 : merged.IndexOf(_current);
        if (index < 0)
        {
            index = merged.ToList().FindIndex(d => d.Source is { } s
                && (s.OriginalString.EndsWith(LightSource, StringComparison.OrdinalIgnoreCase) || s.OriginalString.EndsWith(DarkSource, StringComparison.OrdinalIgnoreCase)));
        }
        var next = new ResourceDictionary { Source = new Uri($"pack://application:,,,/FileDock;component/{(dark ? DarkSource : LightSource)}", UriKind.Absolute) };
        if (index >= 0) merged[index] = next;
        else merged.Insert(0, next);
        _current = next;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !ReferenceEquals(window.Dispatcher, _app?.Dispatcher)) return;
        ApplyWindowFrame(window, IsDark);
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmSettingChange && lParam != IntPtr.Zero && IsImmersiveColorSetChange(Marshal.PtrToStringUni(lParam)))
        {
            // 全ウィンドウに届くが、解き直しが同じなら何もしない
            _app?.Dispatcher.InvokeAsync(() => Refresh(force: false));
        }
        return IntPtr.Zero;
    }

    private static void ApplyWindowFrame(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var value = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref value, sizeof(int));
        }
        catch (Exception ex)
        {
            AppLog.Error("ウィンドウ枠のテーマを設定できませんでした", ex);
        }
    }

    /// <summary>
    /// シェルの右クリックメニュー（Win32）の配色。uxtheme の非公開 API（序数 135 SetPreferredAppMode / 136 FlushMenuThemes。
    /// Windows 10 1903 以降）。失敗してもライトのままにするだけで例外は出さない。
    /// </summary>
    private void ApplyMenuMode(PreferredAppMode mode, bool flush)
    {
        if (Environment.OSVersion.Version < new Version(10, 0, 18362)) return;
        try
        {
            if (_appliedMenuMode != mode)
            {
                _ = SetPreferredAppMode((int)mode);
                _appliedMenuMode = mode;
                flush = true;
            }
            if (flush) FlushMenuThemes();
        }
        catch (Exception ex)
        {
            AppLog.Error("シェルのメニューのテーマを設定できませんでした", ex);
        }
    }

    public void Dispose()
    {
        _services.SettingsChanged -= OnSettingsChanged;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();
}
