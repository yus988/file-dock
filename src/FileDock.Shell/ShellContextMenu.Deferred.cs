using System.Runtime.InteropServices;
using Microsoft.Win32;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellContextMenu
{
    // 後から読み込む拡張のコマンド ID（拡張ごとに DeferredIdSpan ずつ）
    private const uint DeferredIdFirst = 0x8000;
    private const uint DeferredIdSpan = 0x800;
    private const int MaxDeferred = 8;
    // 「読み込み中」の仮の項目（無効なので選ばれない）
    private const uint PlaceholderId = 0xC000;

    internal sealed partial class MenuSession
    {
        /// <summary>サブメニューを開いたときに読み込むシェル拡張 1 つ（DESIGN 4.6.2）。</summary>
        private sealed class DeferredHandler
        {
            public required Guid Clsid { get; init; }
            public required string ClassKey { get; init; }
            public required IntPtr Popup { get; init; }
            public required uint IdFirst { get; init; }
            public uint IdLast => IdFirst + DeferredIdSpan - 1;
            public bool Loaded;
            public object? Instance;
            public IContextMenu? Menu;
            public IContextMenu2? Menu2;
            public IContextMenu3? Menu3;
            // 拡張が入れたサブメニュー（メッセージをこの拡張だけに回す）
            public readonly HashSet<IntPtr> SubMenus = new();
        }

        private readonly List<DeferredHandler> _deferred = new();
        private readonly List<RegistryKey> _classKeys = new();
        private IntPtr _dataObject;
        private bool _background;
        // _pidls の先頭からの、選んだ項目の数（その後ろは親フォルダーなど）
        private int _itemCount;

        /// <summary>項目の種類のキー（拡張が登録されているかを見る）。</summary>
        private string[] _handlerKeys = [];

        /// <summary>
        /// 規則で「読み込まない」「後から読み込む」拡張を、このプロセスの中だけで作らせない（Dispose で元に戻す）。
        /// 整理しないメニュー（Shift+右クリック・整理オフ）は全部をそのまま読み込む。
        /// </summary>
        private IDisposable? BlockRuledHandlers(ShellMenuCuration? curation, bool extended)
        {
            if (curation is not { Rearrange: true } || extended || curation.HandlerRules.Count == 0) return null;
            var rules = curation.HandlerRules.Where(r => IsApplicable(r.Clsid)).ToList();
            return rules.Count == 0 ? null : BlockHandlers(rules.Select(r => r.Clsid));
        }

        private bool IsApplicable(Guid clsid) => _handlerKeys.Any(k => IsRegisteredHandler(k, clsid));

        private static bool IsRegisteredHandler(string classKey, Guid clsid)
        {
            try
            {
                using var handlers = Registry.ClassesRoot.OpenSubKey(classKey + "\\shellex\\ContextMenuHandlers");
                if (handlers is null) return false;
                foreach (var name in handlers.GetSubKeyNames())
                {
                    if (Guid.TryParse(name, out var byName) && byName == clsid) return true;
                    using var sub = handlers.OpenSubKey(name);
                    if (Guid.TryParse(sub?.GetValue(null) as string, out var byValue) && byValue == clsid) return true;
                }
            }
            catch
            {
                // 読めないキーは無いものとして扱う
            }
            return false;
        }

        /// <summary>整理の後で、後から読み込む拡張の行き先のサブメニュー（無ければ「読み込み中」だけの物を作る）を用意する。</summary>
        private void AttachDeferredHandlers(ShellMenuCuration curation)
        {
            uint rootStyle = MenuInterop.GetMenuStyle(HMenu);
            foreach (var rule in curation.HandlerRules)
            {
                if (rule.Group is not { Length: > 0 } group || _deferred.Count >= MaxDeferred) continue;
                var key = _handlerKeys.FirstOrDefault(k => IsRegisteredHandler(k, rule.Clsid));
                if (key is null) continue;
                var popup = CuratedGroups.FirstOrDefault(g => g.Name.Equals(group, StringComparison.OrdinalIgnoreCase)).Menu;
                if (popup == IntPtr.Zero)
                {
                    popup = MenuInterop.CreatePopupMenu();
                    if (popup == IntPtr.Zero) continue;
                    _ownPopups.Add(popup);
                    if (rootStyle != 0) MenuInterop.SetMenuStyle(popup, rootStyle);
                    AppendDisabled(popup, "読み込み中…", PlaceholderId);
                    InsertGroup(group, popup, curation.GroupOrder);
                    CuratedGroups.Add((group, popup));
                }
                _deferred.Add(new DeferredHandler
                {
                    Clsid = rule.Clsid,
                    ClassKey = key,
                    Popup = popup,
                    IdFirst = DeferredIdFirst + (uint)_deferred.Count * DeferredIdSpan,
                });
            }
        }

        /// <summary>整理で作ったサブメニューの並び（GroupOrder）に合わせて、最上位へサブメニューを入れる。</summary>
        private void InsertGroup(string name, IntPtr popup, IReadOnlyList<string> order)
        {
            int rank = Rank(order, name);
            int count = MenuInterop.GetMenuItemCount(HMenu);
            // 自分より後ろの順番のサブメニューの前へ。無ければ末尾（区切りを挟む）
            for (int pos = 0; pos < count; pos++)
            {
                var mii = NewInfo(MenuInterop.MIIM_SUBMENU);
                if (!MenuInterop.GetMenuItemInfo(HMenu, (uint)pos, true, ref mii) || mii.hSubMenu == IntPtr.Zero) continue;
                var group = CuratedGroups.FirstOrDefault(g => g.Menu == mii.hSubMenu);
                if (group.Menu == IntPtr.Zero || Rank(order, group.Name) <= rank) continue;
                InsertSubmenuAt(HMenu, pos, name, popup);
                return;
            }
            if (count > 0 && !IsSeparator(HMenu, count - 1) && CuratedGroups.Count == 0) AppendSeparator(HMenu);
            InsertSubmenuAt(HMenu, MenuInterop.GetMenuItemCount(HMenu), name, popup);
        }

        private static int Rank(IReadOnlyList<string> order, string name)
        {
            int i = IndexOfIgnoreCase(order, name);
            return i < 0 ? int.MaxValue : i;
        }

        private static void InsertSubmenuAt(IntPtr menu, int pos, string name, IntPtr popup)
        {
            var label = name.Replace("&", "&&");
            var text = Marshal.StringToHGlobalUni(label);
            try
            {
                var mii = NewInfo(MenuInterop.MIIM_STRING | MenuInterop.MIIM_SUBMENU | MenuInterop.MIIM_FTYPE);
                mii.dwTypeData = text;
                mii.cch = (uint)label.Length;
                mii.hSubMenu = popup;
                MenuInterop.InsertMenuItem(menu, (uint)pos, true, ref mii);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        private static void AppendDisabled(IntPtr menu, string label, uint id)
        {
            var text = Marshal.StringToHGlobalUni(label);
            try
            {
                var mii = NewInfo(MenuInterop.MIIM_STRING | MenuInterop.MIIM_ID | MenuInterop.MIIM_STATE | MenuInterop.MIIM_FTYPE);
                mii.dwTypeData = text;
                mii.cch = (uint)label.Length;
                mii.wID = id;
                mii.fState = NativeMethods.MFS_DISABLED;
                MenuInterop.InsertMenuItem(menu, (uint)MenuInterop.GetMenuItemCount(menu), true, ref mii);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        /// <summary>後から読み込む拡張の行き先のサブメニュー（確認用）。</summary>
        internal IReadOnlyList<IntPtr> DeferredPopups => _deferred.Select(d => d.Popup).Distinct().ToList();

        /// <summary>確認用: サブメニューを開いたときと同じく読み込む。</summary>
        internal void LoadDeferredForTest(IntPtr popup) => LoadDeferredFor(popup);

        /// <summary>メニューの項目の表示名とサブメニュー（区切りは「----」）。</summary>
        internal static List<(string Text, IntPtr SubMenu)> ReadItems(IntPtr menu)
        {
            var list = new List<(string, IntPtr)>();
            int count = MenuInterop.GetMenuItemCount(menu);
            for (int pos = 0; pos < count; pos++)
            {
                var mii = NewInfo(MenuInterop.MIIM_FTYPE | MenuInterop.MIIM_SUBMENU);
                if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref mii)) continue;
                list.Add(((mii.fType & MenuInterop.MFT_SEPARATOR) != 0 ? "----" : ReadText(menu, pos), mii.hSubMenu));
            }
            return list;
        }

        /// <summary>サブメニューを開く直前（WM_INITMENUPOPUP）に、そこへ入る拡張を読み込む。</summary>
        private void LoadDeferredFor(IntPtr popup)
        {
            foreach (var d in _deferred)
            {
                if (d.Popup != popup || d.Loaded) continue;
                d.Loaded = true;
                MenuInterop.RemoveMenu(popup, PlaceholderId, 0 /* MF_BYCOMMAND */);
                int before = MenuInterop.GetMenuItemCount(popup);
                if (before > 0) AppendSeparator(popup);
                try
                {
                    LoadDeferred(d, (uint)MenuInterop.GetMenuItemCount(popup));
                }
                catch
                {
                    // 拡張の失敗は無視（項目が無ければ下で知らせる）
                }
                CollapseSeparators(popup);
                if (MenuInterop.GetMenuItemCount(popup) == 0) AppendDisabled(popup, "（項目なし）", PlaceholderId);
                CollectSubMenus(popup, d.SubMenus);
            }
        }

        private void LoadDeferred(DeferredHandler d, uint insertAt)
        {
            var type = Type.GetTypeFromCLSID(d.Clsid, throwOnError: true)!;
            d.Instance = Activator.CreateInstance(type);
            if (d.Instance is IShellExtInit init)
            {
                var classKey = Registry.ClassesRoot.OpenSubKey(d.ClassKey);
                if (classKey is not null) _classKeys.Add(classKey);
                var hkey = classKey?.Handle.DangerousGetHandle() ?? IntPtr.Zero;
                // 背景はフォルダーだけ渡す（エクスプローラーと同じく data object は渡さない）。項目は親フォルダーと選んだ項目
                if (_background)
                {
                    if (init.Initialize(_pidls.Count > 0 ? _pidls[0] : IntPtr.Zero, IntPtr.Zero, hkey) < 0) return;
                }
                else
                {
                    var parent = ParentPidl();
                    if (init.Initialize(parent, SelectionDataObject(), hkey) < 0) return;
                }
            }
            d.Menu = d.Instance as IContextMenu;
            d.Menu2 = d.Instance as IContextMenu2;
            d.Menu3 = d.Instance as IContextMenu3;
            d.Menu?.QueryContextMenu(d.Popup, insertAt, d.IdFirst, d.IdLast, NativeMethods.CMF_NORMAL);
        }

        private IntPtr ParentPidl()
        {
            if (_pidls.Count == 0) return IntPtr.Zero;
            var parent = NativeMethods.ILClone(_pidls[0]);
            if (parent == IntPtr.Zero) return IntPtr.Zero;
            NativeMethods.ILRemoveLastID(parent);
            _pidls.Add(parent); // Dispose で解放
            return parent;
        }

        private IntPtr SelectionDataObject()
        {
            if (_dataObject != IntPtr.Zero || _pidls.Count == 0) return _dataObject;
            IShellItemArray? array = null;
            try
            {
                var items = _pidls.Take(_itemCount).ToArray();
                if (NativeMethods.SHCreateShellItemArrayFromIDLists((uint)items.Length, items, out array) < 0 || array is null) return IntPtr.Zero;
                var bhid = ComIids.BHID_DataObject;
                var iid = ComIids.IDataObject;
                if (array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var p) >= 0) _dataObject = p;
            }
            catch
            {
                // 取れなければ null を渡す
            }
            finally
            {
                NativeMethods.ReleaseCom(array);
            }
            return _dataObject;
        }

        private static void CollectSubMenus(IntPtr menu, HashSet<IntPtr> into)
        {
            int count = MenuInterop.GetMenuItemCount(menu);
            for (int pos = 0; pos < count; pos++)
            {
                var mii = NewInfo(MenuInterop.MIIM_SUBMENU);
                if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref mii) || mii.hSubMenu == IntPtr.Zero) continue;
                if (into.Add(mii.hSubMenu)) CollectSubMenus(mii.hSubMenu, into);
            }
        }

        /// <summary>
        /// 後から読み込んだ拡張あてのメッセージをその拡張だけに回す。回したら true（シェルのメニューには渡さない）。
        /// </summary>
        private bool RouteDeferredMessage(int msg, IntPtr wParam, IntPtr lParam, ref bool handled, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (_deferred.Count == 0) return false;
            DeferredHandler? target = null;
            switch (msg)
            {
                case NativeMethods.WM_INITMENUPOPUP:
                    if (_deferred.Any(d => d.Popup == wParam))
                    {
                        LoadDeferredFor(wParam);
                        return true;
                    }
                    target = _deferred.FirstOrDefault(d => d.SubMenus.Contains(wParam));
                    break;
                case NativeMethods.WM_DRAWITEM:
                case NativeMethods.WM_MEASUREITEM:
                    // DRAWITEMSTRUCT / MEASUREITEMSTRUCT の itemID（CtlType・CtlID の次）
                    uint itemId = (uint)Marshal.ReadInt32(lParam, 8);
                    target = _deferred.FirstOrDefault(d => d.Loaded && itemId >= d.IdFirst && itemId <= d.IdLast);
                    break;
                case NativeMethods.WM_MENUCHAR:
                case NativeMethods.WM_MENUSELECT:
                    target = _deferred.FirstOrDefault(d => d.SubMenus.Contains(lParam));
                    break;
            }
            if (target is null) return false;
            result = ForwardTo(target.Menu3, target.Menu2, msg, wParam, lParam, ref handled);
            return true;
        }

        /// <summary>コマンド ID が後から読み込んだ拡張の物なら実行する。</summary>
        public bool TryInvokeDeferred(uint id, IntPtr hwnd, int x, int y)
        {
            var d = _deferred.FirstOrDefault(h => h.Loaded && id >= h.IdFirst && id <= h.IdLast);
            if (d?.Menu is null) return false;
            InvokeOn(d.Menu, id - d.IdFirst, hwnd, x, y);
            return true;
        }

        private void DisposeDeferred()
        {
            foreach (var d in _deferred)
            {
                d.Menu = null;
                d.Menu2 = null;
                d.Menu3 = null;
                NativeMethods.ReleaseCom(d.Instance);
                d.Instance = null;
            }
            _deferred.Clear();
            if (_dataObject != IntPtr.Zero) Marshal.Release(_dataObject);
            _dataObject = IntPtr.Zero;
            foreach (var k in _classKeys) k.Dispose();
            _classKeys.Clear();
        }
    }
}
