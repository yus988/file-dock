using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellContextMenu
{
    /// <summary>
    /// 右クリックメニューのシェル拡張（レジストリの ContextMenuHandlers）を 1 つずつ作って、生成・初期化・項目の追加の時間を測る
    /// （右クリックが遅いときに、どの拡張が遅いかを調べる。--capture-ui menuprofile）。
    /// </summary>
    public static string ProfileHandlers(Window owner, string path, bool background)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var keys = background ? ["Directory\\Background"] : HandlerKeysFor(path);
        var pidl = NativeMethods.ParsePidl(path);
        if (pidl == IntPtr.Zero) return "PIDL を取得できません";
        var dataObject = IntPtr.Zero;
        var parentPidl = IntPtr.Zero;
        var lines = new List<(double Ms, string Text)>();
        try
        {
            var iidFolder = ComIids.IShellFolder;
            if (NativeMethods.SHBindToParent(pidl, ref iidFolder, out var pFolder, out var last) >= 0 && pFolder != IntPtr.Zero)
            {
                var folder = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
                var iid = ComIids.IDataObject;
                folder.GetUIObjectOf(hwnd, 1, [last], ref iid, IntPtr.Zero, out dataObject);
                NativeMethods.ReleaseCom(folder);
                Marshal.Release(pFolder);
            }
            parentPidl = NativeMethods.ILClone(pidl);
            NativeMethods.ILRemoveLastID(parentPidl);
            var folderPidl = background ? pidl : parentPidl;

            foreach (var key in keys)
            {
                using var handlers = Registry.ClassesRoot.OpenSubKey(key + "\\shellex\\ContextMenuHandlers");
                if (handlers is null) continue;
                using var progKey = Registry.ClassesRoot.OpenSubKey(key);
                foreach (var name in handlers.GetSubKeyNames())
                {
                    using var sub = handlers.OpenSubKey(name);
                    var clsidText = sub?.GetValue(null) as string;
                    if (!Guid.TryParse(clsidText, out var clsid) && !Guid.TryParse(name, out clsid)) continue;
                    lines.Add(ProfileOne(key, name, clsid, folderPidl, dataObject, progKey));
                }
            }
        }
        finally
        {
            if (dataObject != IntPtr.Zero) Marshal.Release(dataObject);
            if (parentPidl != IntPtr.Zero) NativeMethods.ILFree(parentPidl);
            NativeMethods.ILFree(pidl);
        }
        var sb = new StringBuilder();
        sb.AppendLine($"  拡張の合計 {lines.Sum(l => l.Ms):0} ms（{lines.Count} 個）");
        foreach (var l in lines.OrderByDescending(l => l.Ms)) sb.AppendLine(l.Text);
        return sb.ToString().TrimEnd();
    }

    private static (double, string) ProfileOne(string key, string name, Guid clsid, IntPtr folderPidl, IntPtr dataObject, RegistryKey? progKey)
    {
        var dll = Registry.ClassesRoot.OpenSubKey($"CLSID\\{{{clsid}}}\\InprocServer32")?.GetValue(null) as string
            ?? (Registry.ClassesRoot.OpenSubKey($"CLSID\\{{{clsid}}}\\LocalServer32") is not null ? "(LocalServer32)" : "(登録なし)");
        var sw = Stopwatch.StartNew();
        double create = 0, init = 0, query = 0;
        var items = 0;
        string? error = null;
        object? obj = null;
        try
        {
            var type = Type.GetTypeFromCLSID(clsid, throwOnError: true)!;
            obj = Activator.CreateInstance(type);
            create = sw.Elapsed.TotalMilliseconds;
            if (obj is IShellExtInit ext)
            {
                var hkey = progKey?.Handle.DangerousGetHandle() ?? IntPtr.Zero;
                sw.Restart();
                var hr = ext.Initialize(folderPidl, dataObject, hkey);
                init = sw.Elapsed.TotalMilliseconds;
                if (hr < 0) error = $"Initialize 0x{hr:X8}";
            }
            if (error is null && obj is IContextMenu cm)
            {
                var menu = NativeMethods.CreatePopupMenu();
                sw.Restart();
                cm.QueryContextMenu(menu, 0, 1, 0x7FFF, NativeMethods.CMF_NORMAL);
                query = sw.Elapsed.TotalMilliseconds;
                items = NativeMethods.GetMenuItemCount(menu);
                NativeMethods.DestroyMenu(menu);
            }
        }
        catch (Exception ex)
        {
            error ??= ex.GetType().Name + " " + ex.Message.Split('\n')[0].Trim();
            if (create == 0) create = sw.Elapsed.TotalMilliseconds;
        }
        finally
        {
            NativeMethods.ReleaseCom(obj);
        }
        var total = create + init + query;
        return (total, $"  {total,6:0} ms（生成 {create:0} / 初期化 {init:0} / 項目 {query:0}、{items} 個）{key}\\{name} {Path.GetFileName(dll)}{(error is null ? "" : " 失敗: " + error)}");
    }

    /// <summary>
    /// 整理したメニューを組み立て、後から読み込む拡張をサブメニューを開いたときと同じく読み込んで、最上位とそのサブメニューの項目を返す
    /// （画面には出さない。--capture-ui menudefer）。
    /// </summary>
    public static string DumpDeferred(Window owner, IReadOnlyList<string> paths, bool background, ShellMenuCuration curation)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var sw = Stopwatch.StartNew();
        using var session = background
            ? MenuSession.CreateForBackground(hwnd, paths[0], null, false, curation)
            : MenuSession.CreateForItems(hwnd, paths, null, false, curation);
        var sb = new StringBuilder($"  組み立て {sw.ElapsedMilliseconds} ms{Environment.NewLine}");
        foreach (var (text, sub) in MenuSession.ReadItems(session.HMenu)) sb.AppendLine($"  {text}{(sub != IntPtr.Zero ? " ▸" : "")}");
        foreach (var popup in session.DeferredPopups)
        {
            sw.Restart();
            session.LoadDeferredForTest(popup);
            sb.AppendLine($"  ▸ 後から読み込み {sw.ElapsedMilliseconds} ms:");
            foreach (var (text, sub) in MenuSession.ReadItems(popup)) sb.AppendLine($"      {text}{(sub != IntPtr.Zero ? " ▸" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// 独自項目だけのメニュー（ShowLazy と同じ）を組み立て、開いたときに中身を入れるサブメニューを順に入れて、時間と項目を返す
    /// （画面には出さない。コマンドは実行しない。--capture-ui menulazy）。
    /// </summary>
    public static string DumpLazy(Window owner, IReadOnlyList<string> paths, bool background, IReadOnlyList<ShellMenuItem> items, ShellMenuCuration? curation)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var sw = Stopwatch.StartNew();
        using var session = MenuSession.CreateLazy(hwnd, paths, background, items, curation);
        var sb = new StringBuilder($"  組み立て {sw.Elapsed.TotalMilliseconds:0} ms（起動後の下準備: {LastWarmUp ?? "まだ"}）{Environment.NewLine}");
        foreach (var (text, sub) in MenuSession.ReadItems(session.HMenu))
        {
            sb.AppendLine($"  {text}{(sub != IntPtr.Zero ? " ▸" : "")}");
            if (sub == IntPtr.Zero) continue;
            sw.Restart();
            if (!session.FillLazyPopupForTest(sub)) continue;
            sb.AppendLine($"    （開いたとき {sw.Elapsed.TotalMilliseconds:0} ms）");
            foreach (var (childText, childSub) in MenuSession.ReadItems(sub)) sb.AppendLine($"      {childText}{(childSub != IntPtr.Zero ? " ▸" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>項目の種類のキー（HKCR の下。シェルが拡張を探すのと同じ並び）。</summary>
    internal static string[] HandlerKeysFor(string path)
    {
        if (Directory.Exists(path)) return ["Directory", "Folder", "AllFilesystemObjects"];
        var ext = Path.GetExtension(path);
        var keys = new List<string>();
        if (ext.Length > 0)
        {
            keys.Add(ext);
            if (Registry.ClassesRoot.OpenSubKey(ext)?.GetValue(null) is string progId && progId.Length > 0) keys.Add(progId);
            keys.Add("SystemFileAssociations\\" + ext);
            if (Registry.ClassesRoot.OpenSubKey(ext)?.GetValue("PerceivedType") is string perceived && perceived.Length > 0)
                keys.Add("SystemFileAssociations\\" + perceived);
        }
        keys.Add("*");
        keys.Add("AllFilesystemObjects");
        return keys.ToArray();
    }
}
