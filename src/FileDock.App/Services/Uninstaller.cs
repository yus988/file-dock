using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FileDock.App.Services;

/// <summary>
/// <c>FileDock.exe --uninstall</c>（DESIGN 8）。インストーラー（FileDock-Setup.exe）が HKCU の Uninstall に登録した
/// UninstallString から、「設定 > アプリ」で呼ばれる。設定・タグ・タブ（%APPDATA%\FileDock）は残す。
/// </summary>
public static class Uninstaller
{
    public const string CommandLineFlag = "--uninstall";

    // FileDock.Setup の Installer と同じ値
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileDock";

    private static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FileDock");

    /// <summary>引数が --uninstall なら消して true（終了コードは exitCode）。</summary>
    public static bool TryRunFromCommandLine(IReadOnlyList<string> args, out int exitCode)
    {
        exitCode = 0;
        if (!args.Any(a => string.Equals(a, CommandLineFlag, StringComparison.OrdinalIgnoreCase))) return false;

        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileDock");
        var answer = MessageBox.Show(
            $"FileDock をアンインストールしますか？\n\n設定・タグ・タブ（{dataDir}）は残します。要らなければ、後でこのフォルダーを消してください。",
            "FileDock のアンインストール", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
        {
            exitCode = 1;
            return true;
        }

        try
        {
            CloseOtherInstances();
            var opener = FolderOpenerRegistration.CreateForCurrentUser();
            if (opener.IsEnabled) opener.Disable();
            foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
                DeleteShortcutIfOurs(Path.Combine(Environment.GetFolderPath(folder), "FileDock.lnk"));
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"アンインストールできませんでした。\n\n{ex.Message}", "FileDock", MessageBoxButton.OK, MessageBoxImage.Error);
            exitCode = 1;
            return true;
        }
        MessageBox.Show("FileDock をアンインストールしました。", "FileDock", MessageBoxButton.OK, MessageBoxImage.Information);
        ScheduleInstallDirDeletion();
        return true;
    }

    /// <summary>起動中の FileDock（このインストールの物）を閉じる（WM_CLOSE なので、タブとレイアウトは保存される）。</summary>
    private static void CloseOtherInstances()
    {
        var self = Environment.ProcessId;
        foreach (var name in new[] { "FileDock", "filedock-tag" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    if (p.Id == self || !IsInInstallDir(p)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    if (!p.WaitForExit(15000)) throw new InvalidOperationException($"{name} が終了しませんでした。閉じてから、もう一度実行してください。");
                }
            }
        }
    }

    private static bool IsInInstallDir(Process p)
    {
        try
        {
            return p.MainModule?.FileName is { } path && string.Equals(Path.GetDirectoryName(path), InstallDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>ショートカットの先がインストール先の FileDock.exe のときだけ消す（同じ名前の別物は残す）。</summary>
    private static void DeleteShortcutIfOurs(string path)
    {
        if (!File.Exists(path)) return;
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return;
        dynamic shell = Activator.CreateInstance(type)!;
        string target = shell.CreateShortcut(path).TargetPath;
        if (string.Equals(target, Path.Combine(InstallDir, "FileDock.exe"), StringComparison.OrdinalIgnoreCase)) File.Delete(path);
    }

    /// <summary>
    /// 自分（FileDock.exe）が終わってからインストール先を消す（PowerShell で終了を待つ）。消すのは、自分がインストール先から起動していて、
    /// 中にジャンクション・シンボリックリンクが無いときだけ（再帰の削除がリンク先まで消さないように）。
    /// </summary>
    private static void ScheduleInstallDirDeletion()
    {
        var running = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.Equals(running, InstallDir, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(InstallDir)) return;
        var info = new DirectoryInfo(InstallDir);
        if (info.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Any(i => i.Attributes.HasFlag(FileAttributes.ReparsePoint))) return;
        var dir = InstallDir.Replace("'", "''");
        var script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Remove-Item -LiteralPath '{dir}' -Recurse -Force";
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        });
    }
}
