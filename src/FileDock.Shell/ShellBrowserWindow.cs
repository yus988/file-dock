using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using FileDock.Shell.Interop;
using static FileDock.Shell.Interop.ShellWindowsNative;

namespace FileDock.Shell;

/// <summary>
/// ShellWindows に登録した 1 タブの今の状態。UI スレッドが書き、COM のスレッド（MTA）が読む（参照の差し替えだけなので鍵なし）。
/// </summary>
internal sealed class ShellWindowState
{
    public volatile IShellWindowTarget? Target;
    public volatile string FolderPath = string.Empty;
    public volatile string Title = string.Empty;

    /// <summary>フォルダの絶対 PIDL のバイト列（SelectItem の子の PIDL と結合する）。</summary>
    public volatile byte[]? FolderPidl;

    private long _hostHwnd;

    /// <summary>タブを表示しているウィンドウ（フローティングならそちら）。</summary>
    public IntPtr HostHwnd
    {
        get => new(Interlocked.Read(ref _hostHwnd));
        set => Interlocked.Exchange(ref _hostHwnd, value.ToInt64());
    }

    /// <summary>フォルダの子の PIDL（1 階層）をフルパスに。ファイルシステム外・解釈できなければ null。</summary>
    public string? ResolveChild(IntPtr pidlChild)
    {
        if (pidlChild == IntPtr.Zero || FolderPidl is not { Length: > 0 } bytes) return null;
        var folder = Marshal.AllocCoTaskMem(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, folder, bytes.Length);
            var full = ILCombine(folder, pidlChild);
            if (full == IntPtr.Zero) return null;
            try
            {
                return NativeMethods.GetPathFromPidl(full);
            }
            finally
            {
                NativeMethods.ILFree(full);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(folder);
        }
    }

    /// <summary>SVSI_* の選択の要求を Target へ渡す（選択以外の要求は何もしない）。</summary>
    public int Select(string? path, uint flags)
    {
        if (path is null) return FolderViewStub.E_INVALIDARG;
        if ((flags & SVSI_SELECT) == 0) return FolderViewStub.S_OK;
        if (Target is not { } target) return FolderViewStub.E_FAIL;
        target.SelectItem(path, (flags & SVSI_DESELECTOTHERS) != 0, (flags & SVSI_EDIT) == SVSI_EDIT);
        return FolderViewStub.S_OK;
    }
}

/// <summary>出力の引数への書き込みと IDispatch の共通処理。</summary>
internal static class ComOut
{
    public static int Ptr(IntPtr pp, IntPtr value)
    {
        if (pp == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(pp, value);
        return FolderViewStub.S_OK;
    }

    public static int Int(IntPtr p, int value)
    {
        if (p == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteInt32(p, value);
        return FolderViewStub.S_OK;
    }

    public static int Bool(IntPtr p, bool value)
    {
        if (p == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteInt16(p, value ? VARIANT_TRUE : VARIANT_FALSE);
        return FolderViewStub.S_OK;
    }

    public static int Bstr(IntPtr p, string? value)
    {
        if (p == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(p, value is null ? IntPtr.Zero : Marshal.StringToBSTR(value));
        return FolderViewStub.S_OK;
    }

    /// <summary>実装しない出力のメンバー: 出力を NULL にして E_NOTIMPL。</summary>
    public static int NotImpl(IntPtr pp)
    {
        if (pp != IntPtr.Zero) Marshal.WriteIntPtr(pp, IntPtr.Zero);
        return FolderViewStub.E_NOTIMPL;
    }

    /// <summary>o の interfaceType の vtable のポインター（AddRef 済み）。</summary>
    public static IntPtr InterfaceOf<T>(object o) => Marshal.GetComInterfaceForObject(o, typeof(T), CustomQueryInterfaceMode.Ignore);

    public static int Dispatch<T>(object o, IntPtr pp)
    {
        if (pp == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(pp, InterfaceOf<T>(o));
        return FolderViewStub.S_OK;
    }

    // ---- IDispatch（型情報はシステムの型ライブラリ。読めなければ IDispatch は使えないと答える） ----

    public static int GetTypeInfoCount(IntPtr typeInfo, IntPtr pctinfo) => Int(pctinfo, typeInfo != IntPtr.Zero ? 1 : 0);

    public static int GetTypeInfo(IntPtr typeInfo, uint index, IntPtr ppTInfo)
    {
        if (ppTInfo == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(ppTInfo, IntPtr.Zero);
        if (typeInfo == IntPtr.Zero) return FolderViewStub.E_NOTIMPL;
        if (index != 0) return DISP_E_BADINDEX;
        Marshal.AddRef(typeInfo);
        Marshal.WriteIntPtr(ppTInfo, typeInfo);
        return FolderViewStub.S_OK;
    }

    public static int GetIDsOfNames(IntPtr typeInfo, IntPtr rgszNames, uint cNames, IntPtr rgDispId)
        => typeInfo == IntPtr.Zero ? FolderViewStub.E_NOTIMPL : DispGetIDsOfNames(typeInfo, rgszNames, cNames, rgDispId);

    public static int Invoke<T>(object o, IntPtr typeInfo, int dispId, ushort flags, IntPtr dispParams, IntPtr result, IntPtr excepInfo, IntPtr argErr)
    {
        if (typeInfo == IntPtr.Zero) return FolderViewStub.E_NOTIMPL;
        var self = InterfaceOf<T>(o);
        try
        {
            return DispInvoke(self, typeInfo, dispId, flags, dispParams, result, excepInfo, argErr);
        }
        finally
        {
            Marshal.Release(self);
        }
    }

    private const int DISP_E_BADINDEX = unchecked((int)0x8002000B);

    /// <summary>VARIANT* を .NET の値に（読めなければ null）。</summary>
    public static object? ReadVariant(IntPtr pvar)
    {
        if (pvar == IntPtr.Zero) return null;
        try
        {
            return Marshal.GetObjectForNativeVariant(pvar);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>システムの型ライブラリから取った型情報（プロセスの間保持する）。</summary>
internal static class ShellTypeInfo
{
    private static readonly Lazy<IntPtr> WebBrowser2Lazy = new(() => Load(LIBID_SHDocVw, 1, 1, IID_IWebBrowser2));
    private static readonly Lazy<IntPtr> FolderViewDualLazy = new(() => Load(LIBID_Shell32, 1, 0, IID_IShellFolderViewDual));

    public static IntPtr WebBrowser2 => WebBrowser2Lazy.Value;
    public static IntPtr ShellFolderViewDual => FolderViewDualLazy.Value;

    private static IntPtr Load(Guid libId, ushort major, ushort minor, Guid iid)
    {
        try
        {
            if (LoadRegTypeLib(ref libId, major, minor, 0, out var lib) < 0 || lib is null) return IntPtr.Zero;
            try
            {
                lib.GetTypeInfoOfGuid(ref iid, out var info);
                var unk = Marshal.GetIUnknownForObject(info);
                try
                {
                    var itf = IID_ITypeInfo;
                    return Marshal.QueryInterface(unk, in itf, out var p) >= 0 ? p : IntPtr.Zero;
                }
                finally
                {
                    Marshal.Release(unk);
                    Marshal.ReleaseComObject(info);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(lib);
            }
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }
}

/// <summary>
/// ShellWindows に登録するタブのオブジェクト（エクスプローラーのウィンドウと同じ IWebBrowser2 の顔）。
/// SHOpenFolderAndSelectItems が使うのは get_HWND・get_Document（→ QueryService(SID_SFolderView, IShellView) → SelectItem）
/// （2026-10 の shell32 / windows.storage で確認）。ほかは Shell.Application().Windows() を列挙する側のために、
/// 筋の通る値を返すか E_NOTIMPL。呼ばれるのは COM のスレッド（MTA）なので、UI には Target を通して頼む。
/// </summary>
[ComVisible(true)]
internal sealed class ShellBrowserEntry : IWebBrowser2Vtbl, ICustomQueryInterface
{
    private readonly ShellWindowState _state;
    private readonly ShellBrowserDocument _document;

    public ShellBrowserEntry(ShellWindowState state)
    {
        _state = state;
        _document = new ShellBrowserDocument(state, this);
    }

    public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv)
    {
        // IDispatch・IWebBrowser・IWebBrowserApp は IWebBrowser2 の vtable の先頭と同じ
        if (iid == IID_IDispatch || iid == IID_IWebBrowser || iid == IID_IWebBrowserApp)
        {
            ppv = ComOut.InterfaceOf<IWebBrowser2Vtbl>(this);
            return CustomQueryInterfaceResult.Handled;
        }
        ppv = IntPtr.Zero;
        return CustomQueryInterfaceResult.NotHandled;
    }

    private static IntPtr TypeInfo => ShellTypeInfo.WebBrowser2;

    // ---- IDispatch ----

    public int GetTypeInfoCount(IntPtr pctinfo) => ComOut.GetTypeInfoCount(TypeInfo, pctinfo);
    public int GetTypeInfo(uint iTInfo, uint lcid, IntPtr ppTInfo) => ComOut.GetTypeInfo(TypeInfo, iTInfo, ppTInfo);
    public int GetIDsOfNames(IntPtr riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId) => ComOut.GetIDsOfNames(TypeInfo, rgszNames, cNames, rgDispId);

    public int Invoke(int dispIdMember, IntPtr riid, uint lcid, ushort wFlags, IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr)
        => ComOut.Invoke<IWebBrowser2Vtbl>(this, TypeInfo, dispIdMember, wFlags, pDispParams, pVarResult, pExcepInfo, puArgErr);

    // ---- IWebBrowser ----

    public int GoBack() => FolderViewStub.E_NOTIMPL;
    public int GoForward() => FolderViewStub.E_NOTIMPL;
    public int GoHome() => FolderViewStub.E_NOTIMPL;
    public int GoSearch() => FolderViewStub.E_NOTIMPL;
    public int Navigate(IntPtr url, IntPtr flags, IntPtr targetFrameName, IntPtr postData, IntPtr headers) => NavigateTo(url == IntPtr.Zero ? null : Marshal.PtrToStringBSTR(url));
    public int Refresh() => FolderViewStub.E_NOTIMPL;
    public int Refresh2(IntPtr level) => FolderViewStub.E_NOTIMPL;
    public int Stop() => FolderViewStub.E_NOTIMPL;
    public int get_Application(IntPtr ppDisp) => ComOut.Dispatch<IWebBrowser2Vtbl>(this, ppDisp);
    public int get_Parent(IntPtr ppDisp) => ComOut.Dispatch<IWebBrowser2Vtbl>(this, ppDisp);
    public int get_Container(IntPtr ppDisp) => ComOut.NotImpl(ppDisp);
    public int get_Document(IntPtr ppDisp) => ComOut.Dispatch<IShellFolderViewDualVtbl>(_document, ppDisp);
    public int get_TopLevelContainer(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int get_Type(IntPtr pbstr) => ComOut.NotImpl(pbstr);
    public int get_Left(IntPtr pl) => WindowRect(pl, r => r.Left);
    public int put_Left(int left) => FolderViewStub.E_NOTIMPL;
    public int get_Top(IntPtr pl) => WindowRect(pl, r => r.Top);
    public int put_Top(int top) => FolderViewStub.E_NOTIMPL;
    public int get_Width(IntPtr pl) => WindowRect(pl, r => r.Right - r.Left);
    public int put_Width(int width) => FolderViewStub.E_NOTIMPL;
    public int get_Height(IntPtr pl) => WindowRect(pl, r => r.Bottom - r.Top);
    public int put_Height(int height) => FolderViewStub.E_NOTIMPL;
    public int get_LocationName(IntPtr pbstr) => ComOut.Bstr(pbstr, _state.Title);
    public int get_LocationURL(IntPtr pbstr) => ComOut.Bstr(pbstr, ToFileUrl(_state.FolderPath));
    public int get_Busy(IntPtr pBool) => ComOut.Bool(pBool, false);

    // ---- IWebBrowserApp ----

    public int Quit()
    {
        if (_state.Target is not { } target) return FolderViewStub.E_FAIL;
        target.Close();
        return FolderViewStub.S_OK;
    }

    public int ClientToWindow(IntPtr pcx, IntPtr pcy) => FolderViewStub.E_NOTIMPL;
    public int PutProperty(IntPtr property, IntPtr vtValue) => FolderViewStub.E_NOTIMPL;
    public int GetProperty(IntPtr property, IntPtr pvtValue) => FolderViewStub.E_NOTIMPL;
    public int get_Name(IntPtr pbstr) => ComOut.Bstr(pbstr, "FileDock");
    public int get_HWND(IntPtr pHWND) => ComOut.Ptr(pHWND, _state.HostHwnd);
    public int get_FullName(IntPtr pbstr) => ComOut.Bstr(pbstr, Environment.ProcessPath);
    public int get_Path(IntPtr pbstr) => ComOut.Bstr(pbstr, Path.GetDirectoryName(Environment.ProcessPath) is { } dir ? dir.TrimEnd('\\') + "\\" : null);
    public int get_Visible(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_Visible(short value) => FolderViewStub.S_OK;
    public int get_StatusBar(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_StatusBar(short value) => FolderViewStub.E_NOTIMPL;
    public int get_StatusText(IntPtr pbstr) => ComOut.Bstr(pbstr, string.Empty);
    public int put_StatusText(IntPtr bstr) => FolderViewStub.E_NOTIMPL;
    public int get_ToolBar(IntPtr pValue) => ComOut.Int(pValue, 1);
    public int put_ToolBar(int value) => FolderViewStub.E_NOTIMPL;
    public int get_MenuBar(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_MenuBar(short value) => FolderViewStub.E_NOTIMPL;
    public int get_FullScreen(IntPtr pBool) => ComOut.Bool(pBool, false);
    public int put_FullScreen(short value) => FolderViewStub.E_NOTIMPL;

    // ---- IWebBrowser2 ----

    public int Navigate2(IntPtr url, IntPtr flags, IntPtr targetFrameName, IntPtr postData, IntPtr headers) => NavigateTo(ComOut.ReadVariant(url) as string);
    public int QueryStatusWB(int cmdID, IntPtr pcmdf) => FolderViewStub.E_NOTIMPL;
    public int ExecWB(int cmdID, int cmdexecopt, IntPtr pvaIn, IntPtr pvaOut) => FolderViewStub.E_NOTIMPL;
    public int ShowBrowserBar(IntPtr pvaClsid, IntPtr pvarShow, IntPtr pvarSize) => FolderViewStub.E_NOTIMPL;
    public int get_ReadyState(IntPtr plReadyState) => ComOut.Int(plReadyState, READYSTATE_COMPLETE);
    public int get_Offline(IntPtr pBool) => ComOut.Bool(pBool, false);
    public int put_Offline(short value) => FolderViewStub.E_NOTIMPL;
    public int get_Silent(IntPtr pBool) => ComOut.Bool(pBool, false);
    public int put_Silent(short value) => FolderViewStub.E_NOTIMPL;
    public int get_RegisterAsBrowser(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_RegisterAsBrowser(short value) => FolderViewStub.E_NOTIMPL;
    public int get_RegisterAsDropTarget(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_RegisterAsDropTarget(short value) => FolderViewStub.E_NOTIMPL;
    public int get_TheaterMode(IntPtr pBool) => ComOut.Bool(pBool, false);
    public int put_TheaterMode(short value) => FolderViewStub.E_NOTIMPL;
    public int get_AddressBar(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_AddressBar(short value) => FolderViewStub.E_NOTIMPL;
    public int get_Resizable(IntPtr pBool) => ComOut.Bool(pBool, true);
    public int put_Resizable(short value) => FolderViewStub.E_NOTIMPL;

    // ---- 補助 ----

    private int WindowRect(IntPtr p, Func<RECT, int> pick)
    {
        if (p == IntPtr.Zero) return FolderViewStub.E_POINTER;
        if (!GetWindowRect(_state.HostHwnd, out var r)) return FolderViewStub.E_FAIL;
        Marshal.WriteInt32(p, pick(r));
        return FolderViewStub.S_OK;
    }

    /// <summary>Navigate: フォルダのパスか file: の URL ならそのタブで開く。</summary>
    private int NavigateTo(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return FolderViewStub.E_INVALIDARG;
        string path;
        try
        {
            path = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : url;
        }
        catch (Exception)
        {
            return FolderViewStub.E_INVALIDARG;
        }
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return FolderViewStub.E_INVALIDARG;
        if (_state.Target is not { } target) return FolderViewStub.E_FAIL;
        target.Navigate(path);
        return FolderViewStub.S_OK;
    }

    /// <summary>エクスプローラーの LocationURL と同じ file: の URL。</summary>
    internal static string ToFileUrl(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        try
        {
            return new Uri(path).AbsoluteUri;
        }
        catch (UriFormatException)
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// エントリーの Document（エクスプローラーのビューの IShellFolderViewDual と IServiceProvider）。
/// QueryService(SID_SFolderView, IID_IShellView) で SHOpenFolderAndSelectItems に選択の窓口（ShellBrowserView）を渡す。
/// スクリプト向けには Folder（Shell.Application の NameSpace）と SelectItem だけ実装する。
/// </summary>
[ComVisible(true)]
internal sealed class ShellBrowserDocument : IShellFolderViewDualVtbl, IOleServiceProvider, ICustomQueryInterface
{
    private readonly ShellWindowState _state;
    private readonly ShellBrowserEntry _entry;
    private readonly ShellBrowserView _view;

    public ShellBrowserDocument(ShellWindowState state, ShellBrowserEntry entry)
    {
        _state = state;
        _entry = entry;
        _view = new ShellBrowserView(state);
    }

    public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv)
    {
        if (iid == IID_IDispatch)
        {
            ppv = ComOut.InterfaceOf<IShellFolderViewDualVtbl>(this);
            return CustomQueryInterfaceResult.Handled;
        }
        ppv = IntPtr.Zero;
        return CustomQueryInterfaceResult.NotHandled;
    }

    public int QueryService(ref Guid guidService, ref Guid riid, IntPtr ppvObject)
    {
        if (ppvObject == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(ppvObject, IntPtr.Zero);
        if (guidService != SID_SFolderView) return FolderViewStub.E_NOINTERFACE;
        var unk = Marshal.GetIUnknownForObject(_view);
        try
        {
            int hr = Marshal.QueryInterface(unk, in riid, out var p);
            if (hr >= 0) Marshal.WriteIntPtr(ppvObject, p);
            return hr;
        }
        finally
        {
            Marshal.Release(unk);
        }
    }

    private static IntPtr TypeInfo => ShellTypeInfo.ShellFolderViewDual;

    // ---- IDispatch ----

    public int GetTypeInfoCount(IntPtr pctinfo) => ComOut.GetTypeInfoCount(TypeInfo, pctinfo);
    public int GetTypeInfo(uint iTInfo, uint lcid, IntPtr ppTInfo) => ComOut.GetTypeInfo(TypeInfo, iTInfo, ppTInfo);
    public int GetIDsOfNames(IntPtr riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId) => ComOut.GetIDsOfNames(TypeInfo, rgszNames, cNames, rgDispId);

    public int Invoke(int dispIdMember, IntPtr riid, uint lcid, ushort wFlags, IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr)
        => ComOut.Invoke<IShellFolderViewDualVtbl>(this, TypeInfo, dispIdMember, wFlags, pDispParams, pVarResult, pExcepInfo, puArgErr);

    // ---- IShellFolderViewDual ----

    public int get_Application(IntPtr ppid) => ComOut.NotImpl(ppid);
    public int get_Parent(IntPtr ppid) => ComOut.Dispatch<IWebBrowser2Vtbl>(_entry, ppid);

    public int get_Folder(IntPtr ppid)
    {
        if (ppid == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(ppid, IntPtr.Zero);
        var path = _state.FolderPath;
        if (string.IsNullOrEmpty(path) || Type.GetTypeFromCLSID(CLSID_Shell) is not { } shellType) return FolderViewStub.E_FAIL;
        object? shell = null;
        object? folder = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return FolderViewStub.E_FAIL;
            folder = shellType.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell, [path]);
            if (folder is null) return FolderViewStub.E_FAIL;
            Marshal.WriteIntPtr(ppid, Marshal.GetIDispatchForObject(folder));
            return FolderViewStub.S_OK;
        }
        catch (Exception ex)
        {
            return ex.HResult < 0 ? ex.HResult : FolderViewStub.E_FAIL;
        }
        finally
        {
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.ReleaseComObject(folder);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    public int SelectedItems(IntPtr ppid) => ComOut.NotImpl(ppid);
    public int get_FocusedItem(IntPtr ppid) => ComOut.NotImpl(ppid);

    /// <summary>pvfi は項目の名前・フルパス（文字列）か FolderItem（Path を読む）。</summary>
    public int SelectItem(IntPtr pvfi, int dwFlags)
    {
        string? path = null;
        try
        {
            switch (ComOut.ReadVariant(pvfi))
            {
                case string s when s.Length > 0:
                    path = Path.IsPathFullyQualified(s) ? s : Path.Combine(_state.FolderPath, s);
                    break;
                case { } item when Marshal.IsComObject(item):
                    try
                    {
                        path = item.GetType().InvokeMember("Path", BindingFlags.GetProperty, null, item, null) as string;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                    break;
            }
        }
        catch (Exception)
        {
            return FolderViewStub.E_INVALIDARG;
        }
        return _state.Select(path, (uint)dwFlags);
    }

    public int PopupItemMenu(IntPtr pfi, IntPtr vx, IntPtr vy, IntPtr pbs) => ComOut.NotImpl(pbs);
    public int get_Script(IntPtr ppDisp) => ComOut.NotImpl(ppDisp);
    public int get_ViewOptions(IntPtr plViewOptions) => ComOut.Int(plViewOptions, 0);
}

/// <summary>SHOpenFolderAndSelectItems が SelectItem（子の PIDL）を呼ぶビュー。ウィンドウはタブを表示しているウィンドウ。</summary>
[ComVisible(true)]
internal sealed class ShellBrowserView(ShellWindowState state) : IShellViewVtbl, ICustomQueryInterface
{
    public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv)
    {
        if (iid == IID_IOleWindow)
        {
            ppv = ComOut.InterfaceOf<IShellViewVtbl>(this);
            return CustomQueryInterfaceResult.Handled;
        }
        ppv = IntPtr.Zero;
        return CustomQueryInterfaceResult.NotHandled;
    }

    public int GetWindow(IntPtr phwnd) => ComOut.Ptr(phwnd, state.HostHwnd);
    public int ContextSensitiveHelp(int fEnterMode) => FolderViewStub.E_NOTIMPL;
    public int TranslateAccelerator(IntPtr pmsg) => FolderViewStub.S_FALSE;
    public int EnableModeless(int fEnable) => FolderViewStub.E_NOTIMPL;
    public int UIActivate(uint uState) => FolderViewStub.E_NOTIMPL;
    public int Refresh() => FolderViewStub.E_NOTIMPL;
    public int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, IntPtr phWnd) => ComOut.NotImpl(phWnd);
    public int DestroyViewWindow() => FolderViewStub.E_NOTIMPL;
    public int GetCurrentInfo(IntPtr pfs) => FolderViewStub.E_NOTIMPL;
    public int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam) => FolderViewStub.E_NOTIMPL;
    public int SaveViewState() => FolderViewStub.E_NOTIMPL;
    public int SelectItem(IntPtr pidlItem, uint uFlags) => state.Select(state.ResolveChild(pidlItem), uFlags);
    public int GetItemObject(uint uItem, ref Guid riid, IntPtr ppv) => ComOut.NotImpl(ppv);
}
