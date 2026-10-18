using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FileDock.App.Docking;
using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui perf（= perf:sort+overflow。perf:overflow+sort1+uia のように手順と順を + でつなげる。
/// sort / sort1 = 並べ替え 2 周 / 1 周、overflow = ▾ のメニュー、uia = UI オートメーションの木の要素数、selectN = 先頭 N 件を選択）: 並べ替えと「▾ すべてのタブ」の性能を測って標準出力へ出す（性能確認用）。
/// 各列の見出しのクリック（無い列は SetSort）と、各グループの ▾ メニューの表示・タブの切替について、
/// UI スレッドでの処理時間、描画が落ち着くまでの時間、その間の UI スレッドの最大の空白、
/// SettingsChanged・Items の CollectionChanged・GridView の列の入れ替え・幅の変更の回数を出す。
/// </summary>
internal static class PerfCapture
{
    private sealed class Counters
    {
        public int SettingsChanged;
        public int ItemsChanged;
        public int ItemsReset;
        public int ColumnCollectionChanged;
        public int ColumnWidthChanged;

        public override string ToString()
            => $"SettingsChanged={SettingsChanged} Items変更={ItemsChanged}(Reset {ItemsReset}) 列の入替={ColumnCollectionChanged} 列幅変更={ColumnWidthChanged}";
    }

    public static async Task<bool> TryApply(MainWindow window, FolderView active, string state)
    {
        var lower = state.ToLowerInvariant();
        if (lower != "perf" && !lower.StartsWith("perf:", StringComparison.Ordinal)) return false;
        var steps = lower == "perf" ? ["sort", "overflow"] : lower["perf:".Length..].Split('+');

        var counters = new Counters();
        var services = window.Services;
        EventHandler onSettings = (_, _) => counters.SettingsChanged++;
        services.SettingsChanged += onSettings;
        var widthDescriptor = DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
        EventHandler onWidth = (_, _) => counters.ColumnWidthChanged++;
        NotifyCollectionChangedEventHandler onColumns = (_, _) => counters.ColumnCollectionChanged++;
        NotifyCollectionChangedEventHandler onItems = (_, e) =>
        {
            counters.ItemsChanged++;
            if (e.Action == NotifyCollectionChangedAction.Reset) counters.ItemsReset++;
        };
        var views = window.Tabs.AllFolderViews.ToList();
        var columns = new List<GridViewColumn>();
        foreach (var v in views)
        {
            var grid = (GridView)v.FindName("Columns");
            grid.Columns.CollectionChanged += onColumns;
            foreach (var c in grid.Columns)
            {
                widthDescriptor.AddValueChanged(c, onWidth);
                columns.Add(c);
            }
            ((INotifyCollectionChanged)v.ViewModel.Items).CollectionChanged += onItems;
        }

        try
        {
            Console.Out.WriteLine($"perf: タブ {views.Count} 個、アクティブ {active.ViewModel.Items.Count:N0} 件 ({active.ViewModel.Description})");
            foreach (var step in steps)
            {
                if (step is "sort" or "sort1") await MeasureSorts(window, active, counters, step == "sort1" ? 1 : 2);
                else if (step == "overflow") await MeasureOverflow(window, counters);
                else if (step == "uia") ReportAutomationTree(window);
                else if (step == "rename") await MeasureRename(window, active);
                else if (step.StartsWith("select", StringComparison.Ordinal) && int.TryParse(step["select".Length..], out var n))
                {
                    // 先頭から n 件を選ぶ（選択を保ったままの並べ替えの確認用）
                    var list = (FileListView)active.FindName("List");
                    var sw = Stopwatch.StartNew();
                    list.SelectRange(active.ViewModel.Items.Take(n).ToList());
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    Console.Out.WriteLine($"perf select{n}: {list.SelectedItems.Count} 件を選択 {sw.ElapsedMilliseconds} ms");
                }
                else Console.Error.WriteLine($"perf: 不明な手順 {step}");
            }
        }
        finally
        {
            services.SettingsChanged -= onSettings;
            foreach (var c in columns) widthDescriptor.RemoveValueChanged(c, onWidth);
            foreach (var v in views)
            {
                ((GridView)v.FindName("Columns")).Columns.CollectionChanged -= onColumns;
                ((INotifyCollectionChanged)v.ViewModel.Items).CollectionChanged -= onItems;
            }
        }
        return true;
    }

    private static async Task MeasureSorts(MainWindow window, FolderView active, Counters counters, int rounds)
    {
        // 1 回目は種類名の取得・JIT を含むので、普段は 2 周測る（sort1 は 1 周）
        var order = new[] { SortColumn.Type, SortColumn.Date, SortColumn.Size, SortColumn.Tags, SortColumn.Name };
        for (var round = 1; round <= rounds; round++)
        {
            foreach (var column in order)
            {
                foreach (var _ in new[] { 0, 1 })
                {
                    var before = Snapshot(counters);
                    var header = FindHeader(active, column);
                    var (sync, settled, gap) = await Measure(window, () =>
                    {
                        if (header is not null) header.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, header));
                        else active.ViewModel.SortBy(column);
                    }, () => active.ViewModel.WhenSorted);
                    Console.Out.WriteLine($"perf sort[{round}] {column,-9} {(active.ViewModel.SortDescending ? "降順" : "昇順")} {(header is null ? "SetSort" : "見出し")}: "
                                          + $"UI {sync} ms、落ち着くまで {settled} ms、最大の空白 {gap} ms / {Diff(before, counters)}");
                }
            }
        }
    }

    /// <summary>
    /// 名前変更の入力: 先頭の項目の名前変更を始めて 1 文字ずつ入れ、1 文字ごとの時間を出す。最後に元の名前へ戻して確定する
    /// （名前は変わらない。それでも確認はテスト用のフォルダーで行う）。
    /// </summary>
    private static async Task MeasureRename(MainWindow window, FolderView active)
    {
        if (active.ViewModel.Items.FirstOrDefault() is not { } item) return;
        active.BeginRename(item);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
        // 画面外の非アクティブなウィンドウではフォーカスが入らないので、入力欄を探して直接入れる
        if (FolderView.FindDescendant<TextBox>((DependencyObject)active.FindName("List")) is not { } box)
        {
            Console.Out.WriteLine("perf rename: 入力欄がありません");
            return;
        }
        var original = box.Text;
        var times = new List<string>();
        foreach (var c in "abcdefghijkl")
        {
            var (sync, settled, gap) = await Measure(window, () =>
            {
                box.SelectedText = c.ToString();
                box.CaretIndex = box.Text.Length;
            });
            times.Add($"{sync}/{settled}/{gap}");
        }
        Console.Out.WriteLine($"perf rename（UI/落ち着くまで/最大の空白 ms）: {string.Join(" ", times)}");
        box.Text = original;
        item.IsRenaming = false;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>▾ すべてのタブ: メニューの表示と、メニューからのタブの切替。</summary>
    private static async Task MeasureOverflow(MainWindow window, Counters counters)
    {
        var host = window.DockManager.MainHost;
        var groupIndex = 0;
        foreach (var group in host.GroupControls.ToList())
        {
            groupIndex++;
            if (group.Group.Items.Count < 2) continue;
            var before = Snapshot(counters);
            ContextMenu? menu = null;
            var (sync, settled, gap) = await Measure(window, () => menu = group.OpenOverflowMenuForCapture());
            Console.Out.WriteLine($"perf overflow グループ{groupIndex}（タブ {group.Group.Items.Count} 個）: 表示 UI {sync} ms、落ち着くまで {settled} ms、最大の空白 {gap} ms / {Diff(before, counters)}");
            if (menu is null) continue;
            // 切替: メニューの項目を順にクリックする（最後にアクティブを元へ戻す）
            var original = group.Group.ActiveItem;
            foreach (var mi in menu.Items.OfType<MenuItem>().Where(m => m.Header is string && m.IsEnabled).ToList())
            {
                before = Snapshot(counters);
                (sync, settled, gap) = await Measure(window, () => mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi)));
                Console.Out.WriteLine($"perf overflow 切替 → {mi.Header}: UI {sync} ms、落ち着くまで {settled} ms、最大の空白 {gap} ms / {Diff(before, counters)}");
            }
            menu.IsOpen = false;
            if (original is not null) window.DockManager.Activate(original, focus: false);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>ウィンドウの UI オートメーションの木の要素数（全体と、非表示のタブの中身・一覧の行の内訳）。</summary>
    private static void ReportAutomationTree(MainWindow window)
    {
        var root = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(window);
        int total = 0, hidden = 0, rows = 0;
        var types = new Dictionary<string, int>();
        void Walk(System.Windows.Automation.Peers.AutomationPeer peer, bool inHidden, bool inRow)
        {
            total++;
            if (inHidden) hidden++;
            if (inRow) rows++;
            var name = peer.GetType().Name;
            types[name] = types.GetValueOrDefault(name) + 1;
            var owner = (peer as System.Windows.Automation.Peers.UIElementAutomationPeer)?.Owner;
            var h = inHidden || owner is FolderView { IsVisible: false };
            var r = inRow || peer is System.Windows.Automation.Peers.ItemAutomationPeer;
            foreach (var child in peer.GetChildren() ?? []) Walk(child, h, r);
        }
        Walk(root, false, false);
        Console.Out.WriteLine($"perf uia: 要素 {total}、非表示のタブの中 {hidden}、一覧の行の中 {rows}");
        foreach (var (name, count) in types.OrderByDescending(p => p.Value).Take(15)) Console.Out.WriteLine($"perf uia:   {name} {count}");
    }

    /// <summary>action の UI スレッドの時間、描画が落ち着く（ApplicationIdle）までの時間、その後 300 ms を含む UI スレッドの最大の空白。</summary>
    private static async Task<(long Sync, long Settled, long MaxGap)> Measure(MainWindow window, Action action, Func<Task>? completion = null)
    {
        var dispatcher = window.Dispatcher;
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        long maxGap = 0;
        var last = Stopwatch.GetTimestamp();
        // 15 ms ごとの心拍。間隔が空いたら UI スレッドが止まっていた
        var heartbeat = new DispatcherTimer(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
        heartbeat.Tick += (_, _) =>
        {
            var now = Stopwatch.GetTimestamp();
            maxGap = Math.Max(maxGap, (long)Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
        };
        heartbeat.Start();
        var sw = Stopwatch.StartNew();
        last = Stopwatch.GetTimestamp();
        action();
        var sync = sw.ElapsedMilliseconds;
        if (completion is not null) await completion();
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var settled = sw.ElapsedMilliseconds;
        await Task.Delay(300);
        heartbeat.Stop();
        maxGap = Math.Max(maxGap, (long)Stopwatch.GetElapsedTime(last).TotalMilliseconds);
        return (sync, settled, maxGap);
    }

    private static GridViewColumnHeader? FindHeader(FolderView view, SortColumn column)
    {
        var name = column switch
        {
            SortColumn.Name => "NameColumn",
            SortColumn.Date => "DateColumn",
            SortColumn.Type => "TypeColumn",
            SortColumn.Size => "SizeColumn",
            SortColumn.Tags => "TagsColumn",
            _ => null,
        };
        if (name is null || view.FindName(name) is not GridViewColumn col) return null;
        var list = (ListView)view.FindName("List");
        return FindHeaderFor(list, col);
    }

    private static GridViewColumnHeader? FindHeaderFor(DependencyObject root, GridViewColumn col)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is GridViewColumnHeader h && ReferenceEquals(h.Column, col)) return h;
            if (FindHeaderFor(child, col) is { } found) return found;
        }
        return null;
    }

    private static Counters Snapshot(Counters c) => new()
    {
        SettingsChanged = c.SettingsChanged,
        ItemsChanged = c.ItemsChanged,
        ItemsReset = c.ItemsReset,
        ColumnCollectionChanged = c.ColumnCollectionChanged,
        ColumnWidthChanged = c.ColumnWidthChanged,
    };

    private static Counters Diff(Counters before, Counters after) => new()
    {
        SettingsChanged = after.SettingsChanged - before.SettingsChanged,
        ItemsChanged = after.ItemsChanged - before.ItemsChanged,
        ItemsReset = after.ItemsReset - before.ItemsReset,
        ColumnCollectionChanged = after.ColumnCollectionChanged - before.ColumnCollectionChanged,
        ColumnWidthChanged = after.ColumnWidthChanged - before.ColumnWidthChanged,
    };
}
