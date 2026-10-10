namespace FileDock.App.Docking;

/// <summary>
/// 木の外にある新しいアイテムを行き先に置く（パネル項目のドラッグで開く、DESIGN 4.1）。UI に依存しない（テスト対象）。
/// 行き先の解釈はタブの移動（DockOperations.Move）と同じ。元のグループが無いので「何も変わらない」組み合わせは無い。
/// </summary>
public static class DockPlacement
{
    /// <summary>その行き先に新しいアイテムを置けるか（グループが要る行き先でグループが無ければ false。Float は呼び出し側で扱う）。</summary>
    public static bool CanPlace(DockDropTarget target) => target.Zone switch
    {
        DockZone.Tab or DockZone.Center or DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom => target.Group is not null,
        DockZone.RootLeft or DockZone.RootRight or DockZone.RootTop or DockZone.RootBottom => true,
        _ => false,
    };

    /// <summary>
    /// item（木の外）を layout の target へ入れ、入ったグループを返す。置けなければ null（木は変えない）。
    /// Float は FloatNew を使う。
    /// </summary>
    public static DockGroup? Place(DockLayout layout, DockItem item, DockDropTarget target)
    {
        if (item.Group is not null) throw new InvalidOperationException($"{item} は既にグループに入っています。");
        if (target.Zone == DockZone.Float) throw new ArgumentException("Float は FloatNew() を使う", nameof(target));
        if (!CanPlace(target)) return null;
        if (target.Group is { } g && !layout.Contains(g)) return null;
        switch (target.Zone)
        {
            case DockZone.Tab:
                DockOperations.AddTab(target.Group!, item, target.TabIndex);
                return target.Group;
            case DockZone.Center:
                DockOperations.AddTab(target.Group!, item);
                return target.Group;
            case DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom when target.Group!.Items.Count == 0:
                // 空のグループ（ルート）の端: 分割すると空のグループが残るので、そのグループへ入れる（Move と同じ）
                DockOperations.AddTab(target.Group!, item);
                return target.Group;
            case DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom:
                return DockOperations.SplitGroup(layout, target.Group!, item, DockDropTarget.SideOf(target.Zone));
            default:
                return DockOperations.SplitRoot(layout, item, DockDropTarget.SideOf(target.Zone));
        }
    }

    /// <summary>item（木の外）だけを持つ新しいレイアウト（フローティングウィンドウ用）。</summary>
    public static DockLayout FloatNew(DockItem item)
    {
        if (item.Group is not null) throw new InvalidOperationException($"{item} は既にグループに入っています。");
        var group = new DockGroup();
        DockOperations.AddTab(group, item);
        return new DockLayout(group);
    }
}
