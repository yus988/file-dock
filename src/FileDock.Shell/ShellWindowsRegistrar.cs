using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FileDock.Shell.Interop;
using static FileDock.Shell.Interop.ShellWindowsNative;

namespace FileDock.Shell;

/// <summary>
/// ShellWindows に登録したタブへの外部からの要求（SHOpenFolderAndSelectItems・Shell.Application の列挙など）。
/// COM のスレッドから呼ばれるので、実装側で UI スレッドへ戻す。すぐ戻ること（呼び出し元のアプリが待っている）。
/// </summary>
public interface IShellWindowTarget
{
    /// <summary>path（このタブのフォルダの項目のフルパス）を選択する。deselectOthers=false なら今の選択に加える。edit=true なら名前変更を始める。</summary>
    void SelectItem(string path, bool deselectOthers, bool edit);

    /// <summary>このタブでフォルダへ移動する。</summary>
    void Navigate(string folderPath);

    /// <summary>このタブを閉じる（IWebBrowser2.Quit）。</summary>
    void Close();
}

/// <summary>
/// フォルダのタブをシェルのウィンドウ一覧（ShellWindows、CLSID_ShellWindows）に SWC_BROWSER で載せる（DESIGN 4.11）。
/// 「エクスプローラーで表示」（SHOpenFolderAndSelectItems）は ShellWindows.FindWindowSW でフォルダの PIDL が一致する
/// SWC_BROWSER のウィンドウを探し、無ければフォルダを既定の動詞で開いて WindowRegistered を 20 秒待つ（2026-10 の shell32 で確認）。
/// 登録は RegisterPending（フォルダの PIDL 付き）→ Register の順で行い、WindowRegistered の時点で PIDL が一致するようにする
/// （Register は hwnd の UI スレッドと同じスレッド ID の保留を引き継ぐ）。
/// ShellWindows（explorer.exe）への呼び出しは専用の MTA スレッドで順に行う（エクスプローラーが応答しなくても UI を止めない）。
/// 登録したオブジェクトへの呼び出しも MTA（RPC のスレッド）に来る。
/// </summary>
public sealed class ShellWindowsRegistrar : IDisposable
{
    private readonly int _uiThreadId;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly List<ShellWindowRegistration> _registrations = [];
    private IShellWindows? _shellWindows;
    private bool _disposed;

    /// <param name="uiThreadId">登録に使うウィンドウを持つ UI スレッドの ID（GetCurrentThreadId）。</param>
    public ShellWindowsRegistrar(int uiThreadId)
    {
        _uiThreadId = uiThreadId;
        _thread = new Thread(Run) { IsBackground = true, Name = "FileDock ShellWindows" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>ログ（失敗の記録）。ワーカースレッドから呼ばれる。</summary>
    public event Action<string>? Log;

    /// <summary>
    /// タブを登録する。windowHwnd は UI スレッドのウィンドウ（終了まで消えないもの。ShellWindows はこれが消えたら登録を捨てる）、
    /// hostHwnd はタブを表示しているウィンドウ（get_HWND で返し、呼び出し側が前面に出す）。呼び出しはすぐ戻り、登録は後で行われる。
    /// </summary>
    public ShellWindowRegistration Register(IShellWindowTarget target, IntPtr windowHwnd, IntPtr hostHwnd, string folderPath, string title)
    {
        var state = new ShellWindowState { Target = target, HostHwnd = hostHwnd, Title = title };
        var registration = new ShellWindowRegistration(this, state, windowHwnd, folderPath);
        Post(() =>
        {
            _registrations.Add(registration);
            registration.Navigate(folderPath);
        });
        return registration;
    }

    internal void Post(Action action)
    {
        try
        {
            if (!_disposed) _queue.Add(action);
        }
        catch (InvalidOperationException)
        {
            // 終了処理の後
        }
    }

    private void Run()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log?.Invoke($"ShellWindows の処理に失敗: {ex}");
            }
        }
        if (_shellWindows is not null) Marshal.ReleaseComObject(_shellWindows);
        _shellWindows = null;
    }

    // ---- ワーカースレッドで呼ぶもの ----

    internal IShellWindows? ShellWindows
    {
        get
        {
            if (_shellWindows is not null) return _shellWindows;
            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_ShellWindows);
                _shellWindows = type is null ? null : Activator.CreateInstance(type) as IShellWindows;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"ShellWindows を作れません: {ex.Message}");
            }
            return _shellWindows;
        }
    }

    /// <summary>explorer.exe が終了・再起動して ShellWindows との接続が切れたか。</summary>
    internal static bool IsDisconnected(int hr) => hr is RPC_E_DISCONNECTED or RPC_S_SERVER_UNAVAILABLE or RPC_S_CALL_FAILED or CO_E_OBJNOTCONNECTED;

    /// <summary>
    /// explorer.exe が再起動した（TaskbarCreated）: ShellWindows を作り直し、すべてのタブを登録し直す。UI スレッドから呼んでよい。
    /// </summary>
    public void ReconnectAll() => Post(Reconnect);

    /// <summary>ShellWindows を作り直し、すべての登録を新しい ShellWindows へ登録し直す。</summary>
    internal void Reconnect()
    {
        if (_shellWindows is not null)
        {
            try
            {
                Marshal.ReleaseComObject(_shellWindows);
            }
            catch (Exception)
            {
                // 切れている
            }
        }
        _shellWindows = null;
        foreach (var r in _registrations.ToList()) r.Reregister();
    }

    internal int UiThreadId => _uiThreadId;

    internal void Remove(ShellWindowRegistration registration) => _registrations.Remove(registration);

    internal void Report(string message) => Log?.Invoke(message);

    /// <summary>登録をすべて取り消し、ワーカーを止める（取り消しの完了を最大 1 秒待つ）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Post(() =>
        {
            foreach (var r in _registrations.ToList()) r.RevokeNow();
            _registrations.Clear();
        });
        _disposed = true;
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(1));
    }
}

/// <summary>ShellWindows に載せた 1 タブ。フォルダ・タイトル・表示中のウィンドウが変わったら Update、タブを閉じたら Dispose（UI スレッドから）。</summary>
public sealed class ShellWindowRegistration : IDisposable
{
    private readonly ShellWindowsRegistrar _owner;
    private readonly ShellWindowState _state;
    private readonly ShellBrowserEntry _entry;
    private readonly IntPtr _windowHwnd;
    private int _cookie;
    private bool _revoked;

    // UI スレッドが最後に頼んだフォルダ（同じフォルダの Update で ShellWindows を呼ばない）
    private string _requestedPath;

    internal ShellWindowRegistration(ShellWindowsRegistrar owner, ShellWindowState state, IntPtr windowHwnd, string folderPath)
    {
        _requestedPath = folderPath;
        _owner = owner;
        _state = state;
        _windowHwnd = windowHwnd;
        _entry = new ShellBrowserEntry(state);
    }

    /// <summary>フォルダ・タイトル・タブを表示しているウィンドウを更新する。フォルダが変わったら ShellWindows に知らせる。</summary>
    public void Update(IntPtr hostHwnd, string folderPath, string title)
    {
        _state.HostHwnd = hostHwnd;
        _state.Title = title;
        if (string.Equals(_requestedPath, folderPath, StringComparison.OrdinalIgnoreCase)) return;
        _requestedPath = folderPath;
        _owner.Post(() => Navigate(folderPath));
    }

    public void Dispose()
    {
        _state.Target = null;
        _owner.Post(() =>
        {
            RevokeNow();
            _owner.Remove(this);
        });
    }

    // ---- ワーカースレッドで呼ぶもの ----

    internal void Navigate(string folderPath)
    {
        if (_revoked) return;
        var pidl = NativeMethods.ParsePidl(folderPath);
        if (pidl == IntPtr.Zero)
        {
            _owner.Report($"ShellWindows: PIDL を作れません: {folderPath}");
            return;
        }
        byte[] bytes;
        try
        {
            bytes = new byte[ILGetSize(pidl)];
            Marshal.Copy(pidl, bytes, 0, bytes.Length);
        }
        finally
        {
            NativeMethods.ILFree(pidl);
        }
        _state.FolderPath = folderPath;
        _state.FolderPidl = bytes;

        if (_cookie != 0)
        {
            object loc = bytes;
            int hr = _owner.ShellWindows?.OnNavigate(_cookie, ref loc) ?? FolderViewStub.E_FAIL;
            if (hr >= 0) return;
            _owner.Report($"ShellWindows.OnNavigate に失敗 0x{hr:X8}（登録し直します）");
            // explorer.exe の再起動で接続が切れた: 作り直してすべて登録し直す（このタブも含む）
            if (ShellWindowsRegistrar.IsDisconnected(hr))
            {
                _owner.Reconnect();
                return;
            }
            // この登録だけ消えた（ShellWindows がウィンドウを見失った等）
            _cookie = 0;
        }
        RegisterNow(bytes, allowReconnect: true);
    }

    /// <summary>ShellWindows を作り直した後の登録し直し（前の cookie は捨てる）。</summary>
    internal void Reregister()
    {
        _cookie = 0;
        if (!_revoked && _state.FolderPidl is { } pidl) RegisterNow(pidl, allowReconnect: false);
    }

    private void RegisterNow(byte[] pidl, bool allowReconnect)
    {
        if (_owner.ShellWindows is not { } windows) return;
        object loc = pidl;
        object? root = null;
        int hr = windows.RegisterPending(_owner.UiThreadId, ref loc, ref root, SWC_BROWSER, out var pending);
        if (hr < 0)
        {
            if (allowReconnect && ShellWindowsRegistrar.IsDisconnected(hr))
            {
                _owner.Reconnect();
                return;
            }
            _owner.Report($"ShellWindows.RegisterPending に失敗 0x{hr:X8}");
            pending = 0;
        }
        var dispatch = ComOut.InterfaceOf<IWebBrowser2Vtbl>(_entry);
        try
        {
            hr = windows.Register(dispatch, unchecked((int)_windowHwnd.ToInt64()), SWC_BROWSER, out var cookie);
            if (hr < 0)
            {
                _owner.Report($"ShellWindows.Register に失敗 0x{hr:X8}");
                if (pending != 0) windows.Revoke(pending);
                return;
            }
            _cookie = cookie;
        }
        finally
        {
            Marshal.Release(dispatch);
        }
        if (_cookie == pending) return;
        // 保留が引き継がれなかった: 残った保留を消し、フォルダは OnNavigate で付ける
        _owner.Report($"ShellWindows: 保留 {pending} が登録 {_cookie} に引き継がれませんでした");
        if (pending != 0) windows.Revoke(pending);
        object nav = pidl;
        hr = windows.OnNavigate(_cookie, ref nav);
        if (hr < 0) _owner.Report($"ShellWindows.OnNavigate に失敗 0x{hr:X8}");
    }

    internal void RevokeNow()
    {
        _revoked = true;
        _state.Target = null;
        if (_cookie == 0) return;
        var cookie = _cookie;
        _cookie = 0;
        try
        {
            _owner.ShellWindows?.Revoke(cookie);
        }
        catch (Exception)
        {
            // explorer.exe が終了している: 登録はもう無い
        }
    }
}
