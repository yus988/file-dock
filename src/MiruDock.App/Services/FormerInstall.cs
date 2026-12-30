using System.IO;
using MiruDock.Core.Settings;

namespace MiruDock.App.Services;

/// <summary>
/// 前の名前（FileDock）で入れた物の引き継ぎ（DESIGN 8.2）。データ（設定・タグ・タブ）を移し、フォルダを開く設定・ショートカット・
/// タスクバーのピン留めを MiruDock に向け直し、前のプログラムを消す。インストーラーと tools\install.ps1 が入れた直後に
/// <c>MiruDock.exe --take-over</c> で呼び、済んでいなければ次の起動でもう一度行う。
/// どの段も、済んでいれば何もせず、失敗してもログに書いて次の段へ進む（前の物はそのまま残る）。
/// </summary>
public sealed class FormerInstall
{
    public const string CommandLineFlag = "--take-over";
    private const string FormerUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + FormerName.Name;

    /// <summary>触る場所（テストでは一時フォルダーに差し替える）。</summary>
    internal sealed record Places(string AppData, string LocalAppData, string StartMenu, string Desktop)
    {
        public static Places CurrentUser { get; } = new(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

        public string InstallDir => Path.Combine(LocalAppData, "Programs", FormerName.CurrentName);
        public string ExePath => Path.Combine(InstallDir, FormerName.CurrentName + ".exe");
        public string FormerDir => Path.Combine(LocalAppData, "Programs", FormerName.Name);
        public string FormerExe => Path.Combine(FormerDir, FormerName.Name + ".exe");
        public string TaskbarPins => Path.Combine(AppData, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
    }

    private readonly Places _at;
    private readonly IUserRegistry _registry;
    private readonly FolderOpenerRegistration _opener;

    internal FormerInstall(Places places, IUserRegistry registry, FolderOpenerRegistration opener)
    {
        _at = places;
        _registry = registry;
        _opener = opener;
    }

    /// <summary>引数が --take-over なら引き継いで true（終了コードは exitCode。前の FileDock が起動中なら 1）。</summary>
    public static bool TryRunFromCommandLine(IReadOnlyList<string> args, out int exitCode)
    {
        exitCode = 0;
        if (!args.Any(a => string.Equals(a, CommandLineFlag, StringComparison.OrdinalIgnoreCase))) return false;
        exitCode = TakeOver() ? 0 : 1;
        return true;
    }

    /// <summary>
    /// インストールした MiruDock なら引き継ぐ。開発中のビルドからは動かさない（入っている FileDock の物を動かさないように）。
    /// 前の FileDock が起動中のときも動かさない（false。データは前の場所のまま使える）。
    /// </summary>
    public static bool TakeOver()
    {
        var at = Places.CurrentUser;
        if (!string.Equals(Path.GetDirectoryName(Environment.ProcessPath), at.InstallDir, StringComparison.OrdinalIgnoreCase)) return true;
        AppLog.Initialize(FormerName.ResolveDataDirectory(at.AppData));
        if (SingleInstance.IsFormerRunning())
        {
            AppLog.Info("前の名前の FileDock が起動中なので、引き継ぎは次の起動で行います");
            return false;
        }
        new FormerInstall(at, new Win32UserRegistry(), FolderOpenerRegistration.CreateForCurrentUser()).Run();
        return true;
    }

    internal void Run()
    {
        Step("データ", () => FormerName.MoveDataDirectory(_at.AppData));
        AppLog.Initialize(FormerName.ResolveDataDirectory(_at.AppData));
        Step("変換の控え", MoveCaches);
        Step("フォルダを開く設定", () => _opener.TakeOverFormer(_at.ExePath));
        Step("ショートカット", TakeOverShortcuts);
        Step("前のプログラム", RemoveFormerProgram);
    }

    private static void Step(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            AppLog.Error($"FileDock からの引き継ぎ（{name}）に失敗", ex);
        }
    }

    // %LOCALAPPDATA%\FileDock（作り直せる変換の控え）
    private void MoveCaches()
    {
        var former = Path.Combine(_at.LocalAppData, FormerName.Name);
        var current = Path.Combine(_at.LocalAppData, FormerName.CurrentName);
        if (!Directory.Exists(former)) return;
        if (!Directory.Exists(current)) Directory.Move(former, current);
        else foreach (var name in new[] { "doc-cache", "model-cache" }) DeleteTree(Path.Combine(former, name));
    }

    private void TakeOverShortcuts()
    {
        var link = FormerName.Name + ".lnk";
        var menu = Path.Combine(_at.StartMenu, link);
        if (PointsToFormer(menu)) File.Delete(menu); // 新しい方はインストーラーが作る
        var desktop = Path.Combine(_at.Desktop, link);
        if (PointsToFormer(desktop))
        {
            Retarget(desktop);
            var renamed = Path.Combine(Path.GetDirectoryName(desktop)!, FormerName.CurrentName + ".lnk");
            if (File.Exists(renamed)) File.Delete(desktop);
            else File.Move(desktop, renamed);
        }
        // タスクバーのピン留めは、ファイルの名前を変えると外れるので、中の行き先だけを変える
        if (!Directory.Exists(_at.TaskbarPins)) return;
        foreach (var pin in Directory.EnumerateFiles(_at.TaskbarPins, "*.lnk"))
            if (PointsToFormer(pin)) Retarget(pin);
    }

    private static dynamic OpenShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell を使えません。");
        dynamic shell = Activator.CreateInstance(type)!;
        return shell.CreateShortcut(path);
    }

    private bool PointsToFormer(string path)
    {
        if (!File.Exists(path)) return false;
        string target = OpenShortcut(path).TargetPath;
        return string.Equals(target, _at.FormerExe, StringComparison.OrdinalIgnoreCase);
    }

    private void Retarget(string path)
    {
        var link = OpenShortcut(path);
        link.TargetPath = _at.ExePath;
        link.WorkingDirectory = _at.InstallDir;
        link.IconLocation = _at.ExePath + ",0";
        link.Save();
    }

    // 名前を変えてから消す（使用中の物があれば名前を変える所で失敗し、前のプログラムは欠けずに残る）
    private void RemoveFormerProgram()
    {
        var trash = _at.FormerDir + ".old";
        DeleteTree(trash);
        if (File.Exists(_at.FormerExe) && !HasLinks(_at.FormerDir) && !Directory.Exists(trash))
        {
            Directory.Move(_at.FormerDir, trash);
            DeleteTree(trash);
        }
        if (!File.Exists(_at.FormerExe)) _registry.DeleteTree(FormerUninstallKey);
    }

    /// <summary>ジャンクション・シンボリックリンクが入っていたら消さない（リンク先まで消さないように）。</summary>
    private static void DeleteTree(string dir)
    {
        if (Directory.Exists(dir) && !HasLinks(dir)) Directory.Delete(dir, recursive: true);
    }

    private static bool HasLinks(string dir)
    {
        var info = new DirectoryInfo(dir);
        return info.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || info.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Any(i => i.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }
}
