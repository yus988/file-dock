using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.Core.Paths;
using FileDock.Core.Tags;

namespace FileDock.App.Capture;

/// <summary>
/// 検証用キャプチャモード（DESIGN 6）。画面外に非アクティブでウィンドウを出し、指定時間後に PNG を保存して終了する。
/// 終了コード: 0 = 成功、1 = 失敗（理由は stderr とログ）。
/// </summary>
public static class CaptureRunner
{
    private static int _finished;
    private static string? _output;

    public static void Start(App app, StartupOptions o)
    {
        try
        {
            if (o.Errors.Count > 0) throw new ArgumentException(string.Join("\n", o.Errors));
            var output = Path.GetFullPath(o.CapturePath!);
            _output = output;

            var services = AppServices.Create(app.Dispatcher, o.DataDirectory, isCaptureMode: true);
            App.SetServices(services);
            ApplyCaptureTags(services, o);

            var window = new MainWindow(services)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = o.CaptureWidth,
                Height = o.CaptureHeight,
                // 仮想スクリーンの外（右側）に置き、ユーザーの作業を邪魔しない
                Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 200,
                Top = SystemParameters.VirtualScreenTop,
            };
            app.MainWindow = window;

            if (o.CaptureSession)
            {
                if (o.DataDirectory is null) throw new ArgumentException("--capture-session には --data-dir が必要です（本番のセッションを汚さないため）");
                var restored = window.RestoreSession();
                Console.Out.WriteLine($"--capture-session: 復元 {(restored ? "あり" : "なし")}、タブ {window.Tabs.AllFolderViews.Count} 個");
            }

            var first = window.Tabs.AllFolderViews.Count == 0;
            foreach (var p in o.OpenPaths)
            {
                if (!PathInput.TryParse(p, out var target, services.ResolveShellPath))
                    throw new ArgumentException($"--open のパスを解釈できません: {p}");
                string? select = target.ItemToSelect;
                if (first && o.Select is { Length: > 0 } name) select = Path.Combine(target.FolderPath, name);
                window.Tabs.OpenFolderTab(target.FolderPath, activate: first, select);
                first = false;
            }

            foreach (var tagName in o.OpenTags)
            {
                var tag = services.TagStore.FindTagByName(tagName) ?? throw new ArgumentException($"--open-tag のタグがありません: {tagName}");
                window.Tabs.OpenTagTab(tag.Id, activate: true);
            }

            if (window.Tabs.AllFolderViews.Count == 0)
                window.Tabs.OpenFolderTab(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

            window.Show();

            // HOOK(--split): 2 つ目のタブを新しい縦グループへ移して左右に分割する
            if (o.Split && window.Tabs.AllFolderViews.Count >= 2)
            {
                window.Dispatcher.InvokeAsync(() =>
                {
                    if (!window.Tabs.MoveToNewGroup(window.Tabs.AllFolderViews[1], sideBySide: true))
                        Console.Error.WriteLine("--split: 分割できませんでした");
                }, DispatcherPriority.Loaded);
            }

            // 何かで止まっても必ず終わる
            var watchdog = new Timer(_ => Environment.Exit(1), null, o.CaptureDelayMs + 30_000, Timeout.Infinite);

            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(o.CaptureDelayMs) };
            // 起動が落ち着いてから、性能計測（--capture-navigate）と一時的な UI 状態（--capture-ui）を適用し、その後から待ち時間を数える
            window.ContentRendered += async (_, _) =>
            {
                try
                {
                    if (o.CaptureNavigate is not null || o.CaptureUi.Count > 0)
                    {
                        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        await Task.Delay(500);
                    }
                    if (o.CaptureNavigate is { } navigateTo && window.Tabs.ActiveFolderView is { } view)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        await view.NavigateTo(navigateTo);
                        var listed = sw.ElapsedMilliseconds;
                        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                        var message = $"--capture-navigate: {view.ViewModel.Items.Count:N0} 件、一覧の準備 {listed} ms、描画まで {sw.ElapsedMilliseconds} ms";
                        AppLog.Info(message);
                        Console.Out.WriteLine(message);
                    }
                    foreach (var state in o.CaptureUi) await ApplyUiState(window, state);
                }
                catch (Exception ex)
                {
                    Fail($"キャプチャの準備に失敗しました: {ex}");
                    return;
                }
                timer.Start();
            };

            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    if (o.CaptureSession) window.SaveSession();
                    Save(window, output);
                    Console.Out.WriteLine($"保存しました: {output}");
                    Finish(0);
                }
                catch (Exception ex)
                {
                    Fail($"キャプチャに失敗しました: {ex}");
                }
                finally
                {
                    watchdog.Dispose();
                }
            };
        }
        catch (Exception ex)
        {
            Fail($"キャプチャモードを開始できませんでした: {ex.Message}");
        }
    }

    /// <summary>
    /// --capture-ui: 操作でしか出ない状態を画面に出す（見た目の確認用）。
    /// rename = 選択項目の名前変更、address = アドレスバーの編集、toast = トースト、filter:文字列 = 絞り込み、
    /// resetlayout = 既定レイアウトへ戻す、settings = 設定画面を別の PNG（&lt;出力名&gt;-settings.png）に保存。
    /// </summary>
    private static async Task ApplyUiState(MainWindow window, string state)
    {
        if (window.Tabs.ActiveFolderView is not { } view) return;
        if (state.StartsWith("filter:", StringComparison.OrdinalIgnoreCase))
        {
            view.SetFilterText(state["filter:".Length..]);
        }
        else if (state.StartsWith("tagfilter:", StringComparison.OrdinalIgnoreCase))
        {
            var tag = window.Services.TagStore.FindTagByName(state["tagfilter:".Length..]);
            view.SetTagFilter(tag is null ? [] : [tag.Id]);
        }
        else
        {
            switch (state.ToLowerInvariant())
            {
                case "rename":
                    if (view.ViewModel.SelectedItems.FirstOrDefault() is { } item) view.BeginRename(item);
                    break;
                case "address":
                    view.BeginAddressEdit();
                    break;
                case "resetlayout":
                    window.ApplyDefaultLayout();
                    break;
                case "settings":
                    // 設定画面を画面外に出し、<出力名>-settings.png として別に保存する
                    var settings = Views.SettingsWindow.CreateForCapture(window.Services);
                    settings.Left = window.Left;
                    settings.Top = window.Top;
                    settings.Show();
                    await Task.Delay(600);
                    var path = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + "-settings.png");
                    Save(settings, path);
                    Console.Out.WriteLine($"保存しました: {path}");
                    settings.Close();
                    break;
                case "toast":
                    view.ShowToast(@"パスをコピーしました: C:\Users\example\Documents\とても長いフォルダー名_プロジェクト資料\報告書.docx");
                    break;
                default:
                    Console.Error.WriteLine($"--capture-ui: 不明な状態 {state}");
                    break;
            }
        }
        await Task.Delay(400);
    }

    /// <summary>--capture-tag "パス|タグ名": 隔離データフォルダのタグ DB に付与する（タグが無ければ作る）。</summary>
    private static void ApplyCaptureTags(AppServices services, StartupOptions o)
    {
        foreach (var (path, tagName) in o.CaptureTags)
        {
            var full = Path.GetFullPath(path);
            var tag = services.TagStore.FindTagByName(tagName) ?? services.TagStore.CreateTag(tagName, TagColor.None);
            services.TagStore.AddTag([full], tag.Id);
        }
    }

    private static void Save(Window window, string output)
    {
        if (window.Content is not FrameworkElement root) throw new InvalidOperationException("ウィンドウの中身がありません。");
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY));

        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
            dc.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bitmap.Render(background);
        bitmap.Render(root);

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(output);
        encoder.Save(stream);
    }

    public static void Fail(string message)
    {
        AppLog.Error(message);
        Console.Error.WriteLine(message);
        Finish(1);
    }

    private static void Finish(int code)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        var app = Application.Current;
        if (app is null)
        {
            Environment.Exit(code);
            return;
        }
        app.Dispatcher.InvokeAsync(() => app.Shutdown(code));
    }
}
