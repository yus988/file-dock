using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Microsoft.Win32;

namespace FileDock.Setup;

/// <summary>
/// インストールの本体（DESIGN 8）。tools\install.ps1 と同じ場所（%LOCALAPPDATA%\Programs\FileDock）へ入れ、スタートメニューに
/// ショートカットを作り、「設定 > アプリ」から消せるように HKCU の Uninstall に登録する（消すのは FileDock.exe --uninstall）。
/// </summary>
internal static class Installer
{
    // FileDock.App の Services/Uninstaller と同じ値（Setup は App を参照しない。参照すると SQLite などまで入るため）
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileDock";
    private const string VersionFile = "version.txt";

    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FileDock");

    public static string ExePath { get; } = Path.Combine(InstallDir, "FileDock.exe");

    public static string StartMenuLink { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FileDock.lnk");

    public static string DesktopLink { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FileDock.lnk");

    private static Stream? OpenPayload() => typeof(Installer).Assembly.GetManifestResourceStream("payload.zip");

    public static bool HasPayload
    {
        get
        {
            using var s = OpenPayload();
            return s is not null;
        }
    }

    /// <summary>入れる版（zip の version.txt。build-setup.ps1 が書く）。</summary>
    public static string? PayloadVersion()
    {
        using var s = OpenPayload();
        if (s is null) return null;
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        if (zip.GetEntry(VersionFile) is not { } entry) return null;
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd().Trim();
    }

    /// <summary>入っている版（無ければ null。tools\install.ps1 で入れた物は version.txt が無いので「不明」）。</summary>
    public static string? InstalledVersion()
    {
        if (!File.Exists(ExePath)) return null;
        var file = Path.Combine(InstallDir, VersionFile);
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "不明";
    }

    public static void Install(bool desktopShortcut, Action<string> progress)
    {
        progress("起動中の FileDock を終了しています…");
        CloseRunning();

        var staging = InstallDir + ".new";
        var old = InstallDir + ".old";
        DeleteOwnTree(staging);
        DeleteOwnTree(old);

        progress("ファイルを展開しています…");
        using (var s = OpenPayload() ?? throw new InvalidOperationException("このインストーラーには入れるファイルが入っていません。"))
            ZipFile.ExtractToDirectory(s, staging);

        // 入れ替えは移動で行う（前の版のファイルが混ざらない。使用中なら移動が失敗し、前の版はそのまま残る）
        progress("入れ替えています…");
        if (Directory.Exists(InstallDir)) Directory.Move(InstallDir, old);
        try
        {
            Directory.Move(staging, InstallDir);
        }
        catch
        {
            if (Directory.Exists(old) && !Directory.Exists(InstallDir)) Directory.Move(old, InstallDir);
            throw;
        }
        DeleteOwnTree(old);

        progress("ショートカットを作成しています…");
        CreateShortcut(StartMenuLink);
        if (desktopShortcut) CreateShortcut(DesktopLink);
        RegisterUninstall();
    }

    public static void Launch() => Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true, WorkingDirectory = InstallDir });

    /// <summary>インストール先の FileDock・filedock-tag を閉じる（WM_CLOSE なので、タブとレイアウトは保存される）。</summary>
    private static void CloseRunning()
    {
        foreach (var name in new[] { "FileDock", "filedock-tag" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    if (!IsInInstallDir(p)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    if (!p.WaitForExit(15000))
                        throw new InvalidOperationException($"{name} が終了しませんでした。閉じてから、もう一度インストールしてください。");
                }
            }
        }
    }

    private static bool IsInInstallDir(Process p)
    {
        try
        {
            var path = p.MainModule?.FileName;
            return path is not null && string.Equals(Path.GetDirectoryName(path), InstallDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false; // 別のユーザー・管理者のプロセスは読めない（このインストールの物ではない）
        }
    }

    /// <summary>
    /// インストーラーが作るフォルダー（.new / .old）を消す。ジャンクション・シンボリックリンクが入っていたら、
    /// リンク先まで消さないよう消さずに残す。
    /// </summary>
    private static void DeleteOwnTree(string dir)
    {
        if (!Directory.Exists(dir)) return;
        var info = new DirectoryInfo(dir);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || info.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Any(i => i.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            return;
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // 消せなくても次のインストールでもう一度消す
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void CreateShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell を使えません。");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = ExePath;
        link.WorkingDirectory = InstallDir;
        link.IconLocation = ExePath + ",0";
        link.Description = "タブとドッキングとタグのファイラー";
        link.Save();
    }

    private static void RegisterUninstall()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey, writable: true);
        key.SetValue("DisplayName", "FileDock");
        key.SetValue("DisplayVersion", PayloadVersion() ?? "");
        key.SetValue("DisplayIcon", ExePath + ",0");
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{ExePath}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        var size = new DirectoryInfo(InstallDir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        key.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
    }
}
