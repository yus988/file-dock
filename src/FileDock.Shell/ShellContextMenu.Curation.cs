using System.Runtime.InteropServices;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellContextMenu
{
    internal sealed partial class MenuSession
    {
        private readonly List<IntPtr> _ownPopups = new();
        private readonly List<IntPtr> _detachedMenus = new();

        /// <summary>整理した最上位の項目と行き先（シェルの順）。スモークテストの検証用。</summary>
        internal List<CuratedItem> CuratedItems { get; } = new();

        /// <summary>整理で作ったサブメニュー（名前とハンドル）。</summary>
        internal List<(string Name, IntPtr Menu)> CuratedGroups { get; } = new();

        internal sealed record CuratedItem(ShellMenuEntry Entry, uint Id, IntPtr SubMenu, string Target);

        private sealed class CapturedItem
        {
            public MENUITEMINFO_RAW Info;
            public string Text = "";
            public bool IsSeparator;
            public bool IsBitmap;
            public ShellMenuEntry? Entry;
            public string Target = ShellMenuCuration.Top;
        }

        private bool IsOwnPopup(IntPtr menu) => menu != IntPtr.Zero && _ownPopups.Contains(menu);

        /// <summary>
        /// HMenu の start 以降（シェルが入れた最上位の項目）を振り分け直す。項目は RemoveMenu で外し
        /// （サブメニューのハンドルは壊さない）、ID・種類・状態・データ・ビットマップ・サブメニューを保ったまま入れ直す。
        /// </summary>
        private void Curate(int start, ShellMenuCuration curation)
        {
            int count = MenuInterop.GetMenuItemCount(HMenu);
            if (count <= start) return;

            var items = new List<CapturedItem>(count - start);
            for (int pos = start; pos < count; pos++)
            {
                var c = CaptureItem(HMenu, pos);
                if (c is null) return; // 読めない項目があれば並べ替えない（何も失わないことを優先）
                items.Add(c);
            }

            var entries = items.Where(i => i.Entry != null).Select(i => i.Entry!).ToList();
            try
            {
                curation.Observed?.Invoke(entries);
            }
            catch
            {
                // 記録の失敗でメニューは止めない
            }
            if (!curation.Rearrange) return;

            foreach (var item in items)
            {
                if (item.Entry is null) continue;
                string? target;
                try
                {
                    target = curation.Classify(item.Entry);
                }
                catch
                {
                    target = null;
                }
                item.Target = string.IsNullOrWhiteSpace(target) ? ShellMenuCuration.Top : target.Trim();
                CuratedItems.Add(new CuratedItem(item.Entry, item.Info.wID, item.Info.hSubMenu, item.Target));
            }

            // 行き先ごとの並び（シェルの区切りは、同じ行き先の項目の間に挟まっていたときだけ残す）
            var top = new List<CapturedItem?>();
            var groups = new List<(string Name, List<CapturedItem?> Items)>();
            var pendingSeparator = new HashSet<List<CapturedItem?>>();
            var allLists = new List<List<CapturedItem?>> { top };
            foreach (var item in items)
            {
                if (item.IsSeparator)
                {
                    foreach (var l in allLists) pendingSeparator.Add(l);
                    continue;
                }
                if (item.Target.Equals(ShellMenuCuration.Hidden, StringComparison.OrdinalIgnoreCase)) continue;

                List<CapturedItem?> list;
                if (item.Target.Equals(ShellMenuCuration.Top, StringComparison.OrdinalIgnoreCase))
                {
                    list = top;
                }
                else
                {
                    var g = groups.FindIndex(x => x.Name.Equals(item.Target, StringComparison.OrdinalIgnoreCase));
                    if (g < 0)
                    {
                        groups.Add((item.Target, new List<CapturedItem?>()));
                        g = groups.Count - 1;
                        allLists.Add(groups[g].Items);
                    }
                    list = groups[g].Items;
                }
                if (pendingSeparator.Remove(list) && list.Count > 0) list.Add(null);
                list.Add(item);
            }

            var orderedGroups = groups
                .OrderBy(g =>
                {
                    int i = IndexOfIgnoreCase(curation.GroupOrder, g.Name);
                    return i < 0 ? int.MaxValue : i;
                })
                .ThenBy(g => groups.IndexOf(g))
                .ToList();

            for (int pos = count - 1; pos >= start; pos--)
                MenuInterop.RemoveMenu(HMenu, (uint)pos, MenuInterop.MF_BYPOSITION);

            foreach (var item in items)
            {
                if (!item.IsSeparator && item.Target.Equals(ShellMenuCuration.Hidden, StringComparison.OrdinalIgnoreCase)
                    && item.Info.hSubMenu != IntPtr.Zero)
                    _detachedMenus.Add(item.Info.hSubMenu);
            }

            // 自前のサブメニューにも元のメニューのスタイル（MNS_CHECKORBMP: チェックとアイコンの列を共有）を写す
            uint rootStyle = MenuInterop.GetMenuStyle(HMenu);

            if (start > 0) AppendSeparator(HMenu);
            foreach (var item in top) Append(HMenu, item);
            AppendSeparator(HMenu);
            foreach (var (name, list) in orderedGroups)
            {
                // 中身がサブメニュー 1 つだけ（例: Git ▸ TortoiseGit ▸）なら包まずにそのまま置く
                if (list.Count == 1 && list[0] is { } only && only.Info.hSubMenu != IntPtr.Zero)
                {
                    Append(HMenu, only);
                    continue;
                }
                var popup = MenuInterop.CreatePopupMenu();
                if (popup == IntPtr.Zero)
                {
                    // 作れなければ項目を最上位にそのまま並べる（失わない）
                    foreach (var item in list) Append(HMenu, item);
                    continue;
                }
                _ownPopups.Add(popup);
                if (rootStyle != 0) MenuInterop.SetMenuStyle(popup, rootStyle);
                foreach (var item in list) Append(popup, item);
                CollapseSeparators(popup);
                if (MenuInterop.GetMenuItemCount(popup) == 0)
                {
                    MenuInterop.DestroyMenu(popup);
                    _ownPopups.Remove(popup);
                    continue;
                }
                AppendSubmenu(HMenu, name, popup);
                CuratedGroups.Add((name, popup));
            }
            CollapseSeparators(HMenu);
        }

        private static int IndexOfIgnoreCase(IReadOnlyList<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private CapturedItem? CaptureItem(IntPtr menu, int pos)
        {
            var mii = NewInfo(MenuInterop.MIIM_FTYPE | MenuInterop.MIIM_ID | MenuInterop.MIIM_STATE | MenuInterop.MIIM_SUBMENU
                              | MenuInterop.MIIM_CHECKMARKS | MenuInterop.MIIM_DATA | MenuInterop.MIIM_BITMAP);
            if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref mii)) return null;

            var c = new CapturedItem { Info = mii };
            if ((mii.fType & MenuInterop.MFT_SEPARATOR) != 0)
            {
                c.IsSeparator = true;
                return c;
            }
            if ((mii.fType & MenuInterop.MFT_BITMAP) != 0)
            {
                // 旧式のビットマップ項目: dwTypeData がビットマップのハンドル（MIIM_TYPE で読み書きする）
                var t = NewInfo(0x10 /* MIIM_TYPE */);
                if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref t)) return null;
                c.Info.dwTypeData = t.dwTypeData;
                c.IsBitmap = true;
            }
            else
            {
                c.Text = ReadText(menu, pos);
            }

            string verb = "";
            if (mii.wID >= ShellIdFirst && mii.wID <= ShellIdLast)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                verb = GetVerb(mii.wID - ShellIdFirst);
                _verbMs += sw.Elapsed.TotalMilliseconds;
            }
            c.Entry = new ShellMenuEntry(verb, c.Text, mii.hSubMenu != IntPtr.Zero, (mii.fState & MenuInterop.MFS_DEFAULT) != 0);
            return c;
        }

        private static string ReadText(IntPtr menu, int pos)
        {
            var q = NewInfo(MenuInterop.MIIM_STRING);
            if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref q) || q.cch == 0) return "";
            uint cch = q.cch + 1;
            var buffer = Marshal.AllocHGlobal((int)cch * 2);
            try
            {
                q = NewInfo(MenuInterop.MIIM_STRING);
                q.dwTypeData = buffer;
                q.cch = cch;
                if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref q)) return "";
                return Marshal.PtrToStringUni(buffer, (int)Math.Min(q.cch, cch - 1)) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static MENUITEMINFO_RAW NewInfo(uint mask) => new()
        {
            cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>(),
            fMask = mask,
        };

        /// <summary>null は区切り。入れられなかった項目のサブメニューは _detachedMenus に入れて後で破棄する。</summary>
        private void Append(IntPtr menu, CapturedItem? item)
        {
            if (item is null)
            {
                AppendSeparator(menu);
                return;
            }
            var mii = item.Info;
            mii.cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>();
            IntPtr text = IntPtr.Zero;
            try
            {
                if (item.IsBitmap)
                {
                    // MIIM_TYPE は MIIM_FTYPE / MIIM_STRING / MIIM_BITMAP と併用できない（ERROR_INVALID_PARAMETER）
                    mii.fMask = (mii.fMask & ~(MenuInterop.MIIM_FTYPE | MenuInterop.MIIM_STRING | MenuInterop.MIIM_BITMAP)) | MenuInterop.MIIM_TYPE;
                }
                else if (item.Text.Length > 0)
                {
                    text = Marshal.StringToHGlobalUni(item.Text);
                    mii.fMask |= MenuInterop.MIIM_STRING;
                    mii.dwTypeData = text;
                    mii.cch = (uint)item.Text.Length;
                }
                else
                {
                    mii.dwTypeData = IntPtr.Zero;
                    mii.cch = 0;
                }
                uint at = (uint)MenuInterop.GetMenuItemCount(menu);
                if (MenuInterop.InsertMenuItem(menu, at, true, ref mii)) return;
                // 入らなければ最小限の情報で入れ直す（コマンドを失わない）
                var minimal = mii;
                minimal.fMask &= MenuInterop.MIIM_ID | MenuInterop.MIIM_STATE | MenuInterop.MIIM_SUBMENU | MenuInterop.MIIM_STRING | MenuInterop.MIIM_TYPE;
                if (MenuInterop.InsertMenuItem(menu, at, true, ref minimal)) return;
                if (item.Info.hSubMenu != IntPtr.Zero) _detachedMenus.Add(item.Info.hSubMenu);
            }
            finally
            {
                if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
            }
        }

        private static void AppendSeparator(IntPtr menu)
        {
            var mii = NewInfo(MenuInterop.MIIM_FTYPE);
            mii.fType = MenuInterop.MFT_SEPARATOR;
            MenuInterop.InsertMenuItem(menu, (uint)MenuInterop.GetMenuItemCount(menu), true, ref mii);
        }

        private static void AppendSubmenu(IntPtr menu, string name, IntPtr popup)
        {
            var label = name.Replace("&", "&&");
            var text = Marshal.StringToHGlobalUni(label);
            try
            {
                var mii = NewInfo(MenuInterop.MIIM_STRING | MenuInterop.MIIM_SUBMENU | MenuInterop.MIIM_FTYPE);
                mii.dwTypeData = text;
                mii.cch = (uint)label.Length;
                mii.hSubMenu = popup;
                MenuInterop.InsertMenuItem(menu, (uint)MenuInterop.GetMenuItemCount(menu), true, ref mii);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        /// <summary>区切り線の連続・先頭・末尾を詰める。</summary>
        internal static void CollapseSeparators(IntPtr menu)
        {
            int count = MenuInterop.GetMenuItemCount(menu);
            bool previousWasSeparator = true; // 先頭の区切りも消す
            for (int i = 0; i < count;)
            {
                bool sep = IsSeparator(menu, i);
                if (sep && previousWasSeparator)
                {
                    MenuInterop.RemoveMenu(menu, (uint)i, MenuInterop.MF_BYPOSITION);
                    count--;
                    continue;
                }
                previousWasSeparator = sep;
                i++;
            }
            while (count > 0 && IsSeparator(menu, count - 1))
            {
                MenuInterop.RemoveMenu(menu, (uint)(count - 1), MenuInterop.MF_BYPOSITION);
                count--;
            }
        }

        private static bool IsSeparator(IntPtr menu, int pos)
        {
            var mii = NewInfo(MenuInterop.MIIM_FTYPE);
            return MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref mii) && (mii.fType & MenuInterop.MFT_SEPARATOR) != 0;
        }

        private void DestroyDetachedMenus()
        {
            foreach (var m in _detachedMenus)
                if (MenuInterop.IsMenu(m)) MenuInterop.DestroyMenu(m);
            _detachedMenus.Clear();
            _ownPopups.Clear();
        }
    }
}
