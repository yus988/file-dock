using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileDock.Core.Paths;
using FileDock.Core.Settings;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>
/// Tablacus Explorer のお気に入りの取り込み（DESIGN 4.8）。
/// メニュー「ファイル &gt; お気に入りを取り込む」と、UI を出さないコマンドライン
/// <c>FileDock.exe --import-tablacus-favorites [menus.xml] [--data-dir dir]</c> の両方から使う。
/// menus.xml は読むだけで書き換えない。
/// </summary>
public static class TablacusImport
{
    public const string CommandLineFlag = "--import-tablacus-favorites";

    /// <summary>終了コード: FileDock が起動中なので書かなかった。</summary>
    public const int ExitAppRunning = 3;

    private static readonly string[] ExecutableNames = ["TE64.exe", "TE32.exe"];

    // ---- menus.xml を探す ----

    /// <summary>
    /// menus.xml の場所。起動中の TE64/TE32 のフォルダ → よくある置き場所（1 階層下まで）の順。
    /// 複数見つかれば更新日時が新しいもの。見つからなければ null。UI スレッド外で呼ぶ。
    /// </summary>
    public static string? FindMenusXml(IKnownLocations known)
    {
        if (FromRunningProcesses() is { } running) return running;

        var candidates = new List<string>();
        foreach (var dir in CandidateDirectories(known))
        {
            AddIfInstall(dir, candidates);
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir)) AddIfInstall(sub, candidates);
            }
            catch
            {
                // 読めないフォルダは飛ばす
            }
        }
        // インストール先が書き込み不可のときの保存先
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tablacus", "Explorer", "config", TablacusFavorites.MenusFileName);
        if (File.Exists(appData)) candidates.Add(appData);

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (Path: p, Time: SafeWriteTime(p)))
            .OrderByDescending(x => x.Time)
            .Select(x => x.Path)
            .FirstOrDefault();
    }

    private static string? FromRunningProcesses()
    {
        foreach (var exe in ExecutableNames)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            }
            catch
            {
                continue;
            }
            foreach (var p in processes)
            {
                try
                {
                    // 管理者で動いている TE は読めない（例外）→ 既定の場所を探す
                    var file = p.MainModule?.FileName;
                    if (file is null) continue;
                    var menus = Path.Combine(Path.GetDirectoryName(file)!, "config", TablacusFavorites.MenusFileName);
                    if (File.Exists(menus)) return menus;
                }
                catch
                {
                    // 次のプロセスへ
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> CandidateDirectories(IKnownLocations known)
    {
        var dirs = new List<string>();
        void Add(string? d)
        {
            if (!string.IsNullOrWhiteSpace(d)) dirs.Add(d);
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
        Add(profile);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add(Path.Combine(profile, "Downloads"));
        Add(Path.Combine(profile, "Tools"));
        try
        {
            foreach (var cloud in known.GetQuickAccess().Where(e => e.Kind == LocationKind.Cloud))
            {
                Add(cloud.Path);
                Add(Path.Combine(cloud.Path, "ProgramFiles"));
                Add(Path.Combine(cloud.Path, "Program Files"));
                Add(Path.Combine(cloud.Path, "Tools"));
            }
        }
        catch
        {
            // クラウドフォルダが分からなくても続ける
        }
        foreach (var root in new[] { @"C:\Tools", @"C:\Apps", @"C:\Program Files (Portable)" }) Add(root);
        return dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static void AddIfInstall(string dir, List<string> candidates)
    {
        try
        {
            if (!ExecutableNames.Any(exe => File.Exists(Path.Combine(dir, exe)))) return;
            var menus = Path.Combine(dir, "config", TablacusFavorites.MenusFileName);
            if (File.Exists(menus)) candidates.Add(menus);
        }
        catch
        {
            // 読めないフォルダは飛ばす
        }
    }

    private static DateTime SafeWriteTime(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch { return DateTime.MinValue; }
    }

    // ---- 計画と適用 ----

    /// <summary>menus.xml を読み、取り込む内容を決める。UI スレッド外で呼ぶ（存在確認・シェルの解決をする）。</summary>
    public static FavoriteImportPlan BuildPlan(string menusXmlPath, IReadOnlyList<FavoriteFolder> existing, IKnownLocations known)
    {
        var items = TablacusFavorites.ParseFile(menusXmlPath);
        IReadOnlyList<LocationEntry>? quick = null;

        string? Resolve(string name)
        {
            if (name.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return known.ResolveShellPath(name);
            if (name.IndexOfAny(['\\', '/', ':']) >= 0) return null;

            // "Dropbox" "OneDrive" など: 既知の場所の表示名・フォルダ名
            quick ??= SafeQuickAccess(known);
            var match = quick.FirstOrDefault(e => string.Equals(e.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                ?? quick.FirstOrDefault(e => string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(e.Path)), name, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Path;

            // "Downloads" のような shell: の正規名（"ダウンロード" などは Plan が shell: 形式で再試行する）
            return known.ResolveShellPath("shell:" + name);
        }

        return TablacusFavorites.Plan(items, existing, Resolve, Directory.Exists);
    }

    private static IReadOnlyList<LocationEntry> SafeQuickAccess(IKnownLocations known)
    {
        try { return known.GetQuickAccess(); }
        catch { return []; }
    }

    /// <summary>計画どおりに末尾へ追加する（適用時点でもう一度重複を除く）。追加した件数。</summary>
    public static int Apply(AppSettings settings, FavoriteImportPlan plan)
    {
        var added = 0;
        foreach (var f in plan.ToAdd)
        {
            if (settings.Favorites.Any(e => PathUtil.PathEquals(e.Path, f.Path))) continue;
            settings.Favorites.Add(f);
            added++;
        }
        return added;
    }

    /// <summary>結果の説明（日本語、複数行）。</summary>
    public static string FormatSummary(FavoriteImportPlan plan, int added, string sourcePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"取り込み元: {sourcePath}");
        sb.AppendLine($"追加: {added} 件 / すでにある: {plan.Count(FavoriteImportSkipReason.Duplicate) + (plan.ToAdd.Count - added)} 件"
            + $" / 飛ばした: {plan.Count(FavoriteImportSkipReason.SpecialItem) + plan.Count(FavoriteImportSkipReason.NotFound) + plan.Count(FavoriteImportSkipReason.Unresolved)} 件");

        void Section(string title, FavoriteImportSkipReason reason)
        {
            var list = plan.Skipped.Where(s => s.Reason == reason).ToList();
            if (list.Count == 0) return;
            sb.AppendLine();
            sb.AppendLine(title);
            foreach (var s in list)
            {
                var detail = s.ResolvedPath ?? s.Item.Target;
                sb.AppendLine($"  ・{(string.IsNullOrEmpty(s.Item.Name) ? s.Item.Target : s.Item.Name)}（{detail}）");
            }
        }

        Section("フォルダが見つからないため飛ばした項目:", FavoriteImportSkipReason.NotFound);
        Section("場所を特定できないため飛ばした項目:", FavoriteImportSkipReason.Unresolved);
        Section("PC などの特殊な項目のため飛ばした項目:", FavoriteImportSkipReason.SpecialItem);
        return sb.ToString().TrimEnd();
    }

    // ---- コマンドライン ----

    /// <summary>コマンドラインの解釈結果。IsImport=false なら通常の起動。</summary>
    public sealed record CommandLine(bool IsImport, string? MenusPath, string? DataDirectory, string? Error);

    public static CommandLine ParseCommandLine(IReadOnlyList<string> args)
    {
        if (!args.Any(a => string.Equals(a, CommandLineFlag, StringComparison.OrdinalIgnoreCase)))
            return new CommandLine(false, null, null, null);

        string? menus = null, dataDir = null, error = null;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (string.Equals(a, CommandLineFlag, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) menus = args[++i];
            }
            else if (string.Equals(a, "--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count) dataDir = args[++i];
                else error = "--data-dir に値がありません";
            }
            else
            {
                error ??= $"{CommandLineFlag} と一緒に使えない引数です: {a}";
            }
        }
        return new CommandLine(true, menus, dataDir, error);
    }

    /// <summary>
    /// UI・単一インスタンス処理なしで取り込み、settings.json に保存する。
    /// 終了コード: 0 成功 / 1 引数・読み込み・保存の失敗 / 2 menus.xml が見つからない / 3 FileDock が起動中（既定のデータフォルダ）。
    /// 起動中の FileDock は設定をメモリに持っていて、次の設定変更で settings.json を上書きする（取り込みが消える）ので、
    /// --data-dir の指定なしでは起動中に書かない。
    /// </summary>
    public static int RunHeadless(CommandLine command, IKnownLocations known, TextWriter output, TextWriter error, Func<bool>? isAppRunning = null)
    {
        if (command.Error is not null)
        {
            error.WriteLine(command.Error);
            error.WriteLine($"使い方: FileDock.exe {CommandLineFlag} [menus.xml のパス] [--data-dir <フォルダ>]");
            return 1;
        }

        var menus = command.MenusPath;
        if (menus is not null)
        {
            menus = PathInput.Normalize(menus) ?? menus;
            if (Directory.Exists(menus)) menus = FindInFolder(menus) ?? Path.Combine(menus, TablacusFavorites.MenusFileName);
            if (!File.Exists(menus))
            {
                error.WriteLine($"menus.xml が見つかりません: {menus}");
                return 2;
            }
        }
        else
        {
            menus = FindMenusXml(known);
            if (menus is null)
            {
                error.WriteLine("Tablacus Explorer の config\\menus.xml が見つかりません。パスを指定してください。");
                return 2;
            }
        }

        if (command.DataDirectory is null && (isAppRunning ?? SingleInstance.IsRunning)())
        {
            error.WriteLine("FileDock が起動中です。メニューの「ファイル > お気に入りを取り込む」を使うか、FileDock を終了してから実行してください。");
            return ExitAppRunning;
        }

        try
        {
            var store = new JsonSettingsStore(command.DataDirectory);
            // 読めないときに既定値で上書きしない（Load は読めないと既定値を返す）
            if (!store.TryLoad(out var settings, out var loadError))
            {
                error.WriteLine($"settings.json を読めません（{store.SettingsFilePath}）: {loadError}");
                return 1;
            }
            var plan = BuildPlan(menus, settings.Favorites, known);
            var added = Apply(settings, plan);
            if (added > 0) store.Save(settings);
            output.WriteLine(FormatSummary(plan, added, menus));
            output.WriteLine($"保存先: {store.SettingsFilePath}{(added > 0 ? string.Empty : "（変更なし）")}");
            return 0;
        }
        catch (Exception ex)
        {
            error.WriteLine($"取り込みに失敗しました: {ex.Message}");
            return 1;
        }
    }

    /// <summary>フォルダが指定されたとき: そのフォルダの menus.xml、なければ config\menus.xml。</summary>
    private static string? FindInFolder(string folder)
    {
        foreach (var p in new[] { Path.Combine(folder, TablacusFavorites.MenusFileName), Path.Combine(folder, "config", TablacusFavorites.MenusFileName) })
        {
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// App の起動直後に呼ぶ。取り込みのフラグがあれば実行して true（exitCode で終了する）。
    /// 標準出力が無い（GUI アプリとしてコンソールから起動された）ときは親のコンソールにつなぐ。
    /// </summary>
    internal static bool TryRunFromCommandLine(IReadOnlyList<string> args, out int exitCode)
    {
        exitCode = 0;
        var command = ParseCommandLine(args);
        if (!command.IsImport) return false;

        var (output, error) = OpenConsole();
        try
        {
            exitCode = RunHeadless(command, new KnownLocations(), output, error);
        }
        finally
        {
            output.Flush();
            error.Flush();
        }
        return true;
    }

    private static (TextWriter Output, TextWriter Error) OpenConsole()
    {
        const int StdOutputHandle = -11;
        const int AttachParentProcess = -1;
        var handle = GetStdHandle(StdOutputHandle);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) AttachConsole(AttachParentProcess);

        if (Console.IsOutputRedirected)
        {
            // パイプ越しでも日本語が化けないように UTF-8（BOM なし）。filedock-tag.exe と同じ
            var utf8 = new UTF8Encoding(false);
            return (new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true },
                    new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        }
        return (Console.Out, Console.Error);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);
}
