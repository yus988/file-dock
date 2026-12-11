using System.Runtime.InteropServices;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellContextMenu
{
    // 開いたときに入れる IExplorerCommand の項目のコマンド ID
    private const uint LazyCommandIdFirst = 0xD000;
    private const uint LazyCommandIdLast = 0xDFFF;

    private const uint ECF_HASSUBCOMMANDS = 0x1;
    private const uint ECF_ISSEPARATOR = 0x8;
    private const uint ECS_DISABLED = 0x1;
    private const uint ECS_HIDDEN = 0x2;
    private const uint CLSCTX_SERVER = 0x1 /* INPROC_SERVER */ | 0x4 /* LOCAL_SERVER */;

    /// <summary>
    /// 独自項目だけのメニュー（DESIGN 4.6.3）。シェルのメニュー（拡張を含む）は、LazyShellGroup のサブメニューを最初に開いたときに
    /// 組み立てて整理し、そのサブメニューへ移す。IExplorerCommand の項目は LazyCommands のサブメニューを開いたときに作る。
    /// </summary>
    internal sealed partial class MenuSession
    {
        private readonly Dictionary<IntPtr, string> _lazyShellPopups = new();
        private readonly Dictionary<IntPtr, IReadOnlyList<Guid>> _lazyCommandPopups = new();
        // 名前で取られたサブメニュー（「残り全部」には入れない）
        private readonly HashSet<string> _lazyClaims = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(uint Id, IExplorerCommand Command)> _commands = new();
        private readonly List<IntPtr> _commandPidls = new();
        private IShellItemArray? _commandItems;
        private IReadOnlyList<string>? _lazyPaths;
        private ShellMenuCuration? _lazyCuration;
        private IntPtr _lazyHwnd;
        private IntPtr _shellRoot;
        private bool _shellBuilt;
        private bool _optimizeForInvoke;

        public static MenuSession CreateLazy(IntPtr hwnd, IReadOnlyList<string> paths, bool background, IReadOnlyList<ShellMenuItem> items,
            ShellMenuCuration? curation)
        {
            var s = new MenuSession
            {
                _lazyHwnd = hwnd,
                _lazyPaths = paths,
                _lazyCuration = curation,
                _background = background,
                _dpi = hwnd != IntPtr.Zero ? NativeMethods.GetDpiForWindow(hwnd) : 0,
            };
            s.Directory = background ? paths[0] : SafeParent(paths[0]);
            s.HMenu = NativeMethods.CreatePopupMenu();
            if (s.HMenu == IntPtr.Zero) return s;
            uint nextId = ExtraIdFirst;
            s.AddExtraItems(s.HMenu, items, ref nextId);
            foreach (var g in s._lazyShellPopups.Values)
                if (g != ShellMenuItem.RestOfShellMenu) s._lazyClaims.Add(g);
            return s;
        }

        /// <summary>
        /// シェルのメニューを組み立てるだけ（出さない・整理しない）。ShellContextMenu.WarmUp から別の STA スレッドで呼ぶ。
        /// 読み込まない・後から読み込む拡張は、メニューを出すときと同じく作らせない。
        /// </summary>
        internal static int WarmUp(string path, bool background, ShellMenuCuration? curation)
        {
            using var s = new MenuSession { _background = background };
            if (background)
            {
                s._handlerKeys = ["Directory\\Background"];
                s.BindBackground(IntPtr.Zero, path);
            }
            else
            {
                if (curation?.HandlerRules.Count > 0) s._handlerKeys = HandlerKeysFor(path);
                s.BindItems(IntPtr.Zero, [path]);
            }
            if (s.ContextMenu is null) return -1;
            s.HMenu = NativeMethods.CreatePopupMenu();
            if (s.HMenu == IntPtr.Zero) return -1;
            using (s.BlockRuledHandlers(curation, extended: false))
                s.ContextMenu.QueryContextMenu(s.HMenu, 0, ShellIdFirst, ShellIdLast, NativeMethods.CMF_NORMAL | NativeMethods.CMF_CANRENAME);
            return NativeMethods.GetMenuItemCount(s.HMenu);
        }

        /// <summary>確認用: サブメニューを開いたときと同じく中身を入れる。</summary>
        internal bool FillLazyPopupForTest(IntPtr popup) => FillLazyPopup(popup);

        /// <summary>開こうとしているサブメニューが、開いたときに中身を入れる物なら入れる。入れたら true。</summary>
        private bool FillLazyPopup(IntPtr popup)
        {
            if (_lazyShellPopups.Remove(popup, out var group))
            {
                FillShellGroup(popup, group);
                return true;
            }
            if (_lazyCommandPopups.Remove(popup, out var clsids))
            {
                FillCommands(popup, clsids);
                return true;
            }
            return false;
        }

        private void FillShellGroup(IntPtr target, string group)
        {
            MenuInterop.RemoveMenu(target, PlaceholderId, 0 /* MF_BYCOMMAND */);
            try
            {
                EnsureShellMenu();
                if (_shellRoot != IntPtr.Zero)
                {
                    var style = MenuInterop.GetMenuStyle(_shellRoot);
                    if (style != 0) MenuInterop.SetMenuStyle(target, style);
                    if (group == ShellMenuItem.RestOfShellMenu) MoveRest(target);
                    else MoveGroup(group, target);
                }
            }
            catch
            {
                // シェル拡張の失敗は無視（入った項目だけ出す）
            }
            CollapseSeparators(target);
            if (MenuInterop.GetMenuItemCount(target) == 0) AppendDisabled(target, "（項目なし）", PlaceholderId);
        }

        /// <summary>シェルのメニューを（1 回だけ）別のメニューへ組み立てて整理する。</summary>
        private void EnsureShellMenu()
        {
            if (_shellBuilt || _lazyPaths is null) return;
            _shellBuilt = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (_background)
            {
                _handlerKeys = ["Directory\\Background"];
                BindBackground(_lazyHwnd, _lazyPaths[0]);
            }
            else
            {
                if (_lazyCuration?.HandlerRules.Count > 0) _handlerKeys = HandlerKeysFor(_lazyPaths[0]);
                BindItems(_lazyHwnd, _lazyPaths);
            }
            if (ContextMenu is null) return;
            var root = NativeMethods.CreatePopupMenu();
            if (root == IntPtr.Zero) return;
            _shellRoot = root;
            _detachedMenus.Add(root); // 移さずに残った項目ごと Dispose で破棄
            // 整理（Curate・AttachDeferredHandlers）は HMenu を相手にするので、組み立ての間だけ差し替える
            var menu = HMenu;
            HMenu = root;
            try
            {
                using (BlockRuledHandlers(_lazyCuration, extended: false))
                    ContextMenu.QueryContextMenu(root, 0, ShellIdFirst, ShellIdLast, NativeMethods.CMF_NORMAL | NativeMethods.CMF_CANRENAME);
                if (_lazyCuration is { } curation)
                {
                    Curate(0, curation);
                    if (curation.Rearrange) AttachDeferredHandlers(curation);
                }
            }
            finally
            {
                HMenu = menu;
            }
            Timings.Add(("シェルの項目（開いたとき）", sw.Elapsed.TotalMilliseconds));
        }

        /// <summary>整理したシェルのメニューのサブメニュー group の中身を target へ移す。</summary>
        private void MoveGroup(string group, IntPtr target)
        {
            var popup = CuratedGroups.FirstOrDefault(g => g.Name.Equals(group, StringComparison.OrdinalIgnoreCase)).Menu;
            if (popup != IntPtr.Zero)
            {
                while (MenuInterop.GetMenuItemCount(popup) > 0) MoveItem(popup, 0, target);
                int pos = FindPosition(_shellRoot, 0, popup);
                if (pos >= 0) MenuInterop.RemoveMenu(_shellRoot, (uint)pos, MenuInterop.MF_BYPOSITION);
                MenuInterop.DestroyMenu(popup);
                _ownPopups.Remove(popup);
                return;
            }
            // 中身がサブメニュー 1 つだけのグループは包まずに最上位に置かれている（Curate）。その項目を移す
            foreach (var item in CuratedItems.Where(i => i.Target.Equals(group, StringComparison.OrdinalIgnoreCase)))
            {
                int pos = FindPosition(_shellRoot, item.Id, item.SubMenu);
                if (pos >= 0) MoveItem(_shellRoot, pos, target);
            }
        }

        /// <summary>
        /// 名前で取られたサブメニュー（とその項目）・FileDock が出している項目（RestExcludedVerbs・既定の項目・RestExcludedGroups）
        /// 以外を target へ移す。RestFlattenedGroup（「その他」）はサブメニューにせず中身を並べる。
        /// </summary>
        private void MoveRest(IntPtr target)
        {
            var curation = _lazyCuration;
            int pos = 0;
            while (pos < MenuInterop.GetMenuItemCount(_shellRoot))
            {
                var mii = NewInfo(MenuInterop.MIIM_ID | MenuInterop.MIIM_SUBMENU | MenuInterop.MIIM_FTYPE);
                if (!MenuInterop.GetMenuItemInfo(_shellRoot, (uint)pos, true, ref mii))
                {
                    pos++;
                    continue;
                }
                var group = mii.hSubMenu != IntPtr.Zero ? CuratedGroups.FirstOrDefault(g => g.Menu == mii.hSubMenu).Name : null;
                if (IsClaimed(mii.wID, mii.hSubMenu) || IsExcludedFromRest(curation, mii.wID, mii.hSubMenu, group))
                {
                    pos++;
                    continue;
                }
                if (group is not null && curation?.RestFlattenedGroup is { } flat && group.Equals(flat, StringComparison.OrdinalIgnoreCase))
                {
                    AppendSeparator(target);
                    int child = 0;
                    while (child < MenuInterop.GetMenuItemCount(mii.hSubMenu))
                    {
                        var c = NewInfo(MenuInterop.MIIM_ID | MenuInterop.MIIM_SUBMENU);
                        if (MenuInterop.GetMenuItemInfo(mii.hSubMenu, (uint)child, true, ref c) && IsFileDockVerb(curation, c.wID, c.hSubMenu)) child++;
                        else MoveItem(mii.hSubMenu, child, target);
                    }
                    AppendSeparator(target);
                    pos++;
                    continue;
                }
                MoveItem(_shellRoot, pos, target);
            }
        }

        private bool IsExcludedFromRest(ShellMenuCuration? curation, uint id, IntPtr subMenu, string? group)
        {
            if (curation is null) return false;
            if (group is not null) return curation.RestExcludedGroups.Contains(group, StringComparer.OrdinalIgnoreCase);
            return FindCurated(id, subMenu) is { } item && item.Target.Equals(ShellMenuCuration.Top, StringComparison.OrdinalIgnoreCase)
                && IsFileDockVerb(curation, item);
        }

        /// <summary>FileDock の項目で出している物（RestExcludedVerbs の動詞・既定の項目）か。</summary>
        private bool IsFileDockVerb(ShellMenuCuration curation, uint id, IntPtr subMenu)
            => FindCurated(id, subMenu) is { } item && IsFileDockVerb(curation, item);

        private static bool IsFileDockVerb(ShellMenuCuration curation, CuratedItem item)
            => item.Entry.IsDefault || curation.RestExcludedVerbs.Contains(item.Entry.Verb, StringComparer.OrdinalIgnoreCase);

        private CuratedItem? FindCurated(uint id, IntPtr subMenu)
            => CuratedItems.FirstOrDefault(i => subMenu != IntPtr.Zero ? i.SubMenu == subMenu : i.Id == id && i.SubMenu == IntPtr.Zero);

        private bool IsClaimed(uint id, IntPtr subMenu)
        {
            if (_lazyClaims.Count == 0) return false;
            if (subMenu != IntPtr.Zero && CuratedGroups.Any(g => g.Menu == subMenu && _lazyClaims.Contains(g.Name))) return true;
            return CuratedItems.Any(i => _lazyClaims.Contains(i.Target) && (subMenu != IntPtr.Zero ? i.SubMenu == subMenu : i.Id == id));
        }

        private static int FindPosition(IntPtr menu, uint id, IntPtr subMenu)
        {
            int count = MenuInterop.GetMenuItemCount(menu);
            for (int pos = 0; pos < count; pos++)
            {
                var mii = NewInfo(MenuInterop.MIIM_ID | MenuInterop.MIIM_SUBMENU);
                if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref mii)) continue;
                if (subMenu != IntPtr.Zero ? mii.hSubMenu == subMenu : mii.wID == id && mii.hSubMenu == IntPtr.Zero) return pos;
            }
            return -1;
        }

        /// <summary>項目を外して target の末尾へ（ID・データ・ビットマップ・サブメニューを保つ）。</summary>
        private void MoveItem(IntPtr menu, int pos, IntPtr target)
        {
            var c = CaptureItem(menu, pos);
            MenuInterop.RemoveMenu(menu, (uint)pos, MenuInterop.MF_BYPOSITION);
            if (c is null) return;
            if (c.IsSeparator) AppendSeparator(target);
            else Append(target, c);
        }

        private void FillCommands(IntPtr target, IReadOnlyList<Guid> clsids)
        {
            MenuInterop.RemoveMenu(target, PlaceholderId, 0 /* MF_BYCOMMAND */);
            var items = CommandItems();
            foreach (var clsid in clsids)
            {
                var id = LazyCommandIdFirst + (uint)_commands.Count;
                if (id > LazyCommandIdLast || CreateCommand(clsid) is not { } command) continue;
                try
                {
                    // サブコマンドを持つ物・区切りは扱わない
                    if (command.GetFlags(out var flags) >= 0 && (flags & (ECF_HASSUBCOMMANDS | ECF_ISSEPARATOR)) != 0)
                    {
                        NativeMethods.ReleaseCom(command);
                        continue;
                    }
                    uint state = 0;
                    if (command.GetState(items, false, out var s) >= 0) state = s;
                    var title = command.GetTitle(items, out var p) >= 0 && p != IntPtr.Zero ? Marshal.PtrToStringUni(p) : null;
                    if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
                    if ((state & ECS_HIDDEN) != 0 || string.IsNullOrWhiteSpace(title))
                    {
                        NativeMethods.ReleaseCom(command);
                        continue;
                    }
                    AppendCommand(target, title, id, enabled: (state & ECS_DISABLED) == 0);
                    _commands.Add((id, command));
                }
                catch
                {
                    NativeMethods.ReleaseCom(command);
                }
            }
            if (MenuInterop.GetMenuItemCount(target) == 0) AppendDisabled(target, "（項目なし）", PlaceholderId);
        }

        private static void AppendCommand(IntPtr menu, string text, uint id, bool enabled)
        {
            var label = Marshal.StringToHGlobalUni(text);
            try
            {
                var mii = NewInfo(MenuInterop.MIIM_STRING | MenuInterop.MIIM_ID | MenuInterop.MIIM_STATE | MenuInterop.MIIM_FTYPE);
                mii.dwTypeData = label;
                mii.cch = (uint)text.Length;
                mii.wID = id;
                mii.fState = enabled ? 0 : NativeMethods.MFS_DISABLED;
                MenuInterop.InsertMenuItem(menu, (uint)MenuInterop.GetMenuItemCount(menu), true, ref mii);
            }
            finally
            {
                Marshal.FreeHGlobal(label);
            }
        }

        private IShellItemArray? CommandItems()
        {
            if (_commandItems is not null || _lazyPaths is null) return _commandItems;
            foreach (var path in _lazyPaths)
            {
                var pidl = NativeMethods.ParsePidl(path);
                if (pidl != IntPtr.Zero) _commandPidls.Add(pidl);
            }
            if (_commandPidls.Count > 0
                && NativeMethods.SHCreateShellItemArrayFromIDLists((uint)_commandPidls.Count, _commandPidls.ToArray(), out var array) >= 0)
                _commandItems = array;
            return _commandItems;
        }

        private static IExplorerCommand? CreateCommand(Guid clsid)
        {
            var iid = ComIids.IExplorerCommand;
            try
            {
                if (NativeMethods.CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_SERVER, ref iid, out var p) < 0 || p == IntPtr.Zero) return null;
                try
                {
                    return Marshal.GetObjectForIUnknown(p) as IExplorerCommand;
                }
                finally
                {
                    Marshal.Release(p);
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>コマンド ID が開いたときに入れた IExplorerCommand の物なら実行する。</summary>
        public bool TryInvokeLazyCommand(uint id)
        {
            var command = _commands.FirstOrDefault(c => c.Id == id).Command;
            if (command is null) return false;
            try
            {
                command.Invoke(_commandItems, IntPtr.Zero);
            }
            catch
            {
                // 拡張の例外では落とさない
            }
            return true;
        }

        /// <summary>
        /// サブメニューから選んだときと同じ順（GetState → GetTitle → Invoke）で実行する。Dropbox の「リンクをコピー」は、
        /// GetState を聞かずに Invoke するとリンクをコピーしなかった（2026-12-11 ユーザー報告。サブメニューからは動いた）。
        /// </summary>
        public static bool InvokeExplorerCommand(Guid clsid, IReadOnlyList<string> paths, out string? failure)
        {
            var pidls = paths.Select(NativeMethods.ParsePidl).Where(p => p != IntPtr.Zero).ToArray();
            IShellItemArray? array = null;
            IExplorerCommand? command = null;
            try
            {
                if (pidls.Length == 0 || NativeMethods.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out array) < 0)
                {
                    failure = "項目の配列を作れない";
                    return false;
                }
                command = CreateCommand(clsid);
                if (command is null)
                {
                    failure = "コマンドを作れない（CoCreateInstance の失敗）";
                    return false;
                }
                var hrState = command.GetState(array, false, out var state);
                var hrTitle = command.GetTitle(array, out var p);
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
                if (hrState >= 0 && (state & (ECS_HIDDEN | ECS_DISABLED)) != 0)
                {
                    failure = $"コマンドが使えない状態（GetState=0x{state:X}）";
                    return false;
                }
                var hr = command.Invoke(array, IntPtr.Zero);
                failure = hr >= 0 ? null : $"Invoke=0x{hr:X8}（GetState=0x{hrState:X8}/{state:X}, GetTitle=0x{hrTitle:X8}）";
                return hr >= 0;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                return false;
            }
            finally
            {
                NativeMethods.ReleaseCom(command);
                NativeMethods.ReleaseCom(array);
                foreach (var p in pidls) NativeMethods.ILFree(p);
            }
        }

        private void DisposeLazy()
        {
            foreach (var (_, command) in _commands) NativeMethods.ReleaseCom(command);
            _commands.Clear();
            NativeMethods.ReleaseCom(_commandItems);
            _commandItems = null;
            foreach (var p in _commandPidls) NativeMethods.ILFree(p);
            _commandPidls.Clear();
            _lazyShellPopups.Clear();
            _lazyCommandPopups.Clear();
            _shellRoot = IntPtr.Zero;
        }
    }
}
