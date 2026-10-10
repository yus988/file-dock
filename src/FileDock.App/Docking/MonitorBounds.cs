using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace FileDock.App.Docking;

/// <summary>
/// 保存した位置のウィンドウが実在するモニターの上に出るかの判定（DESIGN 4.1）。
/// 仮想スクリーンの外接矩形ではなく、各モニターの作業領域で判定する（モニターの無い隙間に出さない）。
/// 座標は DIP。toDevice は DIP → 物理ピクセルの変換（メインウィンドウの CompositionTarget.TransformToDevice）。
/// </summary>
internal static class MonitorBounds
{
    /// <summary>タイトルバーがこれ以上見えていれば「掴める」とみなす（DIP）。</summary>
    private const double MinVisibleWidth = 120;
    private const double MinVisibleHeight = 20;

    /// <summary>ウィンドウのタイトルバーの帯が、どれかのモニターの作業領域に十分入っているか。</summary>
    public static bool IsTitleBarVisible(Rect window, Matrix toDevice)
    {
        var strip = new Rect(window.Left, window.Top, window.Width, WindowTitleBar.BarHeight);
        var rect = ToRect(strip, toDevice);
        var monitor = MonitorFromRect(ref rect, MonitorDefaultToNull);
        if (monitor == IntPtr.Zero || WorkAreaOf(monitor) is not { } work) return false;
        var visible = Rect.Intersect(new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top), work);
        return !visible.IsEmpty && visible.Width >= MinVisibleWidth * toDevice.M11 && visible.Height >= MinVisibleHeight * toDevice.M22;
    }

    /// <summary>その矩形に最も近いモニターの作業領域（DIP）。取れなければ null。</summary>
    public static Rect? NearestWorkArea(Rect window, Matrix toDevice)
    {
        var rect = ToRect(window, toDevice);
        var monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero || WorkAreaOf(monitor) is not { } work) return null;
        var fromDevice = toDevice;
        if (!fromDevice.HasInverse) return null;
        fromDevice.Invert();
        return new Rect(fromDevice.Transform(work.TopLeft), fromDevice.Transform(work.BottomRight));
    }

    /// <summary>矩形を作業領域の中へ寄せる（大きすぎれば縮める）。</summary>
    public static Rect ClampInto(Rect r, Rect work)
    {
        var width = Math.Min(r.Width, work.Width);
        var height = Math.Min(r.Height, work.Height);
        var left = Math.Clamp(r.Left, work.Left, Math.Max(work.Left, work.Right - width));
        var top = Math.Clamp(r.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Rect(left, top, width, height);
    }

    private static RECT ToRect(Rect dip, Matrix toDevice)
    {
        var tl = toDevice.Transform(dip.TopLeft);
        var br = toDevice.Transform(dip.BottomRight);
        return new RECT { Left = (int)Math.Round(tl.X), Top = (int)Math.Round(tl.Y), Right = (int)Math.Round(br.X), Bottom = (int)Math.Round(br.Y) };
    }

    private static Rect? WorkAreaOf(IntPtr monitor)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return null;
        var w = info.rcWork;
        return new Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
    }

    private const uint MonitorDefaultToNull = 0;
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
