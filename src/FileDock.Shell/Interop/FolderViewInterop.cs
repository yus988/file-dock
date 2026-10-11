using System.Runtime.InteropServices;

namespace FileDock.Shell.Interop;

// 既定の動詞を「一覧から開いた」形で実行するための site とビュー（FolderViewSite）が使うインターフェイス。
// 自前で実装する側なので、出力の引数は IntPtr で受け、NULL なら書かない
// （windows.system.launcher は GetGroupBy の pfAscending に NULL を渡す。out にすると書き込みで落ちて E_POINTER になる）。

[ComImport, Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IObjectWithSite
{
    [PreserveSig] int SetSite([MarshalAs(UnmanagedType.IUnknown)] object? pUnkSite);
    [PreserveSig] int GetSite(ref Guid riid, out IntPtr ppvSite);
}

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleServiceProvider
{
    [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, IntPtr ppvObject);
}

[StructLayout(LayoutKind.Sequential)]
internal struct SORTCOLUMN
{
    public PROPERTYKEY propkey;
    public int direction;
}

/// <summary>IFolderView + IFolderView2（shobjidl_core.h の順）。</summary>
[ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFolderView2
{
    // IFolderView
    [PreserveSig] int GetCurrentViewMode(IntPtr pViewMode);
    [PreserveSig] int SetCurrentViewMode(uint viewMode);
    [PreserveSig] int GetFolder(ref Guid riid, IntPtr ppv);
    [PreserveSig] int Item(int iItemIndex, IntPtr ppidl);
    [PreserveSig] int ItemCount(uint uFlags, IntPtr pcItems);
    [PreserveSig] int Items(uint uFlags, ref Guid riid, IntPtr ppv);
    [PreserveSig] int GetSelectionMarkedItem(IntPtr piItem);
    [PreserveSig] int GetFocusedItem(IntPtr piItem);
    [PreserveSig] int GetItemPosition(IntPtr pidl, IntPtr ppt);
    [PreserveSig] int GetSpacing(IntPtr ppt);
    [PreserveSig] int GetDefaultSpacing(IntPtr ppt);
    [PreserveSig] int GetAutoArrange();
    [PreserveSig] int SelectItem(int iItem, uint dwFlags);
    [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);

    // IFolderView2
    [PreserveSig] int SetGroupBy(IntPtr key, int fAscending);
    [PreserveSig] int GetGroupBy(IntPtr pkey, IntPtr pfAscending);
    [PreserveSig] int SetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr propvar);
    [PreserveSig] int GetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr ppropvar);
    [PreserveSig] int SetTileViewProperties(IntPtr pidl, IntPtr pszPropList);
    [PreserveSig] int SetExtendedTileViewProperties(IntPtr pidl, IntPtr pszPropList);
    [PreserveSig] int SetText(int iType, IntPtr pwszText);
    [PreserveSig] int SetCurrentFolderFlags(uint dwMask, uint dwFlags);
    [PreserveSig] int GetCurrentFolderFlags(IntPtr pdwFlags);
    [PreserveSig] int GetSortColumnCount(IntPtr pcColumns);
    [PreserveSig] int SetSortColumns(IntPtr rgSortColumns, int cColumns);
    [PreserveSig] int GetSortColumns(IntPtr rgSortColumns, int cColumns);
    [PreserveSig] int GetItem(int iItem, ref Guid riid, IntPtr ppv);
    [PreserveSig] int GetVisibleItem(int iStart, int fPrevious, IntPtr piItem);
    [PreserveSig] int GetSelectedItem(int iStart, IntPtr piItem);
    [PreserveSig] int GetSelection(int fNoneImpliesFolder, IntPtr ppsia);
    [PreserveSig] int GetSelectionState(IntPtr pidl, IntPtr pdwFlags);
    [PreserveSig] int InvokeVerbOnSelection(IntPtr pszVerb);
    [PreserveSig] int SetViewModeAndIconSize(uint uViewMode, int iImageSize);
    [PreserveSig] int GetViewModeAndIconSize(IntPtr puViewMode, IntPtr piImageSize);
    [PreserveSig] int SetGroupSubsetCount(uint cVisibleRows);
    [PreserveSig] int GetGroupSubsetCount(IntPtr pcVisibleRows);
    [PreserveSig] int SetRedraw(int fRedrawOn);
    [PreserveSig] int IsMoveInSameFolder();
    [PreserveSig] int DoRename();
}

[ComImport, Guid("1079ACFC-29BD-11D3-8E0D-00C04F6837D5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistIDList
{
    [PreserveSig] int GetClassID(IntPtr pClassID);
    [PreserveSig] int SetIDList(IntPtr pidl);
    [PreserveSig] int GetIDList(IntPtr ppidl);
}

[ComImport, Guid("D8EC27BB-3F3B-4042-B10A-4ACFD924D453"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IColumnManager
{
    [PreserveSig] int SetColumnInfo(IntPtr propkey, IntPtr pcmci);
    [PreserveSig] int GetColumnInfo(IntPtr propkey, IntPtr pcmci);
    [PreserveSig] int GetColumnCount(uint dwFlags, IntPtr puCount);
    [PreserveSig] int GetColumns(uint dwFlags, IntPtr rgkeyOrder, uint cColumns);
    [PreserveSig] int SetColumns(IntPtr rgkeyOrder, uint cVisible);
}
