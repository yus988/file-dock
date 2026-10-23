using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.Views;
using FileDock.Core.Settings;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui の表示モード関係（DESIGN 4.3.1 の見た目の確認用）:
/// view:details|tiles|medium|large|xlarge = アクティブなタブの表示モード、
/// viewmenu = 表示モードのメニューを &lt;出力名&gt;-viewmenu.png に保存、
/// filterfocus = 絞り込み（Ctrl+F と同じ。狭い幅ではボタンから入力欄を広げる）、
/// scroll:N = N 番目の項目を見せる、
/// scrolltest = 末尾までホイール相当の量ずつスクロールして 1 回ごとの配置時間を出す（性能確認）。
/// </summary>
internal static class ViewModeCapture
{
    public static async Task<bool> TryApply(MainWindow window, FolderView view, string state, string output)
    {
        var lower = state.ToLowerInvariant();
        if (lower.StartsWith("view:", StringComparison.Ordinal))
        {
            ViewMode? mode = lower[5..] switch
            {
                "details" => ViewMode.Details,
                "tiles" => ViewMode.Tiles,
                "medium" => ViewMode.MediumIcons,
                "large" => ViewMode.LargeIcons,
                "xlarge" => ViewMode.ExtraLargeIcons,
                _ => null,
            };
            if (mode is null) return false;
            view.SetViewMode(mode.Value);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        }
        if (lower.StartsWith("scroll:", StringComparison.Ordinal) && int.TryParse(lower[7..], out var index))
        {
            var list = (ListView)view.FindName("List");
            if (index >= 0 && index < list.Items.Count) list.ScrollIntoView(list.Items[index]);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        }
        if (lower.StartsWith("nav:", StringComparison.Ordinal))
        {
            // nav:Down,Down,shift+Right … アイコン表示のキー操作（フォーカスの無い画面外ウィンドウでも動くよう直接呼ぶ）
            foreach (var part in state[4..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var shift = part.StartsWith("shift+", StringComparison.OrdinalIgnoreCase);
                var name = shift ? part[6..] : part;
                if (Enum.TryParse<System.Windows.Input.Key>(name, true, out var key)) view.SimulateIconKey(key, shift);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            }
            Console.Out.WriteLine($"nav: 選択 = {string.Join(", ", view.ViewModel.SelectedItems.Select(i => i.Name))}");
            return true;
        }
        if (lower.StartsWith("cellhover:", StringComparison.Ordinal))
        {
            // アイコン・タイルのセルのホバーの［パスをコピー］（画面外ではマウスを載せられないので、トリガーと同じ設定を直接する）
            var list = (ListView)view.FindName("List");
            var item = view.ViewModel.Items.FirstOrDefault(i => string.Equals(i.Name, state[10..], StringComparison.OrdinalIgnoreCase));
            if (item is not null && list.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem cell
                && FolderView.FindDescendant<ContentPresenter>(cell) is { } presenter
                && list.ItemTemplate?.FindName("HoverHost", presenter) is ContentControl host)
            {
                host.Content = item;
                host.SetResourceReference(ContentControl.ContentTemplateProperty, "CellHoverCopyTemplate");
            }
            else Console.Error.WriteLine($"cellhover: セルが見つかりません: {state}");
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        }
        if (lower.StartsWith("mkfile:", StringComparison.Ordinal) && view.ViewModel.CurrentPath is { } folder)
        {
            // 自動更新の確認: 今のフォルダーにファイルを作り、反映の前後で上端の項目が変わらないことを出す
            var before = view.FirstVisibleIndexForTest;
            var beforeName = before >= 0 ? view.ViewModel.Items[before].Name : "-";
            File.WriteAllText(Path.Combine(folder, state[7..]), "x");
            await Task.Delay(1500);
            var after = view.FirstVisibleIndexForTest;
            var afterName = after >= 0 ? view.ViewModel.Items[after].Name : "-";
            Console.Out.WriteLine($"mkfile: 上端 {beforeName} → {afterName}、件数 {view.ViewModel.Items.Count:N0}、選択 {string.Join(", ", view.ViewModel.SelectedItems.Select(i => i.Name))}");
            return true;
        }
        if (lower.StartsWith("menutime-block:", StringComparison.Ordinal))
        {
            // 指定の CLSID の拡張をこのプロセスの中だけで作らせずに、メニューの組み立ての時間を測る（遅い拡張の切り分け）
            var guids = state[15..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => Guid.TryParse(t, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
            var item = view.ViewModel.SelectedItems.FirstOrDefault() ?? view.ViewModel.Items.FirstOrDefault();
            using var block = FileDock.Shell.ShellContextMenu.BlockHandlers(guids);
            for (var round = 1; round <= 3; round++)
            {
                if (item is not null) Console.Out.WriteLine($"block[{round}] 項目 {item.Name}: {view.MeasureMenuForCapture([item.FullPath], background: false)}");
                if (view.ViewModel.CurrentPath is { } dir) Console.Out.WriteLine($"block[{round}] 背景: {view.MeasureMenuForCapture([dir], background: true)}");
            }
            return true;
        }
        switch (lower)
        {
            case "viewmenu":
            {
                var menu = view.BuildViewModeMenu();
                menu.PlacementTarget = (UIElement)view.FindName("ViewModeButton");
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
                // 「並べ替え」のサブメニューも開いて撮る
                await Task.Delay(500);
                var path = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "-viewmenu.png");
                CaptureRunner.SaveElement(menu, path, Brushes.White);
                Console.Out.WriteLine($"保存しました: {path}");
                menu.IsOpen = false;
                return true;
            }
            case "filterfocus":
                view.FocusFilter();
                return true;
            case "menutime":
            {
                // 右クリックメニューの組み立ての時間（画面には出さない）。選択中の項目（無ければ先頭）と背景を 3 回ずつ
                var item = view.ViewModel.SelectedItems.FirstOrDefault() ?? view.ViewModel.Items.FirstOrDefault();
                for (var round = 1; round <= 3; round++)
                {
                    if (item is not null) Console.Out.WriteLine($"menutime[{round}] 項目 {item.Name}: {view.MeasureMenuForCapture([item.FullPath], background: false)}");
                    if (view.ViewModel.CurrentPath is { } dir) Console.Out.WriteLine($"menutime[{round}] 背景: {view.MeasureMenuForCapture([dir], background: true)}");
                }
                return true;
            }
            case "menuprofile":
            {
                // シェル拡張ごとの時間（1 回目は DLL の読み込みを含むので 2 回測る）
                var item = view.ViewModel.SelectedItems.FirstOrDefault() ?? view.ViewModel.Items.FirstOrDefault();
                for (var round = 1; round <= 2; round++)
                {
                    if (item is not null) Console.Out.WriteLine($"menuprofile[{round}] 項目 {item.Name}:{Environment.NewLine}{FileDock.Shell.ShellContextMenu.ProfileHandlers(window, item.FullPath, background: false)}");
                    if (view.ViewModel.CurrentPath is { } dir) Console.Out.WriteLine($"menuprofile[{round}] 背景:{Environment.NewLine}{FileDock.Shell.ShellContextMenu.ProfileHandlers(window, dir, background: true)}");
                }
                return true;
            }
            case "menusample":
            {
                // 組み立てを 5 回繰り返す間、UI スレッドのスタックのモジュールを数える（1 回目は除いて温まった状態を見る）
                var item = view.ViewModel.SelectedItems.FirstOrDefault() ?? view.ViewModel.Items.FirstOrDefault();
                if (item is null) return true;
                view.MeasureMenuForCapture([item.FullPath], background: false);
                var sw = Stopwatch.StartNew();
                using (var sampler = new StackSampler())
                {
                    for (var i = 0; i < 5; i++) view.MeasureMenuForCapture([item.FullPath], background: false);
                    Console.Out.WriteLine($"menusample 項目 {item.Name}: 5 回で {sw.ElapsedMilliseconds} ms");
                    sampler.Dispose();
                    Console.Out.WriteLine(sampler.Report());
                }
                return true;
            }
            case "menulazy":
            {
                // 通常の右クリック（FileDock の項目だけ）と、開いたときに入るサブメニュー（画面には出さない。コマンドは実行しない）
                var item = view.ViewModel.SelectedItems.FirstOrDefault() ?? view.ViewModel.Items.FirstOrDefault();
                for (var round = 1; round <= 2; round++)
                {
                    if (item is not null) Console.Out.WriteLine($"menulazy[{round}] 項目 {item.Name}:{Environment.NewLine}{view.DumpLazyMenuForCapture([item], background: false)}");
                    Console.Out.WriteLine($"menulazy[{round}] 背景:{Environment.NewLine}{view.DumpLazyMenuForCapture([], background: true)}");
                }
                return true;
            }
            case "menudefer":
            {
                // 整理したメニューと、後から読み込む拡張（TortoiseGit など）を読み込んだサブメニュー（画面には出さない）
                var item = view.ViewModel.SelectedItems.FirstOrDefault() ?? view.ViewModel.Items.FirstOrDefault();
                if (item is not null) Console.Out.WriteLine($"menudefer 項目 {item.Name}:{Environment.NewLine}{view.DumpDeferredMenuForCapture([item.FullPath], background: false)}");
                if (view.ViewModel.CurrentPath is { } dir) Console.Out.WriteLine($"menudefer 背景:{Environment.NewLine}{view.DumpDeferredMenuForCapture([dir], background: true)}");
                return true;
            }
            case "dumplist":
            {
                var list = (ListView)view.FindName("List");
                var panel = FolderView.FindDescendant<VirtualizingWrapPanel>(list);
                Console.Out.WriteLine($"dumplist: items={list.Items.Count} view={list.View?.GetType().Name ?? "null"} panel={(panel is null ? "なし" : $"{panel.DebugState} children={panel.Children.Count} extent={panel.ExtentHeight} viewport={panel.ViewportWidth}x{panel.ViewportHeight} cols={panel.ColumnCount} size={panel.ActualWidth}x{panel.ActualHeight}")} sv={FolderView.FindDescendant<ScrollViewer>(list)?.ActualHeight}");
                return true;
            }
            case "scrolltest":
                ScrollTest(view);
                return true;
        }
        return false;
    }

    /// <summary>ホイール 1 ノッチ（120px）ずつ末尾まで動かし、毎回の配置（要素の再利用・生成）にかかる時間を測る。</summary>
    private static void ScrollTest(FolderView view)
    {
        var list = (ListView)view.FindName("List");
        if (FolderView.FindDescendant<VirtualizingWrapPanel>(list) is not { } panel)
        {
            Console.Error.WriteLine("scrolltest: アイコン表示ではありません");
            return;
        }
        var times = new List<double>();
        var sw = new Stopwatch();
        var steps = 0;
        while (panel.VerticalOffset + panel.ViewportHeight < panel.ExtentHeight - 1 && steps < 2000)
        {
            sw.Restart();
            panel.SetVerticalOffset(panel.VerticalOffset + 120);
            list.UpdateLayout();
            times.Add(sw.Elapsed.TotalMilliseconds);
            steps++;
            if (steps % 300 == 0) Console.Out.WriteLine($"scrolltest {steps}: {panel.DebugState}");
        }
        if (times.Count == 0) return;
        times.Sort();
        var message = $"scrolltest: {list.Items.Count:N0} 件、{panel.ColumnCount} 列、{steps} 回、配置時間 平均 {times.Average():F2} ms / 中央 {times[times.Count / 2]:F2} ms / 95% {times[(int)(times.Count * 0.95)]:F2} ms / 最大 {times[^1]:F2} ms、要素数 {VisualTreeHelper.GetChildrenCount(panel)}";
        AppLog.Info(message);
        Console.Out.WriteLine(message);
        panel.ScrollToIndexTop(list.Items.Count / 2);
    }
}
