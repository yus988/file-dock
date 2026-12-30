using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Microsoft.Win32;

namespace MiruDock.Setup;

/// <summary>
/// インストールの本体（DESIGN 8）。tools\install.ps1 と同じ場所（%LOCALAPPDATA%\Programs\MiruDock）へ入れ、スタートメニューに
/// ショートカットを作り、「設定 > アプリ」から消せるように HKCU の Uninstall に登録する（消すのは MiruDock.exe --uninstall）。
/// </summary>
internal static class Installer
{
    // MiruDock.App の Services/Uninstaller と同じ値（Setup は App を参照しない。参照すると SQLite などまで入るため）
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MiruDock";
    private const string VersionFile = "version.txt";

    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MiruDock");

    public static string ExePath { get; } = Path.Combine(InstallDir, "MiruDock.exe");

    public static string StartMenuLink { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MiruDock.lnk");

    public static string DesktopLink { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MiruDock.lnk");

    // 前の名前（FileDock。2026-12-30 まで）で入れた物。中身の引き継ぎと片付けは MiruDock.exe --take-over が行う（DESIGN 8.2）
    private static readonly string FormerDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FileDock");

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

    /// <summary>入っている版（無ければ null。version.txt が無い古い版は「不明」）。</summary>
    public static string? InstalledVersion() => VersionIn(InstallDir, ExePath);

    /// <summary>前の名前（FileDock）で入っている版。無ければ null。</summary>
    public static string? FormerVersion() => VersionIn(FormerDir, Path.Combine(FormerDir, "FileDock.exe"));

    private static string? VersionIn(string dir, string exe)
    {
        if (!File.Exists(exe)) return null;
        var file = Path.Combine(dir, VersionFile);
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "不明";
    }

    public static void Install(bool desktopShortcut, Action<string> progress)
    {
        progress("起動中の MiruDock を終了しています…");
        CloseRunning(InstallDir, "MiruDock", "mirudock-tag");
        CloseRunning(FormerDir, "FileDock", "filedock-tag", "FileDock3D");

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
        progress("FileDock の設定・タグを引き継いでいます…");
        TakeOver();
    }

    // 入れた MiruDock に引き継がせる。失敗しても、次に MiruDock を起動したときにもう一度行う
    private static void TakeOver()
    {
        using var p = Process.Start(new ProcessStartInfo(ExePath, "--take-over") { WorkingDirectory = InstallDir });
        p?.WaitForExit(60000);
    }

    public static void Launch() => Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true, WorkingDirectory = InstallDir });

    /// <summary>そのフォルダーから起動しているプログラムを閉じる（WM_CLOSE なので、タブとレイアウトは保存される）。</summary>
    private static void CloseRunning(string dir, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    if (!IsIn(dir, p)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    if (!p.WaitForExit(15000))
                        throw new InvalidOperationException($"{name} が終了しませんでした。閉じてから、もう一度インストールしてください。");
                }
            }
        }
    }

    private static bool IsIn(string dir, Process p)
    {
        try
        {
            var path = p.MainModule?.FileName;
            return path is not null && string.Equals(Path.GetDirectoryName(path), dir, StringComparison.OrdinalIgnoreCase);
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
        key.SetValue("DisplayName", "MiruDock");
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
