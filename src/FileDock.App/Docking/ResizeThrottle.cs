using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FileDock.App.Docking;

/// <summary>
/// 枠のドラッグ中（WM_ENTERSIZEMOVE〜WM_EXITSIZEMOVE のうち WM_SIZING が来たもの）の大きさの変更を、Interval に 1 回にまとめる（DESIGN 4.1）。
/// WPF は 1 段ごとに描画と DWM との同期を待つ（1 段 ≈ 50 ms）ので、マウスの動きのたびに変えると左・上の辺で位置がぶれて見える。
/// 間隔内の変更は WM_WINDOWPOSCHANGING で止めて（位置も大きさも変えない）最後の矩形を覚え、間隔が来たらタイマーで SetWindowPos する
/// （マウスが止まっても追いつく）。WM_EXITSIZEMOVE では残りをすぐ当てる。移動だけのドラッグ（WM_SIZING が来ない）は止めない。
/// </summary>
internal sealed class ResizeThrottle
{
    /// <summary>枠のドラッグ中に大きさを変える間隔（約 14 回/秒）。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(70);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private readonly IntPtr _hwnd;
    private readonly DispatcherTimer _timer;
    private bool _inLoop;
    private bool _sizing;
    private bool _applying;
    private long _lastApplied;
    private uint _dpi;
    private RECT? _pending;

    public ResizeThrottle(IntPtr hwnd, Dispatcher dispatcher)
    {
        _hwnd = hwnd;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _timer.Tick += (_, _) => ApplyPending();
    }

    public void EnterSizeMove()
    {
        _inLoop = true;
        _sizing = false;
        _lastApplied = 0;
        _pending = null;
        _dpi = GetDpiForWindow(_hwnd);
    }

    /// <summary>WM_SIZING（枠のドラッグ。キーボードでのサイズ変更を含む）。移動だけのループでは来ない。</summary>
    public void Sizing() => _sizing = true;

    public void ExitSizeMove()
    {
        ApplyPending();
        _inLoop = false;
        _sizing = false;
    }

    /// <summary>WM_WINDOWPOSCHANGING。間隔内の大きさの変更なら、位置・大きさを変えないように書き換えて覚えておく。</summary>
    public void WindowPosChanging(IntPtr lParam)
    {
        if (!_inLoop || !_sizing || _applying) return;
        var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
        if ((pos.flags & SwpNoSize) != 0 || !GetWindowRect(_hwnd, out var current)) return;
        var left = (pos.flags & SwpNoMove) != 0 ? current.Left : pos.x;
        var top = (pos.flags & SwpNoMove) != 0 ? current.Top : pos.y;
        var target = new RECT { Left = left, Top = top, Right = left + pos.cx, Bottom = top + pos.cy };
        var now = Stopwatch.GetTimestamp();
        var dpi = GetDpiForWindow(_hwnd);
        // 大きさが変わらない（移動だけ）、モニターをまたいで DPI が変わった（WM_DPICHANGED の推奨矩形）、間隔が過ぎた → そのまま通す
        var sameSize = pos.cx == current.Right - current.Left && pos.cy == current.Bottom - current.Top;
        if (sameSize || dpi != _dpi || _lastApplied == 0 || Stopwatch.GetElapsedTime(_lastApplied, now) >= Interval)
        {
            _dpi = dpi;
            _pending = null;
            _timer.Stop();
            if (!sameSize) _lastApplied = now;
            return;
        }
        _pending = target;
        pos.flags |= SwpNoSize | SwpNoMove;
        Marshal.StructureToPtr(pos, lParam, false);
        if (!_timer.IsEnabled)
        {
            _timer.Interval = Interval - Stopwatch.GetElapsedTime(_lastApplied, now);
            _timer.Start();
        }
    }

    private void ApplyPending()
    {
        _timer.Stop();
        if (_pending is not { } r) return;
        _pending = null;
        _lastApplied = Stopwatch.GetTimestamp();
        _applying = true;
        try
        {
            SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SwpNoZOrder | SwpNoActivate);
        }
        finally
        {
            _applying = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
