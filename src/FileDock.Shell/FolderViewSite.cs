using System.Runtime.InteropServices;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

/// <summary>
/// 既定の動詞を実行するときにコンテキスト メニューへ渡す site（DESIGN 4.3）。
/// SID_SFolderView に FolderViewStub を返し、エクスプローラーの一覧から開いたときと同じ情報（フォルダ・選択・並べ替え）を見せる。
/// フォトなどパッケージ アプリの既定の動詞（windows.system.launcher の DelegateExecute）は、
/// この情報からフォルダの項目の並びを作って起動先に渡す（左右キーで前後のファイルへ移れる）。
/// </summary>
[ComVisible(true)]
internal sealed class FolderViewSite : IOleServiceProvider
{
    private static readonly Guid SID_SFolderView = new("CDE725B0-CCC9-4519-917E-325D72FAB4CE");

    private readonly FolderViewStub _view;

    public FolderViewSite(FolderViewInfo info) => _view = new FolderViewStub(info);

    public int QueryService(ref Guid guidService, ref Guid riid, IntPtr ppvObject)
    {
        if (ppvObject == IntPtr.Zero) return FolderViewStub.E_POINTER;
        Marshal.WriteIntPtr(ppvObject, IntPtr.Zero);
        if (guidService != SID_SFolderView) return FolderViewStub.E_NOINTERFACE;
        var unk = Marshal.GetIUnknownForObject(_view);
        try
        {
            int hr = Marshal.QueryInterface(unk, in riid, out var ppv);
            if (hr >= 0) Marshal.WriteIntPtr(ppvObject, ppv);
            return hr;
        }
        finally
        {
            Marshal.Release(unk);
        }
    }
}

/// <summary>
/// 読み取りだけの最小のフォルダ ビュー。項目は FolderViewInfo.ItemPaths（一覧の表示順）、選択とフォーカスは開く項目。
/// 起動側が使うのは GetSelectedItem・IPersistIDList.GetIDList・GetViewModeAndIconSize・GetGroupBy・GetSortColumns・
/// IColumnManager.GetColumns（2026-10 の windows.system.launcher で確認）。ほかは一般のビューとして筋の通る値を返すか E_NOTIMPL。
/// </summary>
[ComVisible(true)]
internal sealed class FolderViewStub : IFolderView2, IPersistIDList, IColumnManager
{
    internal const int S_OK = 0;
    internal const int S_FALSE = 1;
    internal const int E_NOTIMPL = unchecked((int)0x80004001);
    internal const int E_NOINTERFACE = unchecked((int)0x80004002);
    internal const int E_POINTER = unchecked((int)0x80004003);
    internal const int E_FAIL = unchecked((int)0x80004005);
    internal const int E_INVALIDARG = unchecked((int)0x80070057);

    private const uint FVM_DETAILS = 4;
    private const uint SVGIO_SELECTION = 0x1;
    private const uint SVGIO_ALLVIEW = 0x2;
    private const uint SVGIO_TYPE_MASK = 0xF;
    private const int SORT_ASCENDING = 1;
    private const int SORT_DESCENDING = -1;

    private static readonly Guid BHID_SFObject = new("3981E224-F559-11D3-8E3A-00C04F6837D5");
    private const string FMTID_Storage = "B725F130-47EF-101A-A5F1-02608C9EEBAC";
    private static readonly PROPERTYKEY PKEY_ItemNameDisplay = Key(FMTID_Storage, 10);

    private readonly FolderViewInfo _info;
    private readonly int _focused;

    public FolderViewStub(FolderViewInfo info)
    {
        _info = info;
        _focused = info.FocusedIndex >= 0 && info.FocusedIndex < info.ItemPaths.Count ? info.FocusedIndex : -1;
    }

    /// <summary>並べ替えの列に当たるシェルのプロパティ。</summary>
    internal static PROPERTYKEY SortKey(ShellSortProperty sort) => sort switch
    {
        ShellSortProperty.DateModified => Key(FMTID_Storage, 14),
        ShellSortProperty.DateCreated => Key(FMTID_Storage, 15),
        ShellSortProperty.Type => Key(FMTID_Storage, 4),
        ShellSortProperty.Size => Key(FMTID_Storage, 12),
        ShellSortProperty.Extension => Key("E4F10A3C-49E6-405D-8288-A23BD4EEAA6C", 100),
        _ => PKEY_ItemNameDisplay,
    };

    private static PROPERTYKEY Key(string fmtid, uint pid) => new() { fmtid = new Guid(fmtid), pid = pid };

    /// <summary>表示している列。名前と、名前以外で並べていればその列。</summary>
    private PROPERTYKEY[] Columns()
        => _info.Sort == ShellSortProperty.Name ? [PKEY_ItemNameDisplay] : [PKEY_ItemNameDisplay, SortKey(_info.Sort)];

    private int[] Indices(uint flags) => (flags & SVGIO_TYPE_MASK) switch
    {
        SVGIO_SELECTION => _focused >= 0 ? [_focused] : [],
        SVGIO_ALLVIEW => Enumerable.Range(0, _info.ItemPaths.Count).ToArray(),
        _ => [],
    };

    private static int WriteInt(IntPtr p, int value)
    {
        if (p == IntPtr.Zero) return E_POINTER;
        Marshal.WriteInt32(p, value);
        return S_OK;
    }

    private static void Clear(IntPtr pp)
    {
        if (pp != IntPtr.Zero) Marshal.WriteIntPtr(pp, IntPtr.Zero);
    }

    /// <summary>indices の項目の IShellItemArray を riid で返す。</summary>
    private int CreateItemArray(int[] indices, ref Guid riid, IntPtr ppv)
    {
        if (ppv == IntPtr.Zero) return E_POINTER;
        Clear(ppv);
        if (indices.Length == 0) return E_FAIL;
        var pidls = new IntPtr[indices.Length];
        IShellItemArray? array = null;
        try
        {
            for (int i = 0; i < indices.Length; i++)
            {
                pidls[i] = NativeMethods.ParsePidl(_info.ItemPaths[indices[i]]);
                if (pidls[i] == IntPtr.Zero) return E_FAIL;
            }
            int hr = NativeMethods.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out array);
            if (hr < 0) return hr;
            return QueryInterfaceOf(array, ref riid, ppv);
        }
        finally
        {
            foreach (var p in pidls) if (p != IntPtr.Zero) NativeMethods.ILFree(p);
            NativeMethods.ReleaseCom(array);
        }
    }

    private static int QueryInterfaceOf(object o, ref Guid riid, IntPtr ppv)
    {
        var unk = Marshal.GetIUnknownForObject(o);
        try
        {
            int hr = Marshal.QueryInterface(unk, in riid, out var p);
            if (hr >= 0) Marshal.WriteIntPtr(ppv, p);
            return hr;
        }
        finally
        {
            Marshal.Release(unk);
        }
    }

    // ---- IFolderView ----

    public int GetCurrentViewMode(IntPtr pViewMode) => WriteInt(pViewMode, (int)FVM_DETAILS);
    public int SetCurrentViewMode(uint viewMode) => E_NOTIMPL;

    public int GetFolder(ref Guid riid, IntPtr ppv)
    {
        if (ppv == IntPtr.Zero) return E_POINTER;
        Clear(ppv);
        var folder = NativeMethods.CreateShellItem(_info.FolderPath);
        if (folder is null) return E_FAIL;
        try
        {
            int hr = QueryInterfaceOf(folder, ref riid, ppv);
            if (hr >= 0) return hr;
            var bhid = BHID_SFObject;
            hr = folder.BindToHandler(IntPtr.Zero, ref bhid, ref riid, out var p);
            if (hr >= 0) Marshal.WriteIntPtr(ppv, p);
            return hr;
        }
        finally
        {
            NativeMethods.ReleaseCom(folder);
        }
    }

    public int Item(int iItemIndex, IntPtr ppidl)
    {
        if (ppidl == IntPtr.Zero) return E_POINTER;
        Clear(ppidl);
        if (iItemIndex < 0 || iItemIndex >= _info.ItemPaths.Count) return E_INVALIDARG;
        var full = NativeMethods.ParsePidl(_info.ItemPaths[iItemIndex]);
        if (full == IntPtr.Zero) return E_FAIL;
        try
        {
            var child = NativeMethods.ILClone(NativeMethods.ILFindLastID(full));
            if (child == IntPtr.Zero) return E_FAIL;
            Marshal.WriteIntPtr(ppidl, child);
            return S_OK;
        }
        finally
        {
            NativeMethods.ILFree(full);
        }
    }

    public int ItemCount(uint uFlags, IntPtr pcItems) => WriteInt(pcItems, Indices(uFlags).Length);
    public int Items(uint uFlags, ref Guid riid, IntPtr ppv) => CreateItemArray(Indices(uFlags), ref riid, ppv);
    public int GetSelectionMarkedItem(IntPtr piItem) => WriteInt(piItem, _focused);
    public int GetFocusedItem(IntPtr piItem) => WriteInt(piItem, _focused);
    public int GetItemPosition(IntPtr pidl, IntPtr ppt) => E_NOTIMPL;
    public int GetSpacing(IntPtr ppt) => E_NOTIMPL;
    public int GetDefaultSpacing(IntPtr ppt) => E_NOTIMPL;
    public int GetAutoArrange() => S_FALSE;
    public int SelectItem(int iItem, uint dwFlags) => E_NOTIMPL;
    public int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags) => E_NOTIMPL;

    // ---- IFolderView2 ----

    public int SetGroupBy(IntPtr key, int fAscending) => E_NOTIMPL;

    /// <summary>グループ化なし（S_FALSE）。エクスプローラーのビューと同じ返し方。</summary>
    public int GetGroupBy(IntPtr pkey, IntPtr pfAscending)
    {
        if (pkey != IntPtr.Zero) Marshal.StructureToPtr(default(PROPERTYKEY), pkey, false);
        if (pfAscending != IntPtr.Zero) Marshal.WriteInt32(pfAscending, 1);
        return S_FALSE;
    }

    public int SetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr propvar) => E_NOTIMPL;
    public int GetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr ppropvar) => E_NOTIMPL;
    public int SetTileViewProperties(IntPtr pidl, IntPtr pszPropList) => E_NOTIMPL;
    public int SetExtendedTileViewProperties(IntPtr pidl, IntPtr pszPropList) => E_NOTIMPL;
    public int SetText(int iType, IntPtr pwszText) => E_NOTIMPL;
    public int SetCurrentFolderFlags(uint dwMask, uint dwFlags) => E_NOTIMPL;
    public int GetCurrentFolderFlags(IntPtr pdwFlags) => WriteInt(pdwFlags, 0);
    public int GetSortColumnCount(IntPtr pcColumns) => WriteInt(pcColumns, 1);
    public int SetSortColumns(IntPtr rgSortColumns, int cColumns) => E_NOTIMPL;

    public int GetSortColumns(IntPtr rgSortColumns, int cColumns)
    {
        if (rgSortColumns == IntPtr.Zero) return E_POINTER;
        if (cColumns < 1) return E_INVALIDARG;
        var column = new SORTCOLUMN { propkey = SortKey(_info.Sort), direction = _info.Descending ? SORT_DESCENDING : SORT_ASCENDING };
        Marshal.StructureToPtr(column, rgSortColumns, false);
        return S_OK;
    }

    public int GetItem(int iItem, ref Guid riid, IntPtr ppv)
    {
        if (ppv == IntPtr.Zero) return E_POINTER;
        Clear(ppv);
        if (iItem < 0 || iItem >= _info.ItemPaths.Count) return E_INVALIDARG;
        int hr = NativeMethods.SHCreateItemFromParsingName(_info.ItemPaths[iItem], IntPtr.Zero, ref riid, out var p);
        if (hr >= 0) Marshal.WriteIntPtr(ppv, p);
        return hr;
    }

    public int GetVisibleItem(int iStart, int fPrevious, IntPtr piItem)
    {
        int next = fPrevious != 0 ? iStart - 1 : iStart + 1;
        if (next < 0 || next >= _info.ItemPaths.Count)
        {
            WriteInt(piItem, -1);
            return S_FALSE;
        }
        return WriteInt(piItem, next);
    }

    public int GetSelectedItem(int iStart, IntPtr piItem)
    {
        if (_focused < 0 || _focused < iStart)
        {
            WriteInt(piItem, -1);
            return S_FALSE;
        }
        return WriteInt(piItem, _focused);
    }

    public int GetSelection(int fNoneImpliesFolder, IntPtr ppsia)
    {
        var iid = ComIids.IShellItemArray;
        return CreateItemArray(Indices(SVGIO_SELECTION), ref iid, ppsia);
    }

    public int GetSelectionState(IntPtr pidl, IntPtr pdwFlags) => E_NOTIMPL;
    public int InvokeVerbOnSelection(IntPtr pszVerb) => E_NOTIMPL;
    public int SetViewModeAndIconSize(uint uViewMode, int iImageSize) => E_NOTIMPL;

    public int GetViewModeAndIconSize(IntPtr puViewMode, IntPtr piImageSize)
    {
        if (puViewMode != IntPtr.Zero) Marshal.WriteInt32(puViewMode, (int)FVM_DETAILS);
        if (piImageSize != IntPtr.Zero) Marshal.WriteInt32(piImageSize, 16);
        return S_OK;
    }

    public int SetGroupSubsetCount(uint cVisibleRows) => E_NOTIMPL;
    public int GetGroupSubsetCount(IntPtr pcVisibleRows) => E_NOTIMPL;
    public int SetRedraw(int fRedrawOn) => E_NOTIMPL;
    public int IsMoveInSameFolder() => S_FALSE;
    public int DoRename() => E_NOTIMPL;

    // ---- IPersistIDList（ビューのフォルダ） ----

    public int GetClassID(IntPtr pClassID) => E_NOTIMPL;
    public int SetIDList(IntPtr pidl) => E_NOTIMPL;

    public int GetIDList(IntPtr ppidl)
    {
        if (ppidl == IntPtr.Zero) return E_POINTER;
        var pidl = NativeMethods.ParsePidl(_info.FolderPath);
        Marshal.WriteIntPtr(ppidl, pidl);
        return pidl != IntPtr.Zero ? S_OK : E_FAIL;
    }

    // ---- IColumnManager ----

    public int SetColumnInfo(IntPtr propkey, IntPtr pcmci) => E_NOTIMPL;
    public int GetColumnInfo(IntPtr propkey, IntPtr pcmci) => E_NOTIMPL;
    public int GetColumnCount(uint dwFlags, IntPtr puCount) => WriteInt(puCount, Columns().Length);

    public int GetColumns(uint dwFlags, IntPtr rgkeyOrder, uint cColumns)
    {
        if (rgkeyOrder == IntPtr.Zero) return E_POINTER;
        var columns = Columns();
        int size = Marshal.SizeOf<PROPERTYKEY>();
        for (int i = 0; i < columns.Length && i < cColumns; i++)
            Marshal.StructureToPtr(columns[i], rgkeyOrder + i * size, false);
        return S_OK;
    }

    public int SetColumns(IntPtr rgkeyOrder, uint cVisible) => E_NOTIMPL;
}
