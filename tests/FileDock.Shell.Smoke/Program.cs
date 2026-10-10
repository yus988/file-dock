using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.Shell;
using FileDock.Shell.Interop;

namespace FileDock.Shell.Smoke;

/// <summary>
/// FileDock.Shell の実機スモークテスト。UI を出さず、クリップボードとユーザーのファイルに触れない
/// （ファイル操作は一時フォルダ内だけ。Delete はシェルの確認ダイアログが出うるので呼ばない）。
/// </summary>
internal static class Program
{
    private static int _failures;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--dump-menus") return DumpMenus(args.Length > 1 ? args[1] : Environment.CurrentDirectory);
        var temp = Path.Combine(Path.GetTempPath(), "FileDock.Shell.Smoke." + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        Window? owner = null;
        try
        {
            owner = new Window { ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Width = 1, Height = 1 };
            var hwnd = new WindowInteropHelper(owner).EnsureHandle();

            var lnk = CreateShortcut(Path.Combine(temp, "link to folder.lnk"), temp);
            Icons(temp, lnk);
            TypeNames();
            Locations();
            Shortcut(lnk, temp);
            Thumbnails(temp);
            FileOps(owner, temp);
            ContextMenuBuild(hwnd, temp);
            MenuCurationSmoke.Check(hwnd, temp, Check);
        }
        catch (Exception ex)
        {
            Fail("unexpected", ex.ToString());
        }
        finally
        {
            owner?.Close();
            try { Directory.Delete(temp, true); } catch (Exception ex) { Console.WriteLine($"WARN cleanup: {ex.Message}"); }
        }

        Console.WriteLine(_failures == 0 ? "ALL PASS" : $"{_failures} FAILURE(S)");
        return _failures == 0 ? 0 : 1;
    }

    private static void Icons(string temp, string lnk)
    {
        using var icons = new IconProvider();
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var cases = new (string Name, string Path, bool IsDir)[]
        {
            ("folder", windir, true),
            (".txt by extension", Path.Combine(temp, "not-existing.txt"), false),
            (".exe by path", Path.Combine(windir, "explorer.exe"), false),
            (".lnk", lnk, false),
        };
        foreach (var size in new[] { IconSize.Small, IconSize.Large })
        {
            int expected = icons.GetPixelSize(size);
            foreach (var (name, path, isDir) in cases)
            {
                var img = icons.GetIconAsync(path, isDir, size).GetAwaiter().GetResult();
                var bmp = img as BitmapSource;
                bool ok = bmp != null && bmp.IsFrozen && bmp.PixelWidth == expected && bmp.PixelHeight == expected && HasVisiblePixels(bmp);
                double dip = size == IconSize.Small ? 16 : 32;
                ok &= bmp != null && Math.Abs(bmp.Width - dip) < 0.01;
                Check($"icon {name} {size}", ok, bmp == null ? "null" : $"{bmp.PixelWidth}x{bmp.PixelHeight}px, {bmp.Width:0.##} DIP, expected {expected}px");
                Check($"icon cached {name} {size}", icons.TryGetCached(path, isDir, size) != null, "");
            }
        }
        // 同じ拡張子は同じインスタンス（拡張子単位のキャッシュ）
        var a = icons.GetIconAsync(Path.Combine(temp, "a.txt"), false, IconSize.Small).GetAwaiter().GetResult();
        var b = icons.GetIconAsync(Path.Combine(temp, "b.TXT"), false, IconSize.Small).GetAwaiter().GetResult();
        Check("icon extension cache shared", ReferenceEquals(a, b), "");
    }

    private static bool HasVisiblePixels(BitmapSource bmp)
    {
        var converted = new FormatConvertedBitmap(bmp, PixelFormats.Pbgra32, null, 0);
        var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
        converted.CopyPixels(px, bmp.PixelWidth * 4, 0);
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) return true;
        return false;
    }

    private static void TypeNames()
    {
        using var icons = new IconProvider();
        var txt = icons.GetTypeName(@"C:\x\a.txt", false);
        var dir = icons.GetTypeName(@"C:\x", true);
        var none = icons.GetTypeName(@"C:\x\noext", false);
        Check("type name .txt", !string.IsNullOrWhiteSpace(txt), txt);
        Check("type name folder", !string.IsNullOrWhiteSpace(dir), dir);
        Check("type name no extension", !string.IsNullOrWhiteSpace(none), none);
    }

    private static void Locations()
    {
        var known = new KnownLocations();
        var quick = known.GetQuickAccess();
        foreach (var e in quick) Console.WriteLine($"  quick: [{e.Kind}] {e.DisplayName} = {e.Path}");
        Check("quick access", quick.Count >= 5 && quick.All(e => Directory.Exists(e.Path))
            && quick.Select(e => e.Path.ToUpperInvariant()).Distinct().Count() == quick.Count, $"{quick.Count} entries");

        var drives = known.GetDrives();
        foreach (var d in drives) Console.WriteLine($"  drive: {d.DisplayName} = {d.Path} ({d.Detail})");
        Check("drives", drives.Count > 0 && drives.All(d => !string.IsNullOrWhiteSpace(d.DisplayName)), $"{drives.Count} drives");

        var downloads = known.ResolveShellPath("shell:Downloads");
        Check("shell:Downloads", downloads != null && Directory.Exists(downloads), downloads ?? "null");
        var desktop = known.ResolveShellPath("shell:Desktop");
        Check("shell:Desktop", desktop != null && Directory.Exists(desktop), desktop ?? "null");
        var pc = known.ResolveShellPath("shell:MyComputerFolder");
        Check("shell:MyComputerFolder -> null", pc == null, pc ?? "null");
        Check("non-shell input -> null", known.ResolveShellPath(@"C:\Windows") == null, "");

        // 読み取りのみ（ピン留めは変えない）。Windows 11 では Kind=Pinned、取れなければ既知フォルダ
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var pinned = known.GetExplorerPinned();
        sw.Stop();
        foreach (var e in pinned) Console.WriteLine($"  pinned: [{e.Kind}] {e.DisplayName} = {e.Path}");
        Check("explorer pinned", pinned.Count > 0
            && pinned.Select(e => e.Path.ToUpperInvariant()).Distinct().Count() == pinned.Count
            && pinned.All(e => !string.IsNullOrWhiteSpace(e.DisplayName)), $"{pinned.Count} entries, {sw.ElapsedMilliseconds} ms");
        var pinnedAsync = known.GetExplorerPinnedAsync().GetAwaiter().GetResult();
        Check("explorer pinned async = sync", pinnedAsync.Select(e => e.Path).SequenceEqual(pinned.Select(e => e.Path)), $"{pinnedAsync.Count} entries");
    }

    private static void Shortcut(string lnk, string target)
    {
        var launcher = new ShellLauncher();
        var resolved = launcher.TryResolveShortcut(lnk);
        Check("resolve .lnk", resolved != null && string.Equals(Path.TrimEndingDirectorySeparator(resolved), Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase), resolved ?? "null");
        Check("resolve non-link -> null", launcher.TryResolveShortcut(Path.Combine(target, "missing.lnk")) == null, "");
    }

    private static void Thumbnails(string temp)
    {
        var png = Path.Combine(temp, "thumb.png");
        int w = 300, h = 150;
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            pixels[i * 4] = 200; pixels[i * 4 + 1] = 80; pixels[i * 4 + 2] = 30; pixels[i * 4 + 3] = 255;
        }
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        using (var fs = File.Create(png))
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            enc.Save(fs);
        }

        using var thumbs = new ThumbnailProvider();
        var img = thumbs.GetThumbnailAsync(png, 96).GetAwaiter().GetResult() as BitmapSource;
        Check("thumbnail png", img != null && img.IsFrozen && Math.Max(img.PixelWidth, img.PixelHeight) <= 96 && img.PixelWidth > 0,
            img == null ? "null" : $"{img.PixelWidth}x{img.PixelHeight}");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = thumbs.GetThumbnailAsync(png, 96, cts.Token);
        try { canceled.Wait(); } catch (AggregateException) { }
        Check("thumbnail canceled", canceled.IsCanceled, canceled.Status.ToString());

        var missing = thumbs.GetThumbnailAsync(Path.Combine(temp, "missing.png"), 96).GetAwaiter().GetResult();
        Check("thumbnail missing -> null", missing == null, "");
    }

    private static void FileOps(Window owner, string temp)
    {
        var ops = new FileOperations();
        var src = Directory.CreateDirectory(Path.Combine(temp, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(temp, "dst")).FullName;
        var a = Path.Combine(src, "a.txt");
        var b = Path.Combine(src, "b.txt");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");
        var sub = Directory.CreateDirectory(Path.Combine(src, "sub")).FullName;
        File.WriteAllText(Path.Combine(sub, "inner.txt"), "inner");

        var r = ops.CopyAsync(owner, new[] { a, sub }, dst).GetAwaiter().GetResult();
        Check("copy", r.Succeeded && !r.Aborted && r.Mappings.Count == 2
            && r.Mappings.All(m => m.Kind == FileOperationKind.Copy && m.DestinationPath != null && Path.Exists(m.DestinationPath))
            && File.Exists(Path.Combine(dst, "sub", "inner.txt")), Describe(r));

        r = ops.CopyAsync(owner, new[] { a }, src).GetAwaiter().GetResult();
        Check("copy into same folder (rename on collision)", r.Succeeded && r.Mappings.Count == 1
            && r.Mappings[0].DestinationPath is string d && !string.Equals(d, a, StringComparison.OrdinalIgnoreCase) && File.Exists(d), Describe(r));

        r = ops.MoveAsync(owner, new[] { b }, dst).GetAwaiter().GetResult();
        Check("move", r.Succeeded && r.Mappings.Count == 1 && !File.Exists(b)
            && string.Equals(r.Mappings[0].DestinationPath, Path.Combine(dst, "b.txt"), StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Mappings[0].SourcePath, b, StringComparison.OrdinalIgnoreCase), Describe(r));

        var copied = Path.Combine(dst, "a.txt");
        r = ops.RenameAsync(owner, copied, "c.txt").GetAwaiter().GetResult();
        Check("rename", r.Succeeded && r.Mappings.Count == 1 && r.Mappings[0].Kind == FileOperationKind.Rename
            && string.Equals(r.Mappings[0].DestinationPath, Path.Combine(dst, "c.txt"), StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(dst, "c.txt")), Describe(r));

        var partial = Directory.CreateDirectory(Path.Combine(temp, "partial")).FullName;
        r = ops.MoveAsync(owner, new[] { Path.Combine(dst, "c.txt"), Path.Combine(src, "missing.txt") }, partial).GetAwaiter().GetResult();
        Check("move with one missing source -> others moved, missing reported", r.Succeeded && r.Mappings.Count == 1
            && File.Exists(Path.Combine(partial, "c.txt")) && r.ErrorMessage?.Contains("missing.txt") == true, Describe(r));

        r = ops.CopyAsync(owner, new[] { Path.Combine(src, "missing.txt") }, dst).GetAwaiter().GetResult();
        Check("copy missing source -> failure, no throw", !r.Succeeded && r.ErrorMessage != null, Describe(r));

        var f1 = ops.CreateFolder(dst);
        var f2 = ops.CreateFolder(dst);
        Check("create folder", Directory.Exists(f1) && Directory.Exists(f2) && Path.GetFileName(f1) == "新しいフォルダー" && Path.GetFileName(f2) == "新しいフォルダー (2)", $"{Path.GetFileName(f1)}, {Path.GetFileName(f2)}");

        var t1 = ops.CreateFile(dst);
        var t2 = ops.CreateFile(dst);
        Check("create file", File.Exists(t1) && File.Exists(t2) && Path.GetFileName(t2) == "新しいテキスト ドキュメント (2).txt", $"{Path.GetFileName(t1)}, {Path.GetFileName(t2)}");
    }

    private static string Describe(FileOperationResult r)
        => $"ok={r.Succeeded} aborted={r.Aborted} err={r.ErrorMessage} " + string.Join("; ", r.Mappings.Select(m => $"{m.Kind}:{Path.GetFileName(m.SourcePath)}->{m.DestinationPath}"));

    /// <summary>メニューは表示せず、組み立て（GetUIObjectOf / 配列 / 背景 + QueryContextMenu）だけを確認する。</summary>
    private static void ContextMenuBuild(IntPtr hwnd, string temp)
    {
        var f1 = Path.Combine(temp, "m1.txt");
        var f2 = Path.Combine(temp, "m2.txt");
        var otherDir = Directory.CreateDirectory(Path.Combine(temp, "other")).FullName;
        var f3 = Path.Combine(otherDir, "m3.txt");
        foreach (var f in new[] { f1, f2, f3 }) File.WriteAllText(f, "m");

        var extra = new List<ShellMenuItem>
        {
            new("パスをコピー", Children: new[] { new ShellMenuItem("引用符付き", () => { }), new ShellMenuItem("名前のみ", () => { }) }),
            new("レッド", () => { }, IsChecked: true, DotColor: Color.FromRgb(0xFF, 0x5F, 0x57)),
            ShellMenuItem.Separator,
            new("無効", () => { }, IsEnabled: false),
        };

        using (var s = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1, f2 }, extra, false))
        {
            int count = NativeMethods.GetMenuItemCount(s.HMenu);
            var verbs = CollectVerbs(s);
            Check("context menu same parent", s.ContextMenu != null && count > extra.Count + 1 && s.ExtraActions.Count == 4,
                $"{count} items, verbs: {string.Join(",", verbs)}");
            Check("context menu has delete/properties verbs", verbs.Contains("delete") && verbs.Contains("properties"), "");
        }
        using (var s = ShellContextMenu.MenuSession.CreateForItems(hwnd, new[] { f1, f3 }, null, true))
        {
            int count = NativeMethods.GetMenuItemCount(s.HMenu);
            Check("context menu multiple folders", s.ContextMenu != null && count > 0, $"{count} items, verbs: {string.Join(",", CollectVerbs(s))}");
        }
        using (var s = ShellContextMenu.MenuSession.CreateForBackground(hwnd, temp, null, false))
        {
            int count = NativeMethods.GetMenuItemCount(s.HMenu);
            Check("context menu background", s.ContextMenu != null && count > 0, $"{count} items, verbs: {string.Join(",", CollectVerbs(s))}");
        }
    }

    private static int DumpMenus(string folder)
    {
        var owner = new Window { ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Width = 1, Height = 1 };
        try
        {
            return MenuCurationSmoke.Dump(new WindowInteropHelper(owner).EnsureHandle(), folder);
        }
        finally
        {
            owner.Close();
        }
    }

    private static List<string> CollectVerbs(ShellContextMenu.MenuSession s)
    {
        var verbs = new List<string>();
        for (uint i = 0; i < 0x200; i++)
        {
            var v = s.GetVerb(i);
            if (v.Length > 0 && !verbs.Contains(v)) verbs.Add(v);
        }
        return verbs;
    }

    private static string CreateShortcut(string lnkPath, string target)
    {
        var type = Type.GetTypeFromCLSID(ComIids.CLSID_ShellLink, true)!;
        var link = Activator.CreateInstance(type)!;
        try
        {
            ((IShellLinkW)link).SetPath(target);
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
        return lnkPath;
    }

    private static void Check(string name, bool ok, string detail)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(detail) ? "" : " — " + detail)}");
        if (!ok) _failures++;
    }

    private static void Fail(string name, string detail) => Check(name, false, detail);
}
