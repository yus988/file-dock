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
                OpenFloating(DockPlacement.FloatNew(item), new Rect(dip.X - 60, dip.Y - 12, size.Width, size.Height));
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
}
