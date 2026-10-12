using System.Runtime.InteropServices;

namespace FileDock.Shell.Interop;

// シェルのウィンドウ一覧（ShellWindows）に FileDock のタブを載せるためのインターフェイス（DESIGN 4.11）。
// IShellWindows は呼ぶ側、IWebBrowser2 / IShellFolderViewDual / IShellView は自前で実装する側。
// 実装する側は vtable の並びを SDK（exdisp.idl / shldisp.idl / shobjidl_core.idl）と同じにし、
// IDispatch の 4 つも自前で持つ（型情報はシステムの型ライブラリから取り、DispInvoke で vtable を呼ぶ）。
// 出力の引数は IntPtr で受け、NULL なら書かない。

/// <summary>IShellWindows（exdisp.idl の順）。呼ぶのは RegisterPending・Register・Revoke・OnNavigate だけ。</summary>
[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    [PreserveSig] int get_Count(out int count);
    [PreserveSig] int Item([MarshalAs(UnmanagedType.Struct)] object index, out IntPtr folder);
    [PreserveSig] int _NewEnum(out IntPtr ppunk);
    [PreserveSig] int Register(IntPtr pid, int hwnd, int swClass, out int plCookie);
    [PreserveSig] int RegisterPending(int lThreadId, [MarshalAs(UnmanagedType.Struct)] ref object pvarloc,
        [MarshalAs(UnmanagedType.Struct)] ref object? pvarlocRoot, int swClass, out int plCookie);
    [PreserveSig] int Revoke(int lCookie);
    [PreserveSig] int OnNavigate(int lCookie, [MarshalAs(UnmanagedType.Struct)] ref object pvarLoc);
    [PreserveSig] int OnActivated(int lCookie, short fActive);
    [PreserveSig] int FindWindowSW(IntPtr pvarLoc, IntPtr pvarLocRoot, int swClass, IntPtr phwnd, int swfwOptions, IntPtr ppdispOut);
    [PreserveSig] int OnCreated(int lCookie, IntPtr punk);
    [PreserveSig] int ProcessAttachDetach(short fAttach);
}

/// <summary>IDispatch + IWebBrowser + IWebBrowserApp + IWebBrowser2（exdisp.idl の順）。</summary>
[ComImport, Guid("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWebBrowser2Vtbl
{
    // IDispatch
    [PreserveSig] int GetTypeInfoCount(IntPtr pctinfo);
    [PreserveSig] int GetTypeInfo(uint iTInfo, uint lcid, IntPtr ppTInfo);
    [PreserveSig] int GetIDsOfNames(IntPtr riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId);
    [PreserveSig] int Invoke(int dispIdMember, IntPtr riid, uint lcid, ushort wFlags, IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr);

    // IWebBrowser
    [PreserveSig] int GoBack();
    [PreserveSig] int GoForward();
    [PreserveSig] int GoHome();
    [PreserveSig] int GoSearch();
    [PreserveSig] int Navigate(IntPtr url, IntPtr flags, IntPtr targetFrameName, IntPtr postData, IntPtr headers);
    [PreserveSig] int Refresh();
    [PreserveSig] int Refresh2(IntPtr level);
    [PreserveSig] int Stop();
    [PreserveSig] int get_Application(IntPtr ppDisp);
    [PreserveSig] int get_Parent(IntPtr ppDisp);
    [PreserveSig] int get_Container(IntPtr ppDisp);
    [PreserveSig] int get_Document(IntPtr ppDisp);
    [PreserveSig] int get_TopLevelContainer(IntPtr pBool);
    [PreserveSig] int get_Type(IntPtr pbstr);
    [PreserveSig] int get_Left(IntPtr pl);
    [PreserveSig] int put_Left(int left);
    [PreserveSig] int get_Top(IntPtr pl);
    [PreserveSig] int put_Top(int top);
    [PreserveSig] int get_Width(IntPtr pl);
    [PreserveSig] int put_Width(int width);
    [PreserveSig] int get_Height(IntPtr pl);
    [PreserveSig] int put_Height(int height);
    [PreserveSig] int get_LocationName(IntPtr pbstr);
    [PreserveSig] int get_LocationURL(IntPtr pbstr);
    [PreserveSig] int get_Busy(IntPtr pBool);

    // IWebBrowserApp
    [PreserveSig] int Quit();
    [PreserveSig] int ClientToWindow(IntPtr pcx, IntPtr pcy);
    [PreserveSig] int PutProperty(IntPtr property, IntPtr vtValue);
    [PreserveSig] int GetProperty(IntPtr property, IntPtr pvtValue);
    [PreserveSig] int get_Name(IntPtr pbstr);
    [PreserveSig] int get_HWND(IntPtr pHWND);
    [PreserveSig] int get_FullName(IntPtr pbstr);
    [PreserveSig] int get_Path(IntPtr pbstr);
    [PreserveSig] int get_Visible(IntPtr pBool);
    [PreserveSig] int put_Visible(short value);
    [PreserveSig] int get_StatusBar(IntPtr pBool);
    [PreserveSig] int put_StatusBar(short value);
    [PreserveSig] int get_StatusText(IntPtr pbstr);
    [PreserveSig] int put_StatusText(IntPtr bstr);
    [PreserveSig] int get_ToolBar(IntPtr pValue);
    [PreserveSig] int put_ToolBar(int value);
    [PreserveSig] int get_MenuBar(IntPtr pBool);
    [PreserveSig] int put_MenuBar(short value);
    [PreserveSig] int get_FullScreen(IntPtr pBool);
    [PreserveSig] int put_FullScreen(short value);

    // IWebBrowser2
    [PreserveSig] int Navigate2(IntPtr url, IntPtr flags, IntPtr targetFrameName, IntPtr postData, IntPtr headers);
    [PreserveSig] int QueryStatusWB(int cmdID, IntPtr pcmdf);
    [PreserveSig] int ExecWB(int cmdID, int cmdexecopt, IntPtr pvaIn, IntPtr pvaOut);
    [PreserveSig] int ShowBrowserBar(IntPtr pvaClsid, IntPtr pvarShow, IntPtr pvarSize);
    [PreserveSig] int get_ReadyState(IntPtr plReadyState);
    [PreserveSig] int get_Offline(IntPtr pBool);
    [PreserveSig] int put_Offline(short value);
    [PreserveSig] int get_Silent(IntPtr pBool);
    [PreserveSig] int put_Silent(short value);
    [PreserveSig] int get_RegisterAsBrowser(IntPtr pBool);
    [PreserveSig] int put_RegisterAsBrowser(short value);
    [PreserveSig] int get_RegisterAsDropTarget(IntPtr pBool);
    [PreserveSig] int put_RegisterAsDropTarget(short value);
    [PreserveSig] int get_TheaterMode(IntPtr pBool);
    [PreserveSig] int put_TheaterMode(short value);
    [PreserveSig] int get_AddressBar(IntPtr pBool);
    [PreserveSig] int put_AddressBar(short value);
    [PreserveSig] int get_Resizable(IntPtr pBool);
    [PreserveSig] int put_Resizable(short value);
}

/// <summary>IDispatch + IShellFolderViewDual（shldisp.idl の順）。VARIANT の値渡しは x64 ではポインター渡し。</summary>
[ComImport, Guid("E7A1AF80-4D96-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellFolderViewDualVtbl
{
    // IDispatch
    [PreserveSig] int GetTypeInfoCount(IntPtr pctinfo);
    [PreserveSig] int GetTypeInfo(uint iTInfo, uint lcid, IntPtr ppTInfo);
    [PreserveSig] int GetIDsOfNames(IntPtr riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId);
    [PreserveSig] int Invoke(int dispIdMember, IntPtr riid, uint lcid, ushort wFlags, IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr);

    // IShellFolderViewDual
    [PreserveSig] int get_Application(IntPtr ppid);
    [PreserveSig] int get_Parent(IntPtr ppid);
    [PreserveSig] int get_Folder(IntPtr ppid);
    [PreserveSig] int SelectedItems(IntPtr ppid);
    [PreserveSig] int get_FocusedItem(IntPtr ppid);
    [PreserveSig] int SelectItem(IntPtr pvfi, int dwFlags);
    [PreserveSig] int PopupItemMenu(IntPtr pfi, IntPtr vx, IntPtr vy, IntPtr pbs);
    [PreserveSig] int get_Script(IntPtr ppDisp);
    [PreserveSig] int get_ViewOptions(IntPtr plViewOptions);
}

/// <summary>IOleWindow + IShellView（shobjidl_core.idl の順）。</summary>
[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellViewVtbl
{
    // IOleWindow
    [PreserveSig] int GetWindow(IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp(int fEnterMode);

    // IShellView
    [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
    [PreserveSig] int EnableModeless(int fEnable);
    [PreserveSig] int UIActivate(uint uState);
    [PreserveSig] int Refresh();
    [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, IntPtr phWnd);
    [PreserveSig] int DestroyViewWindow();
    [PreserveSig] int GetCurrentInfo(IntPtr pfs);
    [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
    [PreserveSig] int SaveViewState();
    [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
    [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, IntPtr ppv);
}

internal static class ShellWindowsNative
{
    public static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    public static readonly Guid CLSID_Shell = new("13709620-C279-11CE-A49E-444553540000");
    public static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");
    public static readonly Guid IID_ITypeInfo = new("00020401-0000-0000-C000-000000000046");
    public static readonly Guid IID_IWebBrowser = new("EAB22AC1-30C1-11CF-A7EB-0000C05BAE0B");
    public static readonly Guid IID_IWebBrowserApp = new("0002DF05-0000-0000-C000-000000000046");
    public static readonly Guid IID_IWebBrowser2 = new("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E");
    public static readonly Guid IID_IShellFolderViewDual = new("E7A1AF80-4D96-11CF-960C-0080C7F4EE85");
    public static readonly Guid IID_IShellView = new("000214E3-0000-0000-C000-000000000046");
    public static readonly Guid IID_IOleWindow = new("00000114-0000-0000-C000-000000000046");

    /// <summary>SID_SFolderView（= IID_IFolderView）。SHOpenFolderAndSelectItems がビューを取る service。</summary>
    public static readonly Guid SID_SFolderView = new("CDE725B0-CCC9-4519-917E-325D72FAB4CE");

    /// <summary>Microsoft Internet Controls（ieframe.dll）。IWebBrowser2 の型情報。</summary>
    public static readonly Guid LIBID_SHDocVw = new("EAB22AC0-30C1-11CF-A7EB-0000C05BAE0B");

    /// <summary>Microsoft Shell Controls And Automation（shell32.dll）。IShellFolderViewDual の型情報。</summary>
    public static readonly Guid LIBID_Shell32 = new("50A7E9B0-70EF-11D1-B75A-00A0C90564FE");

    public const int SWC_BROWSER = 1;

    public const uint SVSI_SELECT = 0x1;
    public const uint SVSI_EDIT = 0x3;
    public const uint SVSI_DESELECTOTHERS = 0x4;

    public const short VARIANT_TRUE = -1;
    public const short VARIANT_FALSE = 0;
    public const int READYSTATE_COMPLETE = 4;

    public const int RPC_E_DISCONNECTED = unchecked((int)0x80010108);
    public const int RPC_S_SERVER_UNAVAILABLE = unchecked((int)0x800706BA);
    public const int RPC_S_CALL_FAILED = unchecked((int)0x800706BE);
    public const int CO_E_OBJNOTCONNECTED = unchecked((int)0x800401FD);

    [DllImport("oleaut32.dll")]
    public static extern int LoadRegTypeLib(ref Guid rguid, ushort wVerMajor, ushort wVerMinor, int lcid,
        out System.Runtime.InteropServices.ComTypes.ITypeLib pptlib);

    [DllImport("oleaut32.dll")]
    public static extern int DispGetIDsOfNames(IntPtr ptinfo, IntPtr rgszNames, uint cNames, IntPtr rgdispid);

    [DllImport("oleaut32.dll")]
    public static extern int DispInvoke(IntPtr _this, IntPtr ptinfo, int dispidMember, ushort wFlags, IntPtr pparams,
        IntPtr pvarResult, IntPtr pexcepinfo, IntPtr puArgErr);

    [DllImport("shell32.dll")]
    public static extern uint ILGetSize(IntPtr pidl);

    [DllImport("shell32.dll")]
    public static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
