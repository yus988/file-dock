using System.Windows;
using FileDock.App.Services;

namespace FileDock.App.Docking;

/// <summary>パネル項目のドラッグで開く新しいタブの配置（DESIGN 4.1）。</summary>
internal sealed partial class DockManager
{
    /// <summary>
    /// 木の外の新しいアイテムを行き先へ置く（Float ならその位置に新しいフローティングウィンドウ）。置けなければ false（木は変えない）。
    /// screenPoint は物理ピクセルのスクリーン座標（Float のときだけ使う）。
    /// </summary>
    public bool DropNew(DockItem item, DockDropTarget target, DockLayout? targetLayout, Point screenPoint)
    {
        if (item.Group is not null) return false;
        try
        {
            if (target.Zone == DockZone.Float)
            {
                var dip = ToDip(screenPoint);
                var size = SizeOf(item);
                OpenFloating(DockPlacement.FloatNew(item), KeepReachable(new Rect(dip.X - 60, dip.Y - 12, size.Width, size.Height)));
                NotifyChanged();
                Activate(item, focus: true);
                return true;
            }
            if (targetLayout is null || !Layouts.Contains(targetLayout)) return false;
            if (DockPlacement.Place(targetLayout, item, target) is null) return false;
            NotifyChanged();
            Activate(item, focus: true);
            // 別のウィンドウ（フローティング）に置いたら、そのウィンドウを前面へ
            if (WindowOf(item) is { IsActive: false, ShowActivated: true } w)
            {
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate();
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("パネル項目のタブを開けませんでした", ex);
            if (LayoutOf(item) is { } layout) DockOperations.Remove(layout, item);
            else DockOperations.Detach(item);
            NotifyChanged();
            return false;
        }
    }

    /// <summary>
    /// 新しい・動かしたフローティングウィンドウのタイトルバーがどのモニターの作業領域にも載らなければ（タスクバーの上で離したなど）、
    /// 最寄りの作業領域へ寄せる（DIP）。フローティングウィンドウはタスクバーにも Alt+Tab にも出ないので、見えない所に置くと戻せない。
    /// メインウィンドウ自体が画面外（キャプチャモード）ならそのまま。
    /// </summary>
    internal Rect KeepReachable(Rect r)
    {
        var toDevice = PresentationSource.FromVisual(_mainWindow)?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
        var main = new Rect(_mainWindow.Left, _mainWindow.Top, Math.Max(_mainWindow.ActualWidth, 1), Math.Max(_mainWindow.ActualHeight, 1));
        if (!MonitorBounds.IsTitleBarVisible(main, toDevice)) return r;
        if (MonitorBounds.IsTitleBarVisible(r, toDevice)) return r;
        return MonitorBounds.NearestWorkArea(r, toDevice) is { } work ? MonitorBounds.ClampInto(r, work) : r;
    }
}
