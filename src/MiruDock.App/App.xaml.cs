using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MiruDock.App.Capture;
using MiruDock.App.Services;
using MiruDock.Core.Paths;

namespace MiruDock.App;

public partial class App : Application
{
    private static AppServices? _services;
    private StartupOptions? _options;
    private SingleInstance? _singleInstance;

    /// <summary>コンポジションルート。OnStartup で作られる。</summary>
    public static AppServices Services => _services ?? throw new InvalidOperationException("サービスがまだ作られていません。");

    internal static void SetServices(AppServices services) => _services = services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // --import-tablacus-favorites: UI・単一インスタンス処理なしで取り込んで終了する（DESIGN 4.8）
        if (TablacusImport.TryRunFromCommandLine(e.Args, out var importExitCode))
        {
            Shutdown(importExitCode);
            return;
        }
        // --uninstall: インストーラーで入れた MiruDock を消して終了する（DESIGN 8）
        if (Uninstaller.TryRunFromCommandLine(e.Args, out var uninstallExitCode))
        {
            Shutdown(uninstallExitCode);
            return;
        }
        // --take-over: 前の名前（FileDock）の設定・タグ・ショートカットを引き継いで終了する（DESIGN 8.2）
        if (FormerInstall.TryRunFromCommandLine(e.Args, out var takeOverExitCode))
        {
            Shutdown(takeOverExitCode);
            return;
        }
        _options = StartupOptions.Parse(e.Args);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        if (_options.IsCaptureMode)
        {
            // DESIGN 6: 単一インスタンス処理・セッション保存をしない
            CaptureRunner.Start(this, _options);
            return;
        }

        // DESIGN 4.10: 既に起動していれば、解釈したパスを渡して終了する
        var targets = ParseTargets(_options.Paths, new MiruDock.Shell.KnownLocations().ResolveShellPath);
        _singleInstance = SingleInstance.TryAcquire(out var accessDenied);
        if (_singleInstance is null)
        {
            // 既存のインスタンスがある。2 つ目を丸ごと起動するとセッション・設定を互いに上書きするので、送れなくても起動しない
            if (!SingleInstance.SendToExisting(targets))
            {
                MessageBox.Show(accessDenied
                        ? "MiruDock は管理者として実行中です。そちらのウィンドウを使うか、終了してから起動してください。"
                        : "起動中の MiruDock が応答しません。しばらくしてからもう一度起動してください。",
                    "MiruDock", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }
        // 受信はすぐ始める（起動処理が長くても 2 つ目の起動が待ちきれずに諦めないように）。
        // 受け取った場所はディスパッチャーに積まれ、この OnStartup が終わってウィンドウができてから処理される
        _singleInstance.StartListening(received => Dispatcher.InvokeAsync(() =>
        {
            if (MainWindow is MainWindow w) w.OpenFromOtherInstance(received);
        }));

        // インストーラーで済んでいなければ、ここで引き継ぐ（設定・タグを読む前）
        FormerInstall.TakeOver();
        try
        {
            _services = AppServices.Create(Dispatcher, _options.DataDirectory, isCaptureMode: false);
            ApplyRenderMode(_services);
            _services.Theme.Attach(this, fixedTheme: null);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"起動できませんでした。\n\n{ex.Message}", "MiruDock", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var window = new MainWindow(_services);
        MainWindow = window;
        window.Closing += (_, _) =>
        {
            // タブ・レイアウトの破棄より前に保存する
            if (_services.Settings.RestoreSessionOnStartup) window.SaveSession();
        };

        var restored = false;
        if (_services.Settings.RestoreSessionOnStartup) restored = window.RestoreSession();

        foreach (var (folder, select) in targets) window.Tabs.OpenOrReuseFolderTab(folder, activate: true, select);
        if (!restored && targets.Count == 0)
        {
            var start = _services.Settings.StartupFolder;
            if (string.IsNullOrWhiteSpace(start) || !Directory.Exists(start))
                start = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            window.Tabs.OpenFolderTab(start);
        }
        window.Show();
        // DESIGN 8.1: 起動して少し後に、新しい版があるかを確かめる（キャプチャモードでは確かめない）
        if (_services.Settings.CheckUpdatesOnStartup) _services.Updates.ScheduleStartupCheck();
    }

    /// <summary>
    /// 描画モード（DESIGN 2 / 4.12）。既定はソフトウェア描画（環境によってハードウェア描画で描画の欠け・ちらつきが出たため）。
    /// ウィンドウを作る前に呼ぶ。
    /// </summary>
    internal static void ApplyRenderMode(AppServices services)
    {
        var software = !services.Settings.UseHardwareRendering;
        if (software) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        AppLog.Info($"描画モード: {(software ? "ソフトウェア" : "ハードウェア（GPU）")}、RenderCapability.Tier = {RenderCapability.Tier >> 16}");
    }

    /// <summary>コマンドラインのパスを PathInput で解釈する（解釈できないものは捨てる）。</summary>
    private static List<(string Folder, string? Select)> ParseTargets(IEnumerable<string> args, Func<string, string?> shellResolver)
    {
        var list = new List<(string, string?)>();
        foreach (var arg in args)
        {
            try
            {
                // "C:\" を引用符で囲んで渡されると C:" に壊れる（\" がエスケープ扱い）。ドライブのルートとして読み直す
                var fixedArg = arg.Length == 3 && char.IsAsciiLetter(arg[0]) && arg[1] == ':' && arg[2] == '"' ? arg[..2] + "\\" : arg;
                if (PathInput.TryParse(fixedArg, out var target, shellResolver)) list.Add((target.FolderPath, target.ItemToSelect));
                else AppLog.Info($"引数をパスとして解釈できません: {arg}");
            }
            catch (Exception ex)
            {
                AppLog.Error($"引数の解釈に失敗: {arg}", ex);
            }
        }
        return list;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstance?.Dispose();
            _services?.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("終了処理に失敗", ex);
        }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("UI スレッドで未処理の例外", e.Exception);
        if (_options?.IsCaptureMode == true)
        {
            CaptureRunner.Fail($"未処理の例外: {e.Exception}");
            e.Handled = true;
            return;
        }
        e.Handled = true;
        if (MainWindow is not { IsLoaded: true })
        {
            // 起動処理中の失敗: ウィンドウが無いまま（OnMainWindowClose で終わらない）プロセスを残さない
            MessageBox.Show($"起動できませんでした。\n\n{e.Exception.Message}", "MiruDock", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        // 致命的でない UI の例外は落とさずに知らせる
        MessageBox.Show($"問題が発生しました。操作を続けられますが、結果を確認してください。\n\n{e.Exception.Message}",
            "MiruDock", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error("未処理の例外（終了します）", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Error("観測されなかったタスクの例外", e.Exception);
        e.SetObserved();
    }
}
