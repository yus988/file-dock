namespace FileDock.App.Docking;

/// <summary>
/// ドッキングの木の操作（DESIGN 4.1）。UI に依存しない（テスト対象）。
/// 不変条件: 空のグループはルートにしか残さない。子が 1 つの分割は親へ畳む。分割の子に同じ向きの分割を置かない。
/// </summary>
public static class DockOperations
{
    /// <summary>ルートの端に分割するときの新しいグループの比率。</summary>
    public const double RootEdgeRatio = 0.3;

    public static void AddTab(DockGroup group, DockItem item, int index = -1, bool activate = true)
    {
        if (item.Group is not null) throw new InvalidOperationException($"{item} は既にグループに入っています。");
        if (index < 0 || index > group.ItemList.Count) index = group.ItemList.Count;
        group.ItemList.Insert(index, item);
        item.Group = group;
        if (activate || group.ActiveItem is null) group.ActiveItem = item;
    }

    /// <summary>アイテムを木から外す。空になったグループは消し、子が 1 つになった分割は親へ畳む。</summary>
    public static void Remove(DockLayout layout, DockItem item)
    {
        if (item.Group is not { } group) return;
        var index = group.ItemList.IndexOf(item);
        group.ItemList.RemoveAt(index);
        item.Group = null;
        if (ReferenceEquals(group.ActiveItem, item))
            group.ActiveItem = group.ItemList.Count == 0 ? null : group.ItemList[Math.Min(index, group.ItemList.Count - 1)];
        if (group.ItemList.Count == 0) RemoveNode(layout, group);
    }

    /// <summary>
    /// 木に入っていない（捨てた木の）グループからアイテムを外す。グループは畳まない（その木ごと捨てる前提）。
    /// 復元の途中で失敗したときに、パネルを入れ直せるようにする。
    /// </summary>
    public static void Detach(DockItem item)
    {
        if (item.Group is not { } group) return;
        var index = group.ItemList.IndexOf(item);
        if (index >= 0) group.ItemList.RemoveAt(index);
        item.Group = null;
        if (ReferenceEquals(group.ActiveItem, item))
            group.ActiveItem = group.ItemList.Count == 0 ? null : group.ItemList[Math.Min(Math.Max(index, 0), group.ItemList.Count - 1)];
    }

    /// <summary>
    /// group を閉じたときに代わりにアクティブにするグループ: 同じ分割の隣（前があれば前、無ければ次）の部分木で、
    /// group に最も近いグループ（フォルダ・タグのタブを含むものを優先）。分割に入っていなければ null。
    /// group を木から外す前に呼ぶ。
    /// </summary>
    public static DockGroup? NeighbourGroup(DockGroup group)
    {
        if (group.Parent is not { } parent) return null;
        var index = parent.ChildList.IndexOf(group);
        var before = index > 0;
        var sibling = before ? parent.ChildList[index - 1] : parent.ChildList.Count > 1 ? parent.ChildList[1] : null;
        if (sibling is null) return null;
        var groups = DockLayout.Enumerate(sibling).OfType<DockGroup>().ToList();
        if (before) groups.Reverse();
        return groups.FirstOrDefault(g => g.ItemList.Any(i => i.IsDocument)) ?? groups.FirstOrDefault();
    }

    /// <summary>ノードを木から外して畳む。ルートなら残す（空のグループとして）。</summary>
    internal static void RemoveNode(DockLayout layout, DockNode node)
    {
        if (node.Parent is not { } parent)
        {
            if (ReferenceEquals(layout.Root, node) && node is DockSplit) layout.Root = new DockGroup();
            return;
        }
        var index = parent.ChildList.IndexOf(node);
        var ratio = parent.RatioList[index];
        parent.ChildList.RemoveAt(index);
        parent.RatioList.RemoveAt(index);
        node.Parent = null;
        if (parent.ChildList.Count == 0)
        {
            RemoveNode(layout, parent);
            return;
        }
        // 空いた分は隣（前があれば前、無ければ次）へ返す。分割で半分にした相手に戻ることが多い
        parent.RatioList[index > 0 ? index - 1 : 0] += ratio;
        parent.Normalize();
        if (parent.ChildList.Count == 1) Collapse(layout, parent);
    }

    /// <summary>子が 1 つの分割を、その子で置き換える（同じ向きの分割になるなら親へ平らにする）。</summary>
    private static void Collapse(DockLayout layout, DockSplit split)
    {
        var child = split.ChildList[0];
        split.ChildList.Clear();
        split.RatioList.Clear();
        Replace(layout, split, child);
    }

    /// <summary>木の中の old を node で置き換える（比率は引き継ぐ）。同じ向きの分割が親子になる場合は平らにする。</summary>
    private static void Replace(DockLayout layout, DockNode old, DockNode node)
    {
        if (old.Parent is not { } parent)
        {
            old.Parent = null;
            layout.Root = node;
            return;
        }
        var index = parent.ChildList.IndexOf(old);
        var ratio = parent.RatioList[index];
        old.Parent = null;
        if (node is DockSplit s && s.Orientation == parent.Orientation)
        {
            parent.ChildList.RemoveAt(index);
            parent.RatioList.RemoveAt(index);
            s.Normalize();
            var children = s.ChildList.ToList();
            var ratios = s.RatioList.ToList();
            s.ChildList.Clear();
            s.RatioList.Clear();
            for (var i = 0; i < children.Count; i++) parent.Insert(index + i, children[i], ratios[i] * ratio);
            parent.Normalize();
            return;
        }
        parent.ChildList[index] = node;
        node.Parent = parent;
    }

    private static DockOrientation OrientationOf(DockSide side) =>
        side is DockSide.Left or DockSide.Right ? DockOrientation.Horizontal : DockOrientation.Vertical;

    private static bool IsBefore(DockSide side) => side is DockSide.Left or DockSide.Top;

    /// <summary>
    /// target の side 側に新しいグループ（item 1 つ）を作る。親の分割が同じ向きなら隣に挿入して target の幅を半分に分け、
    /// 違う向きなら target を新しい分割で包む（50:50）。item は木の外にあること。
    /// </summary>
    public static DockGroup SplitGroup(DockLayout layout, DockGroup target, DockItem item, DockSide side)
    {
        var group = new DockGroup();
        AddTab(group, item);
        var orientation = OrientationOf(side);
        var before = IsBefore(side);
        if (target.Parent is { } parent && parent.Orientation == orientation)
        {
            var index = parent.ChildList.IndexOf(target);
            var half = parent.RatioList[index] / 2;
            parent.RatioList[index] = half;
            parent.Insert(before ? index : index + 1, group, half);
            parent.Normalize();
            return group;
        }
        var split = new DockSplit(orientation);
        Replace(layout, target, split);
        split.Add(before ? group : target, 0.5);
        split.Add(before ? target : group, 0.5);
        return group;
    }

    /// <summary>ウィンドウ全体の端に新しいグループ（item 1 つ）を作る。ルートが空のグループならそこへ入れる。</summary>
    public static DockGroup SplitRoot(DockLayout layout, DockItem item, DockSide side, double ratio = RootEdgeRatio)
    {
        if (layout.Root is DockGroup { Items.Count: 0 } empty)
        {
            AddTab(empty, item);
            return empty;
        }
        ratio = Math.Clamp(ratio, 0.05, 0.95);
        var group = new DockGroup();
        AddTab(group, item);
        var orientation = OrientationOf(side);
        var before = IsBefore(side);
        if (layout.Root is DockSplit root && root.Orientation == orientation)
        {
            for (var i = 0; i < root.RatioList.Count; i++) root.RatioList[i] *= 1 - ratio;
            root.Insert(before ? 0 : root.ChildList.Count, group, ratio);
            root.Normalize();
            return group;
        }
        var old = layout.Root;
        var split = new DockSplit(orientation);
        layout.Root = split;
        split.Add(before ? group : old, before ? ratio : 1 - ratio);
        split.Add(before ? old : group, before ? 1 - ratio : ratio);
        return group;
    }

    /// <summary>ドロップしても何も変わらない組み合わせ（自分自身への落とし込みなど）。</summary>
    public static bool IsNoOp(DockLayout source, DockItem item, DockLayout destination, DockDropTarget target)
    {
        if (item.Group is not { } group) return true;
        var sameGroup = ReferenceEquals(target.Group, group);
        switch (target.Zone)
        {
            case DockZone.Tab:
                if (target.Group is null) return true;
                if (!sameGroup) return false;
                var index = group.ItemList.IndexOf(item);
                return target.TabIndex == index || target.TabIndex == index + 1 || (target.TabIndex < 0 && index == group.ItemList.Count - 1);
            case DockZone.Center:
                return target.Group is null || sameGroup;
            case DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom:
                return target.Group is null || (sameGroup && group.ItemList.Count == 1);
            case DockZone.RootLeft or DockZone.RootRight or DockZone.RootTop or DockZone.RootBottom:
                return ReferenceEquals(source, destination) && ReferenceEquals(source.Root, group) && group.ItemList.Count == 1;
            case DockZone.Float:
                return false;
        }
        return true;
    }

    /// <summary>
    /// item を source から外し、destination の target へ入れる（Float 以外）。変わらなければ false。
    /// 外したことで source が空になっても source は残る（ウィンドウを閉じるのは呼び出し側）。
    /// </summary>
    public static bool Move(DockLayout source, DockItem item, DockLayout destination, DockDropTarget target)
    {
        if (target.Zone == DockZone.Float) throw new ArgumentException("Float は Float() を使う", nameof(target));
        if (IsNoOp(source, item, destination, target)) return false;
        var group = item.Group!;
        switch (target.Zone)
        {
            case DockZone.Tab:
            {
                var to = target.Group!;
                if (ReferenceEquals(to, group))
                {
                    var from = group.ItemList.IndexOf(item);
                    var index = target.TabIndex < 0 ? group.ItemList.Count : target.TabIndex;
                    if (index > from) index--;
                    group.ItemList.RemoveAt(from);
                    group.ItemList.Insert(Math.Clamp(index, 0, group.ItemList.Count), item);
                    group.ActiveItem = item;
                    return true;
                }
                Remove(source, item);
                AddTab(to, item, target.TabIndex);
                return true;
            }
            case DockZone.Center:
                Remove(source, item);
                AddTab(target.Group!, item);
                return true;
            case DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom when target.Group!.ItemList.Count == 0:
                // 空のグループ（ルート）の端: 分割すると空のグループが残るので、そのグループへ入れる
                Remove(source, item);
                AddTab(target.Group!, item);
                return true;
            case DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom:
                Remove(source, item);
                SplitGroup(destination, target.Group!, item, DockDropTarget.SideOf(target.Zone));
                return true;
            default:
                Remove(source, item);
                SplitRoot(destination, item, DockDropTarget.SideOf(target.Zone));
                return true;
        }
    }

    /// <summary>item を木から外し、それだけを持つ新しいレイアウト（フローティングウィンドウ用）を返す。</summary>
    public static DockLayout Float(DockLayout source, DockItem item)
    {
        Remove(source, item);
        var group = new DockGroup();
        AddTab(group, item);
        return new DockLayout(group);
    }

    /// <summary>ノード列から木を組み立てる補助: 空のグループ・子の無い分割を除き、子 1 つの分割を畳み、同じ向きの入れ子を平らにする。</summary>
    internal static DockNode? Prune(DockNode node)
    {
        switch (node)
        {
            case DockGroup g:
                return g.ItemList.Count == 0 ? null : g;
            case DockSplit s:
            {
                var children = s.ChildList.ToList();
                var ratios = s.RatioList.ToList();
                s.ChildList.Clear();
                s.RatioList.Clear();
                for (var i = 0; i < children.Count; i++)
                {
                    children[i].Parent = null;
                    if (Prune(children[i]) is not { } kept) continue;
                    var ratio = i < ratios.Count ? ratios[i] : 1;
                    if (kept is DockSplit inner && inner.Orientation == s.Orientation)
                    {
                        inner.Normalize();
                        var innerChildren = inner.ChildList.ToList();
                        var innerRatios = inner.RatioList.ToList();
                        inner.ChildList.Clear();
                        inner.RatioList.Clear();
                        for (var k = 0; k < innerChildren.Count; k++) s.Add(innerChildren[k], innerRatios[k] * ratio);
                    }
                    else
                    {
                        s.Add(kept, ratio);
                    }
                }
                if (s.ChildList.Count == 0) return null;
                if (s.ChildList.Count == 1)
                {
                    var only = s.ChildList[0];
                    s.ChildList.Clear();
                    s.RatioList.Clear();
                    only.Parent = null;
                    return only;
                }
                s.Normalize();
                return s;
            }
        }
        return null;
    }
}
