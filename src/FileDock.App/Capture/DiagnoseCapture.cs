using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui の描画の確認（「一覧がマウスを載せるまで出ない」の調査用）:
/// tab:N = N 番目のフォルダのタブを手前に出す、
/// gotohidden:N:パス = N 番目のタブ（裏にあってもよい）をそのフォルダへ移動して読み込みを待つ、
/// autoscroll[:dy] = 中ボタンの自動スクロール（起点の印を出したまま、dy 下で 0.5 秒動かす）、
/// droptarget:名前 = その項目をドロップ先として強調、
/// selsizehold = ステータスバーの選択の合計を「計算中…」のまま止める、
/// diag:名前 = 待たずに（UpdateLayout を呼ばずに）レイアウトの未処理の要素と一覧の行の数を出し、
/// 画面に出ている絵（PrintWindow）と要素の木の絵（RenderTargetBitmap）の一覧の部分の差を出す。
/// </summary>
internal static class DiagnoseCapture
{
    private static int _uiaEvents;

    public static async Task<bool> TryApply(MainWindow window, FolderView active, string state, string output)
    {
        var lower = state.ToLowerInvariant();
        if (lower.StartsWith("tab:", StringComparison.Ordinal) && int.TryParse(lower[4..], out var n))
        {
            var views = window.Tabs.AllFolderViews;
            if (n >= 1 && n <= views.Count) window.Tabs.ActivateTab(views[n - 1]);
            return true;
        }
        if (lower.StartsWith("gotohidden:", StringComparison.Ordinal))
        {
            var parts = state["gotohidden:".Length..].Split(':', 2);
            var views = window.Tabs.AllFolderViews;
            if (parts.Length == 2 && int.TryParse(parts[0], out var t) && t >= 1 && t <= views.Count)
            {
                var view = views[t - 1];
                Console.Out.WriteLine($"gotohidden: タブ {t} 表示={view.IsVisible}");
                await view.NavigateTo(parts[1]);
                await view.ViewModel.WhenSorted;
                Console.Out.WriteLine($"gotohidden: {view.ViewModel.Items.Count:N0} 件");
            }
            return true;
        }
        if (lower.StartsWith("size:", StringComparison.Ordinal))
        {
            var wh = lower[5..].Split('x');
            if (wh.Length == 2 && double.TryParse(wh[0], out var sw) && double.TryParse(wh[1], out var sh))
            {
                window.Width = sw;
                window.Height = sh;
            }
            return true;
        }
        if (lower.StartsWith("theme:", StringComparison.Ordinal))
        {
            window.Services.UpdateSettings(s => s.Theme = lower[6..] == "dark" ? Core.Settings.AppTheme.Dark : Core.Settings.AppTheme.Light);
            return true;
        }
        if (lower.StartsWith("watchgoto:", StringComparison.Ordinal) || lower.StartsWith("watchsort:", StringComparison.Ordinal) || lower.StartsWith("watchtab:", StringComparison.Ordinal))
        {
            await WatchScreen(window, active, state);
            return true;
        }
        if (lower.StartsWith("sortby:", StringComparison.Ordinal) && Enum.TryParse<FileDock.App.ViewModels.SortColumn>(lower[7..], true, out var sortColumn))
        {
            active.ViewModel.SortBy(sortColumn);
            await active.ViewModel.WhenSorted;
            Console.Out.WriteLine($"sortby: {active.ViewModel.SortColumn} {(active.ViewModel.SortDescending ? "降順" : "昇順")}");
            return true;
        }
        if (lower == "selsizehold")
        {
            // ステータスバーの選択の合計を「計算中…」のまま止めて、選び直させる（途中経過の見た目の確認用）
            active.ViewModel.HoldSelectionSizeForCapture = true;
            active.ViewModel.SetSelection([.. active.ViewModel.SelectedItems]);
            return true;
        }
        if (lower.StartsWith("autoscroll", StringComparison.Ordinal))
        {
            // autoscroll[:dy] = 一覧の中央から中ボタンの自動スクロールを始め（押して離した状態）、起点から dy 下にマウスがあるとして 0.5 秒ぶん動かす
            var dy = lower.StartsWith("autoscroll:", StringComparison.Ordinal) && double.TryParse(lower[11..], out var v) ? v : 120;
            Console.Out.WriteLine($"autoscroll: {active.StartAutoScrollForCapture(new Vector(0, dy), 0.5)}");
            return true;
        }
        if (lower.StartsWith("droptarget:", StringComparison.Ordinal))
        {
            // ドラッグ中のドロップ先（フォルダ）の強調の見た目
            var name = state["droptarget:".Length..];
            var item = active.ViewModel.Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            if (item is not null) item.IsDropTarget = true;
            Console.Out.WriteLine($"droptarget: {(item is null ? "見つかりません" : item.Name)}");
            return true;
        }
        if (lower == "monitor")
        {
            StartMonitor(window, active);
            return true;
        }
        if (lower == "cloakonscreen")
        {
            // 画面の描画（DWM へ出た絵）を確かめるため、見えない（クローク）まま画面内へ移す。ユーザーには見えず、入力も受けない
            var hwnd = new WindowInteropHelper(window).Handle;
            var cloak = 1;
            _ = DwmSetWindowAttribute(hwnd, 13, ref cloak, sizeof(int));
            window.Left = SystemParameters.WorkArea.Left;
            window.Top = SystemParameters.WorkArea.Top;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(300);
            Console.Out.WriteLine("cloakonscreen: 画面内へ移しました（クローク）");
            return true;
        }
        if (lower == "uiaclient")
        {
            // UI オートメーションのクライアント（支援技術・入力補助など）が聞いている状態を作る。
            // 同じプロセスの UI スレッドから呼ぶと止まるので、別のスレッドから購読する
            var hwnd = new WindowInteropHelper(window).Handle;
            var ready = new TaskCompletionSource();
            var thread = new Thread(() =>
            {
                try
                {
                    var root = System.Windows.Automation.AutomationElement.FromHandle(hwnd);
                    System.Windows.Automation.Automation.AddStructureChangedEventHandler(root, System.Windows.Automation.TreeScope.Subtree, (_, _) => Interlocked.Increment(ref _uiaEvents));
                    System.Windows.Automation.Automation.AddAutomationPropertyChangedEventHandler(root, System.Windows.Automation.TreeScope.Subtree, (_, _) => Interlocked.Increment(ref _uiaEvents),
                        System.Windows.Automation.AutomationElement.NameProperty, System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"uiaclient: {ex.Message}");
                }
                ready.TrySetResult();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Console.Out.WriteLine("uiaclient: 購読しました");
            return true;
        }
        if (lower.StartsWith("diag:", StringComparison.Ordinal))
        {
            // ここでは UpdateLayout を呼ばない（未処理のレイアウトがあれば、そのまま数える）
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(300);
            Report(window, active, state[5..], output);
            return true;
        }
        return false;
    }

    /// <summary>
    /// 操作の後、画面に出た絵（PrintWindow）を別スレッドから 30 ms ごとに見て、一覧に行が出るまでの時間を出す
    /// （UI スレッドに何も投げないので、入力が来ないと描画が止まる種類の不具合も見える）。
    /// </summary>
    private static async Task WatchScreen(MainWindow window, FolderView active, string state)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var dpi = VisualTreeHelper.GetDpi(window);
        var list = (ListView)active.FindName("List");
        var origin = list.TransformToAncestor(window).Transform(new Point(0, 30));
        var clientOrigin = window.PointToScreen(new Point(0, 0));
        GetWindowRect(hwnd, out var wr);
        var rect = new Int32Rect((int)(clientOrigin.X - wr.Left + origin.X * dpi.DpiScaleX), (int)(clientOrigin.Y - wr.Top + origin.Y * dpi.DpiScaleY),
            (int)(Math.Min(300, list.ActualWidth) * dpi.DpiScaleX), (int)(Math.Min(200, list.ActualHeight - 30) * dpi.DpiScaleY));
        var samples = new List<(long Ms, string Sig)>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stop = false;
        var thread = new Thread(() =>
        {
            while (!stop && sw.ElapsedMilliseconds < 5000)
            {
                if (CaptureHwnd(hwnd) is { } bmp)
                {
                    var px = Pixels(bmp, rect.X, rect.Y, rect.Width, rect.Height);
                    // 行の文字の有無と中身の要約（色の合計）
                    long sum = 0;
                    var ink = 0;
                    for (var i = 0; i + 3 < px.Length; i += 4)
                    {
                        sum += px[i] + px[i + 1] * 3 + px[i + 2] * 7;
                        if (Math.Abs(px[i] - px[0]) + Math.Abs(px[i + 1] - px[1]) + Math.Abs(px[i + 2] - px[2]) > 60) ink++;
                    }
                    lock (samples) samples.Add((sw.ElapsedMilliseconds, $"ink={ink} sum={sum % 100000}"));
                }
                Thread.Sleep(30);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        long ready = -1;
        var arg = state[(state.IndexOf(':') + 1)..];
        if (state.StartsWith("watchgoto:", StringComparison.OrdinalIgnoreCase))
        {
            await active.NavigateTo(arg);
        }
        else if (state.StartsWith("watchsort:", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<FileDock.App.ViewModels.SortColumn>(arg, true, out var col))
        {
            active.ViewModel.SortBy(col);
            await active.ViewModel.WhenSorted;
        }
        else if (int.TryParse(arg, out var tab) && tab >= 1 && tab <= window.Tabs.AllFolderViews.Count)
        {
            window.Tabs.ActivateTab(window.Tabs.AllFolderViews[tab - 1]);
        }
        ready = sw.ElapsedMilliseconds;
        // ここから UI スレッドは何もしない（待つだけ）
        await Task.Run(() => thread.Join());
        stop = true;
        string? last = null;
        var lines = new List<string>();
        lock (samples)
        {
            foreach (var (ms, sig) in samples)
            {
                if (sig == last) continue;
                last = sig;
                lines.Add($"{ms}ms {sig}");
            }
        }
        Console.Out.WriteLine($"watch {state}: 項目の準備 {ready} ms / 画面の変化: {string.Join(" | ", lines)}");
    }

    private static int _layoutUpdated, _scrollChanged, _columnWidth, _normalRan, _backgroundRan;

    /// <summary>別スレッドから 500 ms ごとに、一覧のレイアウト・スクロール・列幅の変化の回数と、UI スレッドが仕事を受け付けているかを出す。</summary>
    private static void StartMonitor(MainWindow window, FolderView view)
    {
        var list = (ListView)view.FindName("List");
        list.LayoutUpdated += (_, _) => _layoutUpdated++;
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            _scrollChanged++;
            if (_scrollChanged % 200 == 1)
                Console.Out.WriteLine($"mon   ScrollChanged: offset {e.VerticalOffset:0.##} Δ{e.VerticalChange:0.##} extent {e.ExtentHeight:0.##} Δ{e.ExtentHeightChange:0.##} viewport {e.ViewportHeight:0.##} Δ{e.ViewportHeightChange:0.##} 幅Δ{e.ViewportWidthChange:0.##} 横Δ{e.ExtentWidthChange:0.##}");
        }));
        var grid = (GridView)view.FindName("Columns");
        var widthDescriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
        foreach (var c in grid.Columns) widthDescriptor.AddValueChanged(c, (_, _) =>
        {
            _columnWidth++;
            if (_columnWidth % 200 == 1) Console.Out.WriteLine($"mon   列幅: {string.Join(",", grid.Columns.Select(x => x.Width.ToString("0.#")))}");
        });
        var started = new Dictionary<DispatcherOperation, long>();
        var opWatch = System.Diagnostics.Stopwatch.StartNew();
        window.Dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = opWatch.ElapsedMilliseconds;
        window.Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out var t0)) return;
            var ms = opWatch.ElapsedMilliseconds - t0;
            if (ms < 200) return;
            var field = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var method = field?.GetValue(e.Operation) as Delegate;
            Console.Out.WriteLine($"mon   遅い処理 {ms} ms: {e.Operation.Priority} {method?.Method.DeclaringType?.FullName}.{method?.Method.Name} target={method?.Target?.GetType().FullName}");
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var thread = new Thread(() =>
        {
            while (sw.ElapsedMilliseconds < 60000)
            {
                window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _normalRan++);
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _backgroundRan++);
                Thread.Sleep(500);
                Console.Out.WriteLine($"mon {sw.ElapsedMilliseconds}ms: LayoutUpdated={_layoutUpdated} ScrollChanged={_scrollChanged} 列幅={_columnWidth} Normal={_normalRan} Background={_backgroundRan}");
            }
        }) { IsBackground = true };
        thread.Start();
    }

    private static void Report(MainWindow window, FolderView view, string label, string output)
    {
        var list = (ListView)view.FindName("List");
        int invalidMeasure = 0, invalidArrange = 0, rows = 0, shownRows = 0;
        void Walk(DependencyObject d)
        {
            if (d is UIElement u)
            {
                // 折りたたまれた要素（非表示のタブ・閉じた入力欄など）は測られないのが正常なので数えない
                if (!u.IsMeasureValid && u.IsVisible)
                {
                    invalidMeasure++;
                    if (invalidMeasure <= 5) Console.Out.WriteLine($"diag   未計測: {u.GetType().Name} {(u as FrameworkElement)?.Name} 親={VisualTreeHelper.GetParent(u)?.GetType().Name}");
                }
                if (!u.IsArrangeValid && u.IsVisible) invalidArrange++;
                if (u is ListViewItem item)
                {
                    rows++;
                    if (item.IsVisible && item.RenderSize.Height > 0) shownRows++;
                }
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(window);
        Console.Out.WriteLine($"diag {label}: 表示={view.IsVisible} 件数={list.Items.Count:N0} 行の要素={rows} 表示中の行={shownRows} "
                              + $"未計測={invalidMeasure} 未配置={invalidArrange} 一覧 {list.ActualWidth:0}x{list.ActualHeight:0} UIA通知={_uiaEvents}");

        // 画面の絵（DWM が持つウィンドウの中身）と要素の木の絵を比べる
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !view.IsVisible) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        var screen = CaptureHwnd(hwnd);
        if (screen is null)
        {
            Console.Out.WriteLine($"diag {label}: PrintWindow に失敗");
            return;
        }
        var origin = list.TransformToAncestor(window).Transform(new Point(0, 0));
        var clientOrigin = window.PointToScreen(new Point(0, 0));
        GetWindowRect(hwnd, out var wr);
        var x0 = (int)(clientOrigin.X - wr.Left + origin.X * dpi.DpiScaleX);
        var y0 = (int)(clientOrigin.Y - wr.Top + origin.Y * dpi.DpiScaleY);
        var w = (int)(list.ActualWidth * dpi.DpiScaleX);
        var h = (int)(list.ActualHeight * dpi.DpiScaleY);

        var rtb = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(list), null, new Rect(0, 0, list.ActualWidth, list.ActualHeight));
        rtb.Render(visual);

        var a = Pixels(screen, x0, y0, w, h);
        var b = Pixels(rtb, 0, 0, w, h);
        long diff = 0;
        for (var i = 0; i + 3 < a.Length && i + 3 < b.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 48) diff++;
        Console.Out.WriteLine($"diag {label}: 画面と要素の木の差 {diff * 100.0 / Math.Max(1, w * h):0.0}% ({diff} px / {w}x{h})");
        SavePng(new CroppedBitmap(screen, new Int32Rect(Math.Max(0, x0), Math.Max(0, y0), Math.Min(w, screen.PixelWidth - x0), Math.Min(h, screen.PixelHeight - y0))),
            Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + $"-{label}-screen.png"));
        SavePng(screen, Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + $"-{label}-window.png"));
        SavePng(rtb, Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + $"-{label}-tree.png"));
    }

    private static byte[] Pixels(BitmapSource source, int x, int y, int w, int h)
    {
        x = Math.Clamp(x, 0, source.PixelWidth - 1);
        y = Math.Clamp(y, 0, source.PixelHeight - 1);
        w = Math.Min(w, source.PixelWidth - x);
        h = Math.Min(h, source.PixelHeight - y);
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var buffer = new byte[w * h * 4];
        converted.CopyPixels(new Int32Rect(x, y, w, h), buffer, w * 4, 0);
        return buffer;
    }

    private static void SavePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static BitmapSource? CaptureHwnd(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return null;
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var old = SelectObject(memDc, bitmap);
        try
        {
            // PW_RENDERFULLCONTENT: DWM が合成に使うウィンドウの中身（画面外のウィンドウでも取れる）
            if (!PrintWindow(hwnd, memDc, 2)) return null;
            return Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
}
