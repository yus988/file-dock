using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiruDock.App.Docking;
using MiruDock.App.Services;
using MiruDock.Core.Paths;
using MiruDock.Core.Tags;

namespace MiruDock.App.Capture;

/// <summary>
/// 検証用キャプチャモード（DESIGN 6）。画面外に非アクティブでウィンドウを出し、指定時間後に PNG を保存して終了する。
/// 終了コード: 0 = 成功、1 = 失敗（理由は stderr とログ）。
/// </summary>
public static partial class CaptureRunner
{
    private static int _finished;
    private static string? _output;
    private static double _settingsScroll;

    public static void Start(App app, StartupOptions o)
    {
        try
        {
            if (o.Errors.Count > 0) throw new ArgumentException(string.Join("\n", o.Errors));
            var output = Path.GetFullPath(o.CapturePath!);
            _output = output;

            var services = AppServices.Create(app.Dispatcher, o.DataDirectory, isCaptureMode: true);
            App.SetServices(services);
            App.ApplyRenderMode(services);
            services.Theme.Attach(app, o.Theme);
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

            // --split: 2 つ目のタブを右に分割して左右に並べる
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
                    if (o.CaptureNavigate is not null || o.CaptureUi.Count > 0 || o.CaptureDrags.Count > 0 || o.CapturePanelDrags.Count > 0)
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
                    await ApplyDrags(window, o);
                    await ApplyPanelDrags(window, o);
                    ReportSnapHitTest(window);
                }
                catch (Exception ex)
                {
                    Fail($"キャプチャの準備に失敗しました: {ex}");
                    return;
                }
                // 動画を撮り終えたら、静止画は撮らずに終わる
                if (o.CaptureUi.Any(u => u.StartsWith("movie:", StringComparison.OrdinalIgnoreCase)))
                {
                    Finish(0);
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
    /// resetlayout = 既定レイアウトへ戻す、settings = 設定画面を別の PNG（&lt;出力名&gt;-settings.png）に保存、
    /// menu = 「表示」メニューを &lt;出力名&gt;-menu.png に、float = アクティブなタブを切り離したウィンドウを &lt;出力名&gt;-float.png に保存。
    /// updatenotice = タイトルバーの「更新があります」、updatewindow = 更新の窓（見本のリリース）を &lt;出力名&gt;-update.png に保存。
    /// lock = アクティブなタブをロック、goto:パス = アクティブなタブでそのフォルダへ移動（ロック中なら新しいタブで開く）。
    /// perf / perf:手順+手順… = 並べ替え・「▾ すべてのタブ」の性能を測って標準出力へ（PerfCapture）。
    /// </summary>
    private static async Task ApplyUiState(MainWindow window, string state)
    {
        if (window.Tabs.ActiveFolderView is not { } view) return;
        if (await TryApplyPreviewUiState(window, view, state)) return;
        if (state.StartsWith("wait:", StringComparison.OrdinalIgnoreCase))
        {
            // wait:<ms> … 次の状態の前に待つ（起動後の下準備など、時間で起きる物を待つ）
            await Task.Delay(int.Parse(state["wait:".Length..], System.Globalization.CultureInfo.InvariantCulture));
        }
        else if (state.StartsWith("filter:", StringComparison.OrdinalIgnoreCase))
        {
            view.SetFilterText(state["filter:".Length..]);
        }
        else if (state.StartsWith("settings:", StringComparison.OrdinalIgnoreCase))
        {
            // settings:<縦のスクロール量（DIP）> … 設定画面を下までスクロールして保存する
            _settingsScroll = double.Parse(state["settings:".Length..], System.Globalization.CultureInfo.InvariantCulture);
            await ApplyUiState(window, "settings");
            _settingsScroll = 0;
        }
        else if (state.StartsWith("panelmenu:", StringComparison.OrdinalIgnoreCase))
        {
            await ApplyPanelMenu(window, state["panelmenu:".Length..]);
        }
        else if (state.StartsWith("goto:", StringComparison.OrdinalIgnoreCase))
        {
            // ロック中のタブなら右隣の新しいタブで開く（DESIGN 4.1）
            await view.NavigateTo(state["goto:".Length..]);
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
                    if (_settingsScroll > 0 && Views.FolderView.FindDescendant<System.Windows.Controls.ScrollViewer>(settings) is { } sv)
                    {
                        sv.ScrollToVerticalOffset(_settingsScroll);
                        await Task.Delay(200);
                    }
                    var path = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + "-settings.png");
                    Save(settings, path);
                    Console.Out.WriteLine($"保存しました: {path}");
                    settings.Close();
                    break;
                case "menu":
                    // タイトルバーの「表示」メニューを開き、<出力名>-menu.png に保存する（Popup は別ウィンドウなので中身を描く）
                    window.ViewMenu.IsSubmenuOpen = true;
                    await Task.Delay(600);
                    if (window.ViewMenu.Template.FindName("PART_Popup", window.ViewMenu) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement popupChild })
                    {
                        var menuPath = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + "-menu.png");
                        SaveElement(popupChild, menuPath, Brushes.White);
                        Console.Out.WriteLine($"保存しました: {menuPath}");
                    }
                    window.ViewMenu.IsSubmenuOpen = false;
                    break;
                case "float":
                    // アクティブなタブを新しいウィンドウに切り離し、そのウィンドウを <出力名>-float.png に保存する
                    if (window.Tabs.FloatTab(view) && window.DockManager.FloatingWindows.LastOrDefault() is { } floating)
                    {
                        await Task.Delay(800);
                        var floatPath = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + "-float.png");
                        Save(floating, floatPath);
                        Console.Out.WriteLine($"保存しました: {floatPath}");
                    }
                    break;
                case "lock":
                    window.Tabs.SetTabLocked(view, true);
                    break;
                case "updatenotice":
                    // タイトルバーの「更新があります」（DESIGN 8.1）
                    window.ShowUpdateNotice();
                    break;
                case "updatewindow":
                    // 更新の窓に見本のリリースを出し、<出力名>-update.png に保存する（ネットワークは使わない）
                    var sample = new Services.UpdateCheckResult(Core.Updates.UpdateStatus.Available, Core.Updates.ReleaseInfo.Parse("""
                        {"tag_name":"v2026.12.20","body":"## 変更点\n\n- 起動時に新しい版を確かめるようにした\n- タブの **ロック** を直した\n\n[リリースのページ](https://example.com/)",
                         "assets":[{"name":"MiruDock-Setup.exe","size":125829120,"browser_download_url":"https://example.com/MiruDock-Setup.exe"}]}
                        """), null);
                    var updateWindow = Views.UpdateWindow.CreateForCapture(window.Services, sample);
                    updateWindow.Left = window.Left;
                    updateWindow.Top = window.Top;
                    updateWindow.Show();
                    await Task.Delay(600);
                    var updatePath = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + "-update.png");
                    Save(updateWindow, updatePath);
                    Console.Out.WriteLine($"保存しました: {updatePath}");
                    updateWindow.Close();
                    break;
                case "toast":
                    view.ShowToast(@"パスをコピーしました: C:\Users\example\Documents\とても長いフォルダー名_プロジェクト資料\報告書.docx");
                    break;
                default:
                    if (await ViewModeCapture.TryApply(window, view, state, _output!)) break;
                    if (await ColumnsCapture.TryApply(window, view, state, _output!)) break;
                    if (await PerfCapture.TryApply(window, view, state)) break;
                    if (await ResizeCapture.TryApply(window, state)) break;
                    if (await ShellWindowsCapture.TryApply(window, state)) break;
                    if (await TabStripCapture.TryApply(window, state, _output!)) break;
                    if (await MovieCapture.TryApply(window, state)) break;
                    if (await DiagnoseCapture.TryApply(window, view, state, _output!)) break;
                    Console.Error.WriteLine($"--capture-ui: 不明な状態 {state}");
                    break;
            }
        }
        await Task.Delay(400);
    }

    /// <summary>--capture-drag / --capture-drop（StartupOptions.CaptureDrags を参照）。行き先は実際のヒットテストで求める。</summary>
    private static async Task ApplyDrags(MainWindow window, StartupOptions o)
    {
        var dock = window.DockManager;
        for (var n = 0; n < o.CaptureDrags.Count; n++)
        {
            var spec = o.CaptureDrags[n];
            var parts = spec.Split(':');
            if (parts.Length < 3) throw new ArgumentException($"--capture-drag は タブ:グループ:行き先 の形式で指定します: {spec}");
            window.UpdateLayout();
            var item = ResolveTab(window, parts[0]) ?? throw new ArgumentException($"--capture-drag のタブがありません: {spec}");
            var groups = dock.MainLayout.Groups.ToList();
            if (!int.TryParse(parts[1], out var g) || g < 1 || g > groups.Count)
                throw new ArgumentException($"--capture-drag のグループ番号が範囲外です（1〜{groups.Count}）: {spec}");
            var group = groups[g - 1];
            var (zone, tabIndex) = ParseZone(string.Join(':', parts.Skip(2)), spec);

            var host = dock.MainHost;
            var point = host.PointFor(zone, group, tabIndex) ?? throw new ArgumentException($"--capture-drag の行き先を求められません: {spec}");
            var resolved = host.Resolve(point, item);
            if (resolved is not { } r)
            {
                Console.Error.WriteLine($"--capture-drag {spec}: 行き先なし（何も変わらない組み合わせ）");
                continue;
            }
            var target = r.Target;
            if (target.Zone != zone || (target.Group is not null && !ReferenceEquals(target.Group, group)) || (zone == DockZone.Tab && target.TabIndex != tabIndex))
                Console.Error.WriteLine($"--capture-drag {spec}: 判定が指定と違います（{target.Zone} / タブ位置 {target.TabIndex}）");
            if (o.CaptureDrop)
            {
                var moved = dock.Drop(item, target, host.Layout, default);
                Console.Out.WriteLine($"--capture-drop {spec}: {(moved ? "移動しました" : "変化なし")}");
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            else if (n == o.CaptureDrags.Count - 1)
            {
                host.ShowPreview(r.Preview);
                Console.Out.WriteLine($"--capture-drag {spec}: {target.Zone}{(target.Zone == DockZone.Tab ? $" {target.TabIndex}" : string.Empty)}");
            }
        }
    }

    private static DockItem? ResolveTab(MainWindow window, string text)
    {
        var dock = window.DockManager;
        switch (text.ToLowerInvariant())
        {
            case "qa":
                return dock.AllItems.FirstOrDefault(i => i.Id == Workspace.DefaultLayout.QuickAccessId);
            case "tags":
                return dock.AllItems.FirstOrDefault(i => i.Id == Workspace.DefaultLayout.TagsId);
        }
        if (!int.TryParse(text, out var n) || n < 1 || n > window.Tabs.AllFolderViews.Count) return null;
        return window.Tabs.GetItem(window.Tabs.AllFolderViews[n - 1]);
    }

    private static (DockZone Zone, int TabIndex) ParseZone(string text, string spec)
    {
        var t = text.ToLowerInvariant();
        if (t.StartsWith("tab:", StringComparison.Ordinal) && int.TryParse(t[4..], out var index) && index >= 0) return (DockZone.Tab, index);
        return t switch
        {
            "left" => (DockZone.Left, -1),
            "right" => (DockZone.Right, -1),
            "top" => (DockZone.Top, -1),
            "bottom" => (DockZone.Bottom, -1),
            "center" => (DockZone.Center, -1),
            "root-left" => (DockZone.RootLeft, -1),
            "root-right" => (DockZone.RootRight, -1),
            "root-top" => (DockZone.RootTop, -1),
            "root-bottom" => (DockZone.RootBottom, -1),
            _ => throw new ArgumentException($"--capture-drag の行き先が不明です: {spec}"),
        };
    }

    /// <summary>スナップレイアウトの確認: 最大化ボタンの中央で WM_NCHITTEST が HTMAXBUTTON(9) を返すか。</summary>
    private static void ReportSnapHitTest(MainWindow window)
    {
        try
        {
            var button = window.TitleBar.MaximizeButton;
            var center = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var titleArea = window.TitleBar.PointToScreen(new Point(window.TitleBar.ActualWidth / 2, 16));
            var menu = window.ViewMenu.PointToScreen(new Point(window.ViewMenu.ActualWidth / 2, window.ViewMenu.ActualHeight / 2));
            Console.Out.WriteLine($"WM_NCHITTEST: 最大化ボタン = {WindowTitleBar.HitTest(window, center)}（9 = HTMAXBUTTON）、タイトルの空き領域 = {WindowTitleBar.HitTest(window, titleArea)}（2 = HTCAPTION）、メニュー = {WindowTitleBar.HitTest(window, menu)}（1 = HTCLIENT）");
            // キャプションボタンの上・右上の角・キャプションの右端もリサイズ枠になるか
            var close = window.TitleBar.PointToScreen(new Point(window.TitleBar.ActualWidth - 23, 1));
            var corner = window.TitleBar.PointToScreen(new Point(window.TitleBar.ActualWidth - 1, 0));
            var rightEdge = window.TitleBar.PointToScreen(new Point(window.TitleBar.ActualWidth - 1, 26));
            var maxTop = button.PointToScreen(new Point(button.ActualWidth / 2, 1));
            Console.Out.WriteLine($"WM_NCHITTEST: 閉じるボタンの上端 = {WindowTitleBar.HitTest(window, close)}（12 = HTTOP）、最大化ボタンの上端 = {WindowTitleBar.HitTest(window, maxTop)}（12）、右上の角 = {WindowTitleBar.HitTest(window, corner)}（14 = HTTOPRIGHT）、キャプションの右端 = {WindowTitleBar.HitTest(window, rightEdge)}（11 = HTRIGHT）");
            // 四隅の正方形（約 22 DIP）と辺の帯（7 DIP）。閉じるボタンの中央はボタンのまま
            var root = (FrameworkElement)window.Content;
            Point At(double x, double y) => root.PointToScreen(new Point(x, y));
            double w = root.ActualWidth, h = root.ActualHeight;
            var closeCenter = window.TitleBar.PointToScreen(new Point(window.TitleBar.ActualWidth - 23, 16));
            Console.Out.WriteLine($"WM_NCHITTEST: 左上 (18,18) = {WindowTitleBar.HitTest(window, At(18, 18))}（13 = HTTOPLEFT）、左下 (18,h-18) = {WindowTitleBar.HitTest(window, At(18, h - 18))}（16）、"
                                  + $"右下 (w-18,h-18) = {WindowTitleBar.HitTest(window, At(w - 18, h - 18))}（17）、右上の内側 (w-18,18) = {WindowTitleBar.HitTest(window, At(w - 18, 18))}（1 = 閉じるボタン）、"
                                  + $"閉じるボタンの中央 = {WindowTitleBar.HitTest(window, closeCenter)}（1）、左の辺 (5,h/2) = {WindowTitleBar.HitTest(window, At(5, h / 2))}（10 = HTLEFT）、"
                                  + $"右の辺 (w-5,h/2) = {WindowTitleBar.HitTest(window, At(w - 5, h / 2))}（11）、右の辺の内側 (w-9,h/2) = {WindowTitleBar.HitTest(window, At(w - 9, h / 2))}（1 = 中身）、下の辺 (w/2,h-5) = {WindowTitleBar.HitTest(window, At(w / 2, h - 5))}（15 = HTBOTTOM）");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WM_NCHITTEST の確認に失敗: {ex.Message}");
        }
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
        SaveElement(root, output, window.Background ?? Brushes.White);
    }

    internal static void SaveElement(FrameworkElement root, string output, Brush backgroundBrush)
    {
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(root);
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY));

        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
            dc.DrawRectangle(backgroundBrush, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bitmap.Render(background);
        bitmap.Render(root);
        // 中身に重ねた表示（クイックルックなど、DESIGN 4.15）は AdornerLayer にあり、root の描画には入らない
        if (AdornerLayer.GetAdornerLayer(root) is { } adorners) bitmap.Render(adorners);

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
