using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FileDock.App.Docking;
using FileDock.App.ViewModels;
using FileDock.App.Views;
using FileDock.App.Workspace;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>シェル（他のアプリの「エクスプローラーで表示」など）から項目を選択させた。</summary>
public sealed class ShellRevealEventArgs(FolderView view, string path) : EventArgs
{
    public FolderView View { get; } = view;
    public string Path { get; } = path;
}

/// <summary>
/// フォルダのタブをシェルのウィンドウ一覧（ShellWindows）に載せ、他のアプリの「エクスプローラーで表示」
/// （SHOpenFolderAndSelectItems）がそのタブで項目を選択できるようにする（DESIGN 4.11）。
/// 「フォルダを開くときに FileDock を使う」がオンの間だけ有効（SetEnabled）。タブは開いた時点（一覧の読み込み前）で登録する。
/// UI スレッドから使う。
/// </summary>
public sealed class ShellWindowsBridge : IDisposable
{
    // 複数の項目の選択（SHOpenFolderAndSelectItems は 2 つ目以降を SVSI_SELECT だけで続けて送る）をまとめる間隔
    private static readonly TimeSpan AppendWindow = TimeSpan.FromSeconds(2);

    private readonly Window _window;
    private readonly TabManager _tabs;
    private readonly DockManager _dock;
    private readonly Dictionary<FolderView, PropertyChangedEventHandler> _hooks = new();
    private readonly Dictionary<FolderView, Entry> _entries = new();
    private ShellWindowsRegistrar? _registrar;
    private IntPtr _windowHwnd;
    private bool _enabled;
    private bool _disposed;

    internal ShellWindowsBridge(Window window, TabManager tabs, DockManager dock)
    {
        _window = window;
        _tabs = tabs;
        _dock = dock;
        tabs.TabOpened += (_, view) => Hook(view);
        tabs.TabClosed += (_, view) => Unhook(view);
        dock.LayoutChanged += (_, _) => UpdateAll();
        foreach (var view in tabs.AllFolderViews) Hook(view);
        window.SourceInitialized += (_, _) => OnSourceInitialized();
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) OnSourceInitialized();
    }

    /// <summary>シェルから項目を選択させた（検証用キャプチャが結果を出すため）。</summary>
    public event EventHandler<ShellRevealEventArgs>? Revealed;

    public bool IsEnabled => _enabled;

    /// <summary>「フォルダを開くときに FileDock を使う」の状態（レジストリが正）。読めなければオフ。</summary>
    public static bool ReadFolderOpenerSetting()
    {
        try
        {
            return FolderOpenerRegistration.CreateForCurrentUser().IsEnabled;
        }
        catch (Exception ex)
        {
            AppLog.Error("フォルダーを開くアプリの登録状態を読めませんでした", ex);
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed || _enabled == enabled) return;
        _enabled = enabled;
        if (enabled)
        {
            UpdateAll();
            return;
        }
        foreach (var entry in _entries.Values) entry.Registration.Dispose();
        _entries.Clear();
        _registrar?.Dispose();
        _registrar = null;
    }

    private void OnSourceInitialized()
    {
        if (_windowHwnd != IntPtr.Zero) return;
        _windowHwnd = new WindowInteropHelper(_window).Handle;
        HwndSource.FromHwnd(_windowHwnd)?.AddHook(WndProc);
        UpdateAll();
    }

    private static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // explorer.exe が再起動すると ShellWindows の登録は消える
        if (msg == TaskbarCreatedMessage && TaskbarCreatedMessage != 0) _registrar?.ReconnectAll();
        return IntPtr.Zero;
    }

    private void Hook(FolderView view)
    {
        if (_hooks.ContainsKey(view)) return;
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName is nameof(FolderViewModel.CurrentPath) or nameof(FolderViewModel.Title) or nameof(FolderViewModel.Mode)) Update(view);
        };
        _hooks[view] = handler;
        view.ViewModel.PropertyChanged += handler;
        Update(view);
    }

    private void Unhook(FolderView view)
    {
        if (_hooks.Remove(view, out var handler)) view.ViewModel.PropertyChanged -= handler;
        if (_entries.Remove(view, out var entry)) entry.Registration.Dispose();
    }

    private void UpdateAll()
    {
        foreach (var view in _hooks.Keys.ToList()) Update(view);
    }

    /// <summary>タブの今の状態を ShellWindows に反映する（フォルダでなくなったら外す）。</summary>
    private void Update(FolderView view)
    {
        if (!_enabled || _disposed || _windowHwnd == IntPtr.Zero) return;
        var vm = view.ViewModel;
        var path = vm.Mode == ItemSourceKind.Folder ? vm.CurrentPath : null;
        _entries.TryGetValue(view, out var entry);
        if (path is null)
        {
            if (entry is null) return;
            entry.Registration.Dispose();
            _entries.Remove(view);
            return;
        }
        var host = HostOf(view);
        if (entry is not null)
        {
            entry.Registration.Update(host, path, vm.Title);
            return;
        }
        try
        {
            _registrar ??= CreateRegistrar();
            _entries[view] = new Entry(_registrar.Register(new Target(this, view), _windowHwnd, host, path, vm.Title));
        }
        catch (Exception ex)
        {
            AppLog.Error("ShellWindows への登録に失敗", ex);
        }
    }

    private static ShellWindowsRegistrar CreateRegistrar()
    {
        var registrar = new ShellWindowsRegistrar((int)GetCurrentThreadId());
        registrar.Log += message => AppLog.Info(message);
        return registrar;
    }

    /// <summary>タブを表示しているウィンドウ（フローティングならそちら）。</summary>
    private IntPtr HostOf(FolderView view)
    {
        if (_tabs.GetItem(view) is { } item && _dock.WindowOf(item) is { } w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero) return hwnd;
        }
        return _windowHwnd;
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        _window.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                AppLog.Error("シェルからの要求の処理に失敗", ex);
            }
        });
    }

    /// <summary>シェルからの選択: タブを手前に出し、項目が一覧に現れたら選択する（読み込み中なら読み込み後）。</summary>
    private void Reveal(FolderView view, string path, bool deselectOthers, bool edit)
    {
        if (!_entries.TryGetValue(view, out var entry)) return;
        var now = DateTime.UtcNow;
        if (deselectOthers || now - entry.RevealAt > AppendWindow) entry.RevealPaths.Clear();
        entry.RevealPaths.Add(path);
        entry.RevealAt = now;
        var paths = entry.RevealPaths.ToList();

        _tabs.ActivateTab(view);
        if (_tabs.GetItem(view) is { } item && _dock.WindowOf(item) is { } w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }
        // 手前に出したタブの表示（IsVisible）が済んでから選ぶ（一覧にフォーカスを移せるように）
        view.Dispatcher.InvokeAsync(() =>
        {
            if (!_entries.ContainsKey(view)) return;
            view.ViewModel.SelectWhenAvailable(paths, beginRename: edit && paths.Count == 1);
            AppLog.Info($"シェルから選択: {path}");
            Revealed?.Invoke(this, new ShellRevealEventArgs(view, path));
        }, DispatcherPriority.Loaded);
    }

    public void Dispose()
    {
        if (_disposed) return;
        SetEnabled(false);
        _disposed = true;
        foreach (var (view, handler) in _hooks) view.ViewModel.PropertyChanged -= handler;
        _hooks.Clear();
    }

    private sealed class Entry(ShellWindowRegistration registration)
    {
        public ShellWindowRegistration Registration { get; } = registration;
        public List<string> RevealPaths { get; } = [];
        public DateTime RevealAt { get; set; }
    }

    /// <summary>COM のスレッドから呼ばれる。UI スレッドへ積んですぐ戻る。</summary>
    private sealed class Target(ShellWindowsBridge owner, FolderView view) : IShellWindowTarget
    {
        public void SelectItem(string path, bool deselectOthers, bool edit) => owner.Post(() => owner.Reveal(view, path, deselectOthers, edit));

        public void Navigate(string folderPath) => owner.Post(() =>
        {
            if (owner._entries.ContainsKey(view)) _ = view.NavigateTo(folderPath);
        });

        public void Close() => owner.Post(() =>
        {
            if (owner._entries.ContainsKey(view)) owner._tabs.RequestCloseTab(view);
        });
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string lpString);
}
