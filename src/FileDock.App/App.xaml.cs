using System.IO;
using System.Windows;
using System.Windows.Threading;
using FileDock.App.Capture;
using FileDock.App.Services;
using FileDock.Core.Paths;

namespace FileDock.App;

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
        var targets = ParseTargets(_options.Paths, new FileDock.Shell.KnownLocations().ResolveShellPath);
        _singleInstance = SingleInstance.TryAcquire();
        if (_singleInstance is null && SingleInstance.SendToExisting(targets))
        {
            Shutdown(0);
            return;
        }

        try
        {
            _services = AppServices.Create(Dispatcher, _options.DataDirectory, isCaptureMode: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"起動できませんでした。\n\n{ex.Message}", "FileDock", MessageBoxButton.OK, MessageBoxImage.Error);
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

        foreach (var (folder, select) in targets) window.Tabs.OpenFolderTab(folder, activate: true, select);
        if (!restored && targets.Count == 0)
        {
            var start = _services.Settings.StartupFolder;
            if (string.IsNullOrWhiteSpace(start) || !Directory.Exists(start))
                start = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            window.Tabs.OpenFolderTab(start);
        }
        window.Show();

        _singleInstance?.StartListening(received => Dispatcher.InvokeAsync(() =>
        {
            if (MainWindow is MainWindow w) w.OpenFromOtherInstance(received);
        }));
    }

    /// <summary>コマンドラインのパスを PathInput で解釈する（解釈できないものは捨てる）。</summary>
    private static List<(string Folder, string? Select)> ParseTargets(IEnumerable<string> args, Func<string, string?> shellResolver)
    {
        var list = new List<(string, string?)>();
        foreach (var arg in args)
        {
            try
            {
                if (PathInput.TryParse(arg, out var target, shellResolver)) list.Add((target.FolderPath, target.ItemToSelect));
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
        // 致命的でない UI の例外は落とさずに知らせる
        e.Handled = true;
        MessageBox.Show($"問題が発生しました。操作を続けられますが、結果を確認してください。\n\n{e.Exception.Message}",
            "FileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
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
