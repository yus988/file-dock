using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using FileDock.App.Docking;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui の枠のドラッグの計測（DESIGN 4.1 / 6）:
/// resizesteps[:N[:x:y:w:h]] = 左の辺のドラッグを模して、WM_ENTERSIZEMOVE → SetWindowPos を N 段（前半で縮め、後半で戻す。1 段 10 px）→ WM_EXITSIZEMOVE を送り、
/// 1 段ごとに、WM_SIZE から LayoutUpdated まで（WPF は WM_SIZE の中で同期に並べ直し、ScrollChanged などから起きた並べ直しもその中で済む。
/// LayoutUpdated は 1 段に 1 回）と、
/// SetWindowPos 全体（描画と DWM との同期を含む）の時間を出す。マウスは使わない。
/// x:y:w:h（物理ピクセル）を渡すと先にその位置へ置く（画面に出す場合の置き場所は呼び出し側が決める）。
/// resizerate[:N[:x:y:w:h]] = 同じく左の辺のドラッグを、実際のループと同じ WM_SIZING → SetWindowPos で約 60 Hz に N 段送り、
/// 実際に大きさが変わった回数（WM_SIZE）を 1 秒あたりで出す（ResizeThrottle の間引きの確認）。止まった後にタイマーで最後の矩形へ追いつくことと、
/// 間隔内に WM_EXITSIZEMOVE を送ったときに最後の矩形がすぐ当たることも確かめる。
/// </summary>
internal static class ResizeCapture
{
    private const int WmSize = 0x0005;
    private const int WmSizing = 0x0214;
    private const int WmszLeft = 1;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int StepPixels = 10;

    public static async Task<bool> TryApply(MainWindow window, string state)
    {
        var parts = state.ToLowerInvariant().Split(':');
        if (parts[0] is not ("resizesteps" or "resizerate")) return false;
        var steps = parts.Length >= 2 && int.TryParse(parts[1], out var n) && n >= 2 ? n : parts[0] == "resizerate" ? 120 : 20;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (parts.Length == 6 && TryInt(parts[2], out var x0) && TryInt(parts[3], out var y0) && TryInt(parts[4], out var w0) && TryInt(parts[5], out var h0))
        {
            SetWindowPos(hwnd, IntPtr.Zero, x0, y0, w0, h0, SwpNoZOrder | SwpNoActivate);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(500);
        }
        if (!GetWindowRect(hwnd, out var rc)) return true;

        // 起動直後の読み込み（アイコン・サムネイル）が落ち着くのを待つ
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(1500);
        if (parts[0] == "resizerate")
        {
            await MeasureRate(window, hwnd, rc, steps);
            return true;
        }

        long sizeAt = 0, firstLayout = 0;
        var source = HwndSource.FromHwnd(hwnd);
        HwndSourceHook hook = (IntPtr _, int msg, IntPtr _, IntPtr _, ref bool _) =>
        {
            if (msg == WmSize) sizeAt = Stopwatch.GetTimestamp();
            return IntPtr.Zero;
        };
        EventHandler onLayout = (_, _) =>
        {
            if (sizeAt != 0 && firstLayout == 0) firstLayout = Stopwatch.GetTimestamp();
        };
        source?.AddHook(hook);
        window.LayoutUpdated += onLayout;
        var toLayout = new List<double>();
        var setPos = new List<double>();
        try
        {
            SendMessage(hwnd, WmEnterSizeMove, IntPtr.Zero, IntPtr.Zero);
            var left = rc.Left;
            var width = rc.Right - rc.Left;
            for (var i = 0; i < steps; i++)
            {
                var d = i < steps / 2 ? StepPixels : -StepPixels;
                left += d;
                width -= d;
                sizeAt = firstLayout = 0;
                var start = Stopwatch.GetTimestamp();
                SetWindowPos(hwnd, IntPtr.Zero, left, rc.Top, width, rc.Bottom - rc.Top, SwpNoZOrder | SwpNoActivate);
                setPos.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (sizeAt != 0 && firstLayout != 0) toLayout.Add(Stopwatch.GetElapsedTime(sizeAt, firstLayout).TotalMilliseconds);
                // マウスのドラッグと同じくらいの間隔（1 フレーム）を置く
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                await Task.Delay(16);
            }
        }
        finally
        {
            SendMessage(hwnd, WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
            window.LayoutUpdated -= onLayout;
            source?.RemoveHook(hook);
        }
        Console.Out.WriteLine($"resizesteps: {steps} 段 / WM_SIZE→LayoutUpdated {Summary(toLayout)} / SetWindowPos 全体 {Summary(setPos)}");
        Console.Out.WriteLine($"resizesteps: 各段（WM_SIZE→LayoutUpdated, ms）{string.Join(" ", toLayout.Select(v => v.ToString("0.0", CultureInfo.InvariantCulture)))}");
        return true;
    }

    /// <summary>resizerate: 約 60 Hz で WM_SIZING → SetWindowPos を送り、実際に大きさが変わった回数と最後の矩形を確かめる。</summary>
    private static async Task MeasureRate(MainWindow window, IntPtr hwnd, RECT rc, int steps)
    {
        var sizes = 0;
        var source = HwndSource.FromHwnd(hwnd);
        HwndSourceHook hook = (IntPtr _, int msg, IntPtr _, IntPtr _, ref bool _) =>
        {
            if (msg == WmSize) sizes++;
            return IntPtr.Zero;
        };
        source?.AddHook(hook);
        var left = rc.Left;
        var height = rc.Bottom - rc.Top;
        var requested = rc;
        void Step(int d)
        {
            left += d;
            // 実際のループと同じく、WM_SIZING で矩形を渡してから SetWindowPos する
            requested = new RECT { Left = left, Top = rc.Top, Right = rc.Right, Bottom = rc.Top + height };
            var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<RECT>());
            try
            {
                Marshal.StructureToPtr(requested, buffer, false);
                SendMessage(hwnd, WmSizing, (IntPtr)WmszLeft, buffer);
                requested = Marshal.PtrToStructure<RECT>(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            SetWindowPos(hwnd, IntPtr.Zero, requested.Left, requested.Top, requested.Right - requested.Left, requested.Bottom - requested.Top, SwpNoZOrder | SwpNoActivate);
        }

        const double frameMs = 1000.0 / 60;
        var exitBurst = Math.Min(3, steps);
        try
        {
            SendMessage(hwnd, WmEnterSizeMove, IntPtr.Zero, IntPtr.Zero);
            // 1) 約 60 Hz で縮めて戻す（2 px ずつ）。遅れたら待たずに次を送り、平均で 60 Hz に合わせる
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < steps; i++)
            {
                Step(i < steps / 2 ? 2 : -2);
                var wait = (i + 1) * frameMs - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (wait >= 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
                else await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            var applied = sizes;
            var lastBeforeIdle = requested;
            // 2) マウスが止まった状態: タイマーで最後の矩形へ追いつくか
            await Task.Delay(ResizeThrottle.Interval * 3);
            GetWindowRect(hwnd, out var idle);
            Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"resizerate: {steps} 段を {elapsed:0.00} 秒で送信（{steps / elapsed:0.0} 段/秒）→ 大きさの変更 {applied} 回（{applied / elapsed:0.0} 回/秒、間隔 {ResizeThrottle.Interval.TotalMilliseconds:0} ms）"));
            Console.Out.WriteLine($"resizerate: 止まった後の矩形 {Format(idle)} / 最後の要求 {Format(lastBeforeIdle)} → {(Same(idle, lastBeforeIdle) ? "一致" : "不一致")}");
            // 3) 間隔内に数段送ってすぐ WM_EXITSIZEMOVE（離した瞬間）
            sizes = 0;
            for (var i = 0; i < exitBurst; i++) Step(-2);
            var beforeExit = sizes;
            SendMessage(hwnd, WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
            GetWindowRect(hwnd, out var final);
            Console.Out.WriteLine($"resizerate: 離す直前に {exitBurst} 段（その場で変わったのは {beforeExit} 回）→ 離した直後の矩形 {Format(final)} / 最後の要求 {Format(requested)} → {(Same(final, requested) ? "一致" : "不一致")}");
        }
        finally
        {
            // 例外で抜けたときもループを閉じる（2 回目の WM_EXITSIZEMOVE は InteractiveResize 側で何もしない）
            SendMessage(hwnd, WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
            source?.RemoveHook(hook);
        }
    }

    private static bool Same(RECT a, RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    private static string Format(RECT r) => $"({r.Left},{r.Top})-({r.Right},{r.Bottom})";

    private static bool TryInt(string s, out int value) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static string Summary(List<double> values)
    {
        if (values.Count == 0) return "なし";
        var sorted = values.OrderBy(v => v).ToList();
        return string.Create(CultureInfo.InvariantCulture, $"平均 {values.Average():0.00} ms / 中央 {sorted[sorted.Count / 2]:0.00} ms / 最大 {sorted[^1]:0.00} ms");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
