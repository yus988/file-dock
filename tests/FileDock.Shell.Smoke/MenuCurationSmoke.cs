using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileDock.Core.Settings;
using FileDock.Shell.Interop;

namespace FileDock.Shell.Smoke;

/// <summary>
/// 右クリックメニューの整理（DESIGN 4.6.1）の確認。メニューは表示せず、組み立てと並べ替えだけを行う。
/// </summary>
internal static class MenuCurationSmoke
{
    private const uint ShellIdFirst = 0x1000;
    private const uint ShellIdLast = 0x7FFF;

    public static ShellMenuCuration DefaultCuration(List<ShellMenuEntry>? observed = null) => new()
    {
        Classify = e => ContextMenuCurator.Classify(ContextMenuCurator.DefaultRules, e.Text, e.Verb, e.IsDefault),
        GroupOrder = ContextMenuCurator.DefaultGroupOrder,
        Observed = entries => observed?.AddRange(entries),
    };

    /// <summary>整理しても、非表示以外のコマンド ID・サブメニューがちょうど 1 回ずつ残ること。</summary>
    public static void Check(IntPtr hwnd, string temp, Action<string, bool, string> check)
    {
        var f1 = Path.Combine(temp, "c1.txt");
        File.WriteAllText(f1, "c");
        var cases = new (string Name, Func<ShellMenuCuration, ShellContextMenu.MenuSession> Create)[]
        {
            ("file", c => ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1 }, null, false, c)),
            ("folder", c => ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { temp }, null, false, c)),
            ("background", c => ShellContextMenu.MenuSession.CreateForBackground(hwnd, temp, null, false, c)),
        };
        foreach (var (name, create) in cases)
        {
            var observed = new List<ShellMenuEntry>();
            using var s = create(DefaultCuration(observed));
            var detail = VerifyIds(s, out bool ok);
            check($"curation keeps ids ({name})", ok && observed.Count > 0 && s.CuratedItems.Count == observed.Count, detail);
            check($"curation no stray separators ({name})", NoStraySeparators(s.HMenu) && s.CuratedGroups.All(g => NoStraySeparators(g.Menu)), "");
            // 自前のサブメニューの WM_MENUCHAR はシェル拡張に渡さない（拡張が自分のメニューの位置で答えるため）
            bool menuCharIgnored = true;
            foreach (var (_, menu) in s.CuratedGroups)
            {
                for (char ch = 'a'; ch <= 'z'; ch++)
                {
                    bool handled = false;
                    s.HandleMenuMessage(hwnd, NativeMethods.WM_MENUCHAR, new IntPtr(ch | (0x10 << 16)), menu, ref handled);
                    if (handled) menuCharIgnored = false;
                }
            }
            check($"curation own popups ignore WM_MENUCHAR ({name})", menuCharIgnored, $"{s.CuratedGroups.Count} groups");
            uint rootStyle = MenuInterop.GetMenuStyle(s.HMenu);
            check($"curation own popups copy menu style ({name})",
                s.CuratedGroups.All(g => MenuInterop.GetMenuStyle(g.Menu) == rootStyle), $"root=0x{rootStyle:X}");
        }

        // 整理オフ（Rearrange=false）: 並べ替えないが、項目は記録する
        using (var raw = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1 }, null, false, null))
        {
            var observed = new List<ShellMenuEntry>();
            int rawCount = NativeMethods.GetMenuItemCount(raw.HMenu);
            using var off = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1 }, null, false,
                new ShellMenuCuration { Classify = _ => ShellMenuCuration.Hidden, Observed = e => observed.AddRange(e), Rearrange = false });
            check("curation off still observes, keeps menu",
                observed.Count > 0 && NativeMethods.GetMenuItemCount(off.HMenu) == rawCount && off.CuratedGroups.Count == 0,
                $"raw={rawCount} off={NativeMethods.GetMenuItemCount(off.HMenu)}");
        }

        // すべてを 1 つのサブメニューへ / すべて非表示 でも壊れない
        using (var s = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1 }, null, false,
                   new ShellMenuCuration { Classify = _ => "その他" }))
        {
            var detail = VerifyIds(s, out bool ok);
            check("curation all into one submenu", ok && NativeMethods.GetMenuItemCount(s.HMenu) == 1 && s.CuratedGroups.Count == 1, detail);
        }
        using (var s = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1 }, null, false,
                   new ShellMenuCuration { Classify = _ => ShellMenuCuration.Hidden }))
        {
            check("curation all hidden -> empty", NativeMethods.GetMenuItemCount(s.HMenu) == 0 && s.CuratedGroups.Count == 0, "");
        }
        // 拡張メニュー（Shift）は整理しない
        using (var s = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1 }, null, true, DefaultCuration()))
        {
            check("curation skipped when extended", s.CuratedItems.Count == 0 && s.CuratedGroups.Count == 0, "");
        }
    }

    /// <summary>整理前の項目（とそのサブメニューの中身）から期待する ID の多重集合を作り、整理後のメニューと比べる。</summary>
    private static string VerifyIds(ShellContextMenu.MenuSession s, out bool ok)
    {
        var expected = new List<string>();
        foreach (var item in s.CuratedItems)
        {
            if (item.Target == ShellMenuCuration.Hidden) continue;
            if (item.SubMenu != IntPtr.Zero) expected.Add("menu:" + item.SubMenu);
            else if (item.Id >= ShellIdFirst && item.Id <= ShellIdLast) expected.Add("id:" + item.Id);
        }
        var actual = new List<string>();
        Collect(s.HMenu, actual, s.CuratedGroups.Select(g => g.Menu).ToHashSet());
        var e = expected.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var a = actual.OrderBy(x => x, StringComparer.Ordinal).ToList();
        ok = e.SequenceEqual(a);
        return ok ? $"{e.Count} commands/submenus" : $"expected [{string.Join(",", e)}] actual [{string.Join(",", a)}]";
    }

    private static void Collect(IntPtr menu, List<string> into, HashSet<IntPtr> ownGroups)
    {
        int n = NativeMethods.GetMenuItemCount(menu);
        for (int i = 0; i < n; i++)
        {
            var mii = new MENUITEMINFO_RAW { cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>(), fMask = MenuInterop.MIIM_ID | MenuInterop.MIIM_SUBMENU | MenuInterop.MIIM_FTYPE };
            if (!MenuInterop.GetMenuItemInfo(menu, (uint)i, true, ref mii)) continue;
            if ((mii.fType & MenuInterop.MFT_SEPARATOR) != 0) continue;
            if (mii.hSubMenu != IntPtr.Zero)
            {
                if (ownGroups.Contains(mii.hSubMenu)) Collect(mii.hSubMenu, into, ownGroups);
                else into.Add("menu:" + mii.hSubMenu);
            }
            else if (mii.wID >= ShellIdFirst && mii.wID <= ShellIdLast)
            {
                into.Add("id:" + mii.wID);
            }
        }
    }

    private static bool NoStraySeparators(IntPtr menu)
    {
        int n = NativeMethods.GetMenuItemCount(menu);
        bool prev = true;
        for (int i = 0; i < n; i++)
        {
            bool sep = IsSeparator(menu, i);
            if (sep && prev) return false;
            prev = sep;
        }
        return !prev || n == 0;
    }

    private static bool IsSeparator(IntPtr menu, int i)
    {
        var mii = new MENUITEMINFO_RAW { cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>(), fMask = MenuInterop.MIIM_FTYPE };
        return MenuInterop.GetMenuItemInfo(menu, (uint)i, true, ref mii) && (mii.fType & MenuInterop.MFT_SEPARATOR) != 0;
    }

    /// <summary>
    /// --dump-menus [フォルダ]: フォルダ・.txt・画像・背景の実際のメニューを既定の規則で整理し、構造を出力する（表示はしない）。
    /// </summary>
    public static int Dump(IntPtr hwnd, string folder)
    {
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        var dirs = Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
        // 拡張子は指定の順に優先する（先頭の階層 → 配下。.git・.claude・bin・obj は除く）
        var nested = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => !new[] { @"\.git\", @"\.claude\", @"\bin\", @"\obj\" }.Any(x => f.Contains(x, StringComparison.OrdinalIgnoreCase)))
                .ToList()
            : [];
        string? Pick(params string[] exts)
        {
            foreach (var ext in exts)
            {
                var hit = files.Concat(nested).FirstOrDefault(f => Path.GetExtension(f).Equals(ext, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            return null;
        }
        var targets = new List<(string Name, Func<ShellMenuCuration?, ShellContextMenu.MenuSession> Create)>();
        var dir = dirs.FirstOrDefault(d => !Path.GetFileName(d).StartsWith('.')) ?? dirs.FirstOrDefault();
        if (dir != null) targets.Add(($"folder {dir}", c => ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { dir }, null, false, c)));
        var txt = Pick(".txt", ".md");
        if (txt != null) targets.Add(($"text {txt}", c => ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { txt }, null, false, c)));
        var img = Pick(".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico");
        if (img != null) targets.Add(($"image {img}", c => ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { img }, null, false, c)));
        targets.Add(($"background {folder}", c => ShellContextMenu.MenuSession.CreateForBackground(hwnd, folder, null, false, c)));

        var sb = new StringBuilder();
        foreach (var (name, create) in targets)
        {
            sb.AppendLine($"=== {name}");
            using (var raw = create(null))
                sb.AppendLine($"  (整理前: 最上位 {CountItems(raw.HMenu)} 項目)");
            var observed = new List<ShellMenuEntry>();
            using var s = create(DefaultCuration(observed));
            foreach (var item in s.CuratedItems)
                sb.AppendLine($"    [{item.Target}] {Describe(item.Entry)}");
            sb.AppendLine($"  整理後: 最上位 {CountItems(s.HMenu)} 項目");
            DumpMenu(s.HMenu, sb, "  ", s.CuratedGroups.Select(g => g.Menu).ToHashSet());
        }
        Console.OutputEncoding = Encoding.UTF8;
        Console.Out.Write(sb.ToString());
        return 0;
    }

    private static string Describe(ShellMenuEntry e) =>
        $"\"{e.Text}\" verb={(e.Verb.Length == 0 ? "-" : e.Verb)}{(e.HasSubmenu ? " ▸" : "")}{(e.IsDefault ? " (既定)" : "")}";

    private static int CountItems(IntPtr menu)
    {
        int n = NativeMethods.GetMenuItemCount(menu), c = 0;
        for (int i = 0; i < n; i++) if (!IsSeparator(menu, i)) c++;
        return c;
    }

    private static void DumpMenu(IntPtr menu, StringBuilder sb, string indent, HashSet<IntPtr> own)
    {
        int n = NativeMethods.GetMenuItemCount(menu);
        for (int i = 0; i < n; i++)
        {
            var mii = new MENUITEMINFO_RAW { cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>(), fMask = MenuInterop.MIIM_ID | MenuInterop.MIIM_SUBMENU | MenuInterop.MIIM_FTYPE };
            if (!MenuInterop.GetMenuItemInfo(menu, (uint)i, true, ref mii)) continue;
            if ((mii.fType & MenuInterop.MFT_SEPARATOR) != 0)
            {
                sb.AppendLine(indent + "----");
                continue;
            }
            var text = ReadText(menu, i);
            if ((mii.fType & MenuInterop.MFT_OWNERDRAW) != 0) text += " (owner-draw)";
            sb.AppendLine($"{indent}{text}{(mii.hSubMenu != IntPtr.Zero ? " ▸" : "")}");
            if (mii.hSubMenu != IntPtr.Zero && own.Contains(mii.hSubMenu)) DumpMenu(mii.hSubMenu, sb, indent + "    ", own);
        }
    }

    private static string ReadText(IntPtr menu, int pos)
    {
        var q = new MENUITEMINFO_RAW { cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>(), fMask = MenuInterop.MIIM_STRING };
        if (!MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref q) || q.cch == 0) return "";
        uint cch = q.cch + 1;
        var buf = Marshal.AllocHGlobal((int)cch * 2);
        try
        {
            q = new MENUITEMINFO_RAW { cbSize = Marshal.SizeOf<MENUITEMINFO_RAW>(), fMask = MenuInterop.MIIM_STRING, dwTypeData = buf, cch = cch };
            return MenuInterop.GetMenuItemInfo(menu, (uint)pos, true, ref q) ? Marshal.PtrToStringUni(buf) ?? "" : "";
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
