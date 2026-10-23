using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellLauncher : IShellLauncher
{
    private const int STGM_READ = 0;

    public void Open(Window owner, string path)
    {
        var hwnd = Hwnd(owner);
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = NativeMethods.SEE_MASK_NOASYNC | NativeMethods.SEE_MASK_FLAG_NO_UI,
            hwnd = hwnd,
            lpFile = path,
            lpDirectory = SafeParent(path),
            nShow = NativeMethods.SW_SHOWNORMAL,
        };
        if (NativeMethods.ShellExecuteEx(ref info)) return;

        int error = Marshal.GetLastWin32Error();
        if (error == NativeMethods.ERROR_CANCELLED) return;
        if (error == NativeMethods.ERROR_NO_ASSOCIATION)
        {
            OpenWith(owner, path);
            return;
        }
        ShowError(owner, $"開けませんでした。\n{path}\n\n{new Win32Exception(error).Message}");
    }

    public void OpenWith(Window owner, string path)
    {
        var info = new OPENASINFO
        {
            pcszFile = path,
            oaifInFlags = NativeMethods.OAIF_ALLOW_REGISTRATION | NativeMethods.OAIF_EXEC,
        };
        try
        {
            int hr = NativeMethods.SHOpenWithDialog(Hwnd(owner), ref info);
            if (hr < 0 && hr != unchecked((int)0x800704C7))
                ShowError(owner, $"「プログラムから開く」を表示できませんでした。\n{path}\n\n{Marshal.GetExceptionForHR(hr)?.Message}");
        }
        catch (Exception ex)
        {
            ShowError(owner, $"「プログラムから開く」を表示できませんでした。\n{path}\n\n{ex.Message}");
        }
    }

    public void ShowProperties(Window owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var hwnd = Hwnd(owner);
        if (paths.Count > 1 && TryShowMultiProperties(hwnd, paths)) return;

        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = NativeMethods.SEE_MASK_INVOKEIDLIST | NativeMethods.SEE_MASK_NOASYNC | NativeMethods.SEE_MASK_FLAG_NO_UI,
            hwnd = hwnd,
            lpVerb = "properties",
            lpFile = paths[0],
            nShow = NativeMethods.SW_SHOWNORMAL,
        };
        if (!NativeMethods.ShellExecuteEx(ref info))
        {
            int error = Marshal.GetLastWin32Error();
            if (error != NativeMethods.ERROR_CANCELLED)
                ShowError(owner, $"プロパティを表示できませんでした。\n{paths[0]}\n\n{new Win32Exception(error).Message}");
        }
    }

    private static bool TryShowMultiProperties(IntPtr hwnd, IReadOnlyList<string> paths)
    {
        var parent = SafeParent(paths[0]);
        if (parent == null || paths.Any(p => !string.Equals(SafeParent(p), parent, StringComparison.OrdinalIgnoreCase))) return false;

        var pidls = new List<IntPtr>();
        IntPtr pFolder = IntPtr.Zero, pData = IntPtr.Zero;
        IShellFolder? folder = null;
        try
        {
            foreach (var p in paths)
            {
                var pidl = NativeMethods.ParsePidl(p);
                if (pidl == IntPtr.Zero) return false;
                pidls.Add(pidl);
            }
            var iidFolder = ComIids.IShellFolder;
            if (NativeMethods.SHBindToParent(pidls[0], ref iidFolder, out pFolder, out _) < 0 || pFolder == IntPtr.Zero) return false;
            folder = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
            var children = pidls.Select(NativeMethods.ILFindLastID).ToArray();
            var iid = ComIids.IDataObject;
            if (folder.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iid, IntPtr.Zero, out pData) < 0 || pData == IntPtr.Zero) return false;
            return NativeMethods.SHMultiFileProperties(pData, 0) >= 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pData != IntPtr.Zero) Marshal.Release(pData);
            NativeMethods.ReleaseCom(folder);
            if (pFolder != IntPtr.Zero) Marshal.Release(pFolder);
            foreach (var p in pidls) NativeMethods.ILFree(p);
        }
    }

    public void RevealInExplorer(string path)
    {
        try
        {
            // 「フォルダを開くときに FileDock を使う」がオンだと FileDock のタブも ShellWindows に載る（DESIGN 4.11）。
            // explore 動詞（ExplorerLauncher）と SHOpenFolderAndSelectItems は同じフォルダを表示中のウィンドウを探すので、
            // FileDock のタブを前に出すだけになる。explorer.exe のコマンドラインは既存のウィンドウを探さず、既定の動詞も使わずに
            // 新しいエクスプローラーのウィンドウを開く（2026-10 に確認）
            if (Directory.Exists(path))
            {
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(path);
                Process.Start(psi)?.Dispose();
                return;
            }
            if (File.Exists(path))
            {
                // /select, の後ろはパスだけを引用符で囲む（全体を囲むと解釈されない。パスの "," も引用符の中なら区切りにならない）
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
                return;
            }
            var pidl = NativeMethods.ParsePidl(path);
            if (pidl == IntPtr.Zero)
            {
                var parent = SafeParent(path);
                if (parent != null && Directory.Exists(parent)) RevealInExplorer(parent);
                return;
            }
            try
            {
                // ファイルシステム外の項目: cidl=0 なら pidl の項目を親フォルダで選択した状態で開く
                NativeMethods.SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0);
            }
            finally
            {
                NativeMethods.ILFree(pidl);
            }
        }
        catch
        {
            // エクスプローラーを開けなくても落とさない
        }
    }

    public void OpenTerminal(string folderPath)
    {
        try
        {
            var psi = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
            psi.ArgumentList.Add("-d");
            // wt は ";" をコマンド区切りとして解釈するのでエスケープする
            psi.ArgumentList.Add(folderPath.Replace(";", "\\;"));
            Process.Start(psi)?.Dispose();
            return;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // Windows Terminal が無い → PowerShell
        }
        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                WorkingDirectory = folderPath,
            };
            psi.ArgumentList.Add("-NoExit");
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex)
        {
            ShowError(null, $"ターミナルを開けませんでした。\n{folderPath}\n\n{ex.Message}");
        }
    }

    public string CreateShortcut(string targetPath, string folder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(targetPath));
        if (string.IsNullOrEmpty(name)) name = targetPath.TrimEnd('\\', ':');
        var path = Path.Combine(folder, name + " - ショートカット.lnk");
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
            path = Path.Combine(folder, $"{name} - ショートカット ({n}).lnk");
        object? link = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ComIids.CLSID_ShellLink, true)!;
            link = Activator.CreateInstance(type);
            if (link is not IShellLinkW shellLink || link is not IPersistFile file) throw new InvalidOperationException("ショートカットを作れません");
            Marshal.ThrowExceptionForHR(shellLink.SetPath(targetPath));
            var dir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(targetPath));
            if (!string.IsNullOrEmpty(dir)) shellLink.SetWorkingDirectory(dir);
            file.Save(path, true);
            return path;
        }
        finally
        {
            NativeMethods.ReleaseCom(link);
        }
    }

    public string? TryResolveShortcut(string lnkPath) => TryResolveShortcut(lnkPath, out _);

    public string? TryResolveShortcut(string lnkPath, out bool? targetIsDirectory)
    {
        targetIsDirectory = null;
        object? link = null;
        // WIN32_FIND_DATAW（592 バイト）。先頭の dwFileAttributes はリンク作成時に記録された参照先の属性（ディスクを見ない）
        const int findDataSize = 592;
        var findData = Marshal.AllocHGlobal(findDataSize);
        try
        {
            Marshal.Copy(new byte[findDataSize], 0, findData, findDataSize);
            var type = Type.GetTypeFromCLSID(ComIids.CLSID_ShellLink, true)!;
            link = Activator.CreateInstance(type);
            if (link is not IShellLinkW shellLink || link is not IPersistFile file) return null;
            file.Load(lnkPath, STGM_READ);

            var sb = new StringBuilder(32768);
            if (shellLink.GetPath(sb, sb.Capacity, findData, 0) == 0 && sb.Length > 0)
            {
                var attributes = (FileAttributes)Marshal.ReadInt32(findData);
                if (attributes != 0) targetIsDirectory = (attributes & FileAttributes.Directory) != 0;
                return sb.ToString();
            }

            // ID リストだけのリンク
            if (shellLink.GetIDList(out var pidl) >= 0 && pidl != IntPtr.Zero)
            {
                try { return NativeMethods.GetPathFromPidl(pidl); }
                finally { NativeMethods.ILFree(pidl); }
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.ReleaseCom(link);
            Marshal.FreeHGlobal(findData);
        }
    }

    private static IntPtr Hwnd(Window? owner) => owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;

    private static string? SafeParent(string path)
    {
        try { return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)); }
        catch { return null; }
    }

    private static void ShowError(Window? owner, string message)
    {
        if (owner != null) MessageBox.Show(owner, message, "FileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "FileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
