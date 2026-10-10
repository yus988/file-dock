using System.Globalization;
using System.Windows;
using FileDock.App.Docking;
using FileDock.App.ViewModels;
using FileDock.App.Workspace;

namespace FileDock.App.Tests;

public class DockOperationsTests
{
    private static DockItem Item(string id) => new(id, DockItemKind.Folder);

    private static DockGroup Group(params DockItem[] items)
    {
        var g = new DockGroup();
        foreach (var i in items) DockOperations.AddTab(g, i, activate: false);
        return g;
    }

    /// <summary>木を短い文字列にする: H[...] / V[...] は分割（比率は % で）、(a b) はグループ（* はアクティブ）。</summary>
    private static string Describe(DockNode node)
    {
        if (node is DockSplit s)
        {
            var parts = s.Children.Select((c, i) => $"{Describe(c)}:{Math.Round(s.Ratios[i] * 100).ToString(CultureInfo.InvariantCulture)}");
            return $"{(s.Orientation == DockOrientation.Horizontal ? "H" : "V")}[{string.Join(",", parts)}]";
        }
        var g = (DockGroup)node;
        return "(" + string.Join(" ", g.Items.Select(i => ReferenceEquals(i, g.ActiveItem) ? i.Id + "*" : i.Id)) + ")";
    }

    private static void AssertParents(DockLayout layout)
    {
        Assert.Null(layout.Root.Parent);
        foreach (var node in DockLayout.Enumerate(layout.Root))
        {
            if (node is DockSplit s)
            {
                Assert.True(s.Children.Count >= 2, "子が 1 つ以下の分割が残っている");
                Assert.Equal(s.Children.Count, s.Ratios.Count);
                Assert.Equal(1.0, s.Ratios.Sum(), 6);
                foreach (var c in s.Children)
                {
                    Assert.Same(s, c.Parent);
                    Assert.False(c is DockSplit cs && cs.Orientation == s.Orientation, "同じ向きの分割が入れ子になっている");
                    Assert.False(c is DockGroup { Items.Count: 0 }, "ルート以外に空のグループが残っている");
                }
            }
            else if (node is DockGroup g)
            {
                foreach (var i in g.Items) Assert.Same(g, i.Group);
            }
        }
    }

    [Fact]
    public void Move_EdgeOfEmptyRootGroup_AddsIntoItInsteadOfSplitting()
    {
        var empty = new DockLayout();
        var a = Item("a");
        var floating = new DockLayout(Group(a));
        Assert.True(DockOperations.Move(floating, a, empty, new DockDropTarget(DockZone.Left, (DockGroup)empty.Root)));
        Assert.Equal("(a*)", Describe(empty.Root));
        AssertParents(empty);
    }

    [Fact]
    public void NeighbourGroup_PrefersAdjacentSiblingWithDocuments()
    {
        var a = Item("a");
        var b = Item("b");
        var d = Item("d");
        var layout = new DockLayout(Group(a, b));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));
        DockOperations.SplitGroup(layout, b.Group!, d, DockSide.Right);
        Assert.Same(a.Group, DockOperations.NeighbourGroup(b.Group!));
        Assert.Same(b.Group, DockOperations.NeighbourGroup(d.Group!));
        Assert.Same(b.Group, DockOperations.NeighbourGroup(a.Group!));
        Assert.Null(DockOperations.NeighbourGroup(new DockGroup()));
    }

    [Fact]
    public void Detach_ReleasesItemFromDiscardedTree()
    {
        var panel = new DockItem("panel", DockItemKind.Panel);
        var other = Item("x");
        var orphan = Group(panel, other);
        DockOperations.Detach(panel);
        Assert.Null(panel.Group);
        Assert.Equal([other], orphan.Items);
        var layout = new DockLayout();
        DockOperations.AddTab((DockGroup)layout.Root, panel); // 入れ直せる
        Assert.Same(layout.Root, panel.Group);
    }

    [Fact]
    public void SplitGroup_InGroupWithoutParent_WrapsInNewSplit()
    {
        var a = Item("a");
        var b = Item("b");
        var g = Group(a, b);
        var layout = new DockLayout(g);

        Assert.True(DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, g)));

        Assert.Equal("H[(a*):50,(b*):50]", Describe(layout.Root));
        AssertParents(layout);
    }

    [Fact]
    public void Split_SameOrientation_InsertsNextToTargetAndHalvesIt()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var layout = new DockLayout(Group(a, c));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Right, a.Group));
        // [a | c] の a の右に b → [a | b | c]、a の幅を半分に分ける
        var extra = Item("b");
        DockOperations.SplitGroup(layout, a.Group!, extra, DockSide.Right);

        Assert.Equal("H[(a*):25,(b*):25,(c*):50]", Describe(layout.Root));
        AssertParents(layout);
    }

    [Fact]
    public void Split_DifferentOrientation_WrapsTargetInNewSplit()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var layout = new DockLayout(Group(a, b, c));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Bottom, b.Group));

        Assert.Equal("H[(a*):50,V[(b*):50,(c*):50]:50]", Describe(layout.Root));
        AssertParents(layout);
    }

    [Fact]
    public void Split_LeftAndTop_PutNewGroupBefore()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var layout = new DockLayout(Group(a, b, c));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Left, a.Group));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Top, a.Group));

        Assert.Equal("H[(b*):50,V[(c*):50,(a*):50]:50]", Describe(layout.Root));
        AssertParents(layout);
    }

    [Fact]
    public void Remove_LastItem_RemovesGroupAndCollapsesSplit()
    {
        var a = Item("a");
        var b = Item("b");
        var layout = new DockLayout(Group(a, b));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));

        DockOperations.Remove(layout, b);

        Assert.Equal("(a*)", Describe(layout.Root));
        Assert.Null(b.Group);
        AssertParents(layout);
    }

    [Fact]
    public void Remove_CollapseFlattensIntoSameOrientationGrandparent()
    {
        // H[a, V[b, H[c, d]]] から b を消す → V が畳まれて H[c, d] が親の H に平らに入る
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var d = Item("d");
        var layout = new DockLayout(Group(a, b, c, d));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Bottom, b.Group));
        DockOperations.Move(layout, d, layout, new DockDropTarget(DockZone.Right, c.Group));
        Assert.Equal("H[(a*):50,V[(b*):50,H[(c*):50,(d*):50]:50]:50]", Describe(layout.Root));

        DockOperations.Remove(layout, b);

        Assert.Equal("H[(a*):50,(c*):25,(d*):25]", Describe(layout.Root));
        AssertParents(layout);
    }

    [Fact]
    public void Remove_RootGroupKeepsEmptyRoot()
    {
        var a = Item("a");
        var layout = new DockLayout(Group(a));
        DockOperations.Remove(layout, a);
        Assert.True(layout.IsEmpty);
        Assert.Equal("()", Describe(layout.Root));
    }

    [Fact]
    public void Remove_ActiveItem_ActivatesNeighbor()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var g = Group(a, b, c);
        g.ActiveItem = b;
        var layout = new DockLayout(g);
        DockOperations.Remove(layout, b);
        Assert.Same(c, g.ActiveItem);
        DockOperations.Remove(layout, c);
        Assert.Same(a, g.ActiveItem);
    }

    [Fact]
    public void Move_BetweenGroups_AsTabAndCenter()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var layout = new DockLayout(Group(a, b, c));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Right, a.Group));
        var left = a.Group!;
        var right = c.Group!;

        Assert.True(DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Tab, left, 1)));
        Assert.Equal("(a c* b)", Describe(layout.Root));

        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Bottom, left));
        Assert.True(DockOperations.Move(layout, a, layout, new DockDropTarget(DockZone.Center, b.Group)));
        Assert.Equal("V[(c*):50,(b a*):50]", Describe(layout.Root));
        Assert.NotSame(right, c.Group);
        AssertParents(layout);
    }

    [Fact]
    public void Move_ReorderWithinGroup()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var g = Group(a, b, c);
        var layout = new DockLayout(g);

        Assert.True(DockOperations.Move(layout, a, layout, new DockDropTarget(DockZone.Tab, g, 3)));
        Assert.Equal("(b c a*)", Describe(layout.Root));
        Assert.True(DockOperations.Move(layout, a, layout, new DockDropTarget(DockZone.Tab, g, 0)));
        Assert.Equal("(a* b c)", Describe(layout.Root));
    }

    [Fact]
    public void Move_OwnGroup_NoOps()
    {
        var a = Item("a");
        var b = Item("b");
        var g = Group(a, b);
        var single = Item("s");
        var layout = new DockLayout(g);
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, g));
        var bGroup = b.Group!;
        var before = Describe(layout.Root);

        // 1 タブしか無いグループを自分自身の端・中央へ
        Assert.False(DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Left, bGroup)));
        Assert.False(DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Center, bGroup)));
        // タブ帯の同じ位置（自分の前後）
        Assert.False(DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Tab, bGroup, 0)));
        Assert.False(DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Tab, bGroup, 1)));
        Assert.Equal(before, Describe(layout.Root));

        // 1 タブだけのルートのグループをルートの端へ
        var lone = new DockLayout(Group(single));
        Assert.False(DockOperations.Move(lone, single, lone, new DockDropTarget(DockZone.RootLeft)));
        Assert.Equal("(s*)", Describe(lone.Root));
    }

    [Fact]
    public void Move_EdgeOfOwnGroupWithSeveralTabs_Splits()
    {
        var a = Item("a");
        var b = Item("b");
        var g = Group(a, b);
        var layout = new DockLayout(g);
        Assert.True(DockOperations.Move(layout, a, layout, new DockDropTarget(DockZone.Bottom, g)));
        Assert.Equal("V[(b*):50,(a*):50]", Describe(layout.Root));
    }

    [Fact]
    public void RootEdge_SameAndDifferentOrientation()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var d = Item("d");
        var layout = new DockLayout(Group(a, b, c, d));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));
        Assert.Equal("H[(a* c d):50,(b*):50]", Describe(layout.Root));

        // ルートと違う向き: ルートを包む（30%）
        Assert.True(DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.RootBottom)));
        Assert.Equal("V[H[(a* d):50,(b*):50]:70,(c*):30]", Describe(layout.Root));

        // ルートと同じ向き: 先頭へ挿入し、既存を 70% に縮める
        Assert.True(DockOperations.Move(layout, d, layout, new DockDropTarget(DockZone.RootTop)));
        Assert.Equal("V[(d*):30,H[(a*):50,(b*):50]:49,(c*):21]", Describe(layout.Root));
        AssertParents(layout);
    }

    [Fact]
    public void RootEdge_EmptyRootTakesItem()
    {
        var layout = new DockLayout();
        var a = Item("a");
        DockOperations.SplitRoot(layout, a, DockSide.Right, 0.78);
        Assert.Equal("(a*)", Describe(layout.Root));
    }

    [Fact]
    public void Move_BetweenLayouts_SourceBecomesEmpty()
    {
        var a = Item("a");
        var f = Item("f");
        var main = new DockLayout(Group(a));
        var floating = new DockLayout(Group(f));

        Assert.True(DockOperations.Move(floating, f, main, new DockDropTarget(DockZone.Right, a.Group)));

        Assert.True(floating.IsEmpty);
        Assert.Equal("H[(a*):50,(f*):50]", Describe(main.Root));
    }

    [Fact]
    public void Float_RemovesFromSourceAndCreatesSingleGroupLayout()
    {
        var a = Item("a");
        var b = Item("b");
        var layout = new DockLayout(Group(a, b));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));

        var floating = DockOperations.Float(layout, b);

        Assert.Equal("(a*)", Describe(layout.Root));
        Assert.Equal("(b*)", Describe(floating.Root));
        Assert.True(floating.Contains(b));
        Assert.False(layout.Contains(b));
    }

    [Fact]
    public void DefaultLayout_HasPanelColumnAndEmptyDocumentGroup()
    {
        var qa = new DockItem(DefaultLayout.QuickAccessId, DockItemKind.Panel);
        var tags = new DockItem(DefaultLayout.TagsId, DockItemKind.Panel);
        var (layout, documents) = DefaultLayout.Build(qa, tags);

        Assert.Equal($"H[V[({DefaultLayout.QuickAccessId}*):60,({DefaultLayout.TagsId}*):40]:20,():80]", Describe(layout.Root));
        Assert.Empty(documents.Items);
        Assert.Same(documents, layout.Groups.Last());

        var a = Item("a");
        DockOperations.AddTab(documents, a);
        Assert.Same(documents, a.Group);
    }

    [Fact]
    public void Workspace_RoundTrip()
    {
        var qa = new DockItem(DefaultLayout.QuickAccessId, DockItemKind.Panel);
        var tags = new DockItem(DefaultLayout.TagsId, DockItemKind.Panel);
        var (layout, documents) = DefaultLayout.Build(qa, tags);
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var d = Item("d");
        DockOperations.AddTab(documents, a);
        DockOperations.AddTab(documents, b);
        DockOperations.AddTab(documents, c);
        DockOperations.AddTab(documents, d);
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, documents));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Bottom, b.Group));
        DockOperations.Move(layout, d, layout, new DockDropTarget(DockZone.RootBottom));
        documents.ActiveItem = a;
        var expected = Describe(layout.Root);

        var data = new WorkspaceData
        {
            ActiveItemId = "c",
            Main = DockLayoutSerializer.ToData(layout.Root),
            Floating = [new FloatingWindowData { Left = 10, Top = 20, Width = 300, Height = 200, Root = DockLayoutSerializer.ToData(new DockLayout(Group(Item("f"))).Root) }],
            Items = [new DockItemData { Id = "a", Path = @"C:\x", SortColumn = SortColumn.Date, SortDescending = true }],
        };
        var json = DockLayoutSerializer.ToJson(data);
        var back = DockLayoutSerializer.FromJson(json);
        Assert.NotNull(back);
        Assert.Equal("c", back!.ActiveItemId);
        Assert.Equal(SortColumn.Date, back.Items[0].SortColumn);
        Assert.True(back.Items[0].SortDescending);
        Assert.Single(back.Floating);
        Assert.Equal(300, back.Floating[0].Width);

        var created = new Dictionary<string, DockItem>();
        DockItem Resolve(string id) => created[id] = new DockItem(id, id.StartsWith("FileDock.", StringComparison.Ordinal) ? DockItemKind.Panel : DockItemKind.Folder);
        var root = DockLayoutSerializer.FromData(back.Main, Resolve);
        Assert.NotNull(root);
        var restored = new DockLayout(root);
        Assert.Equal(expected, Describe(restored.Root));
        AssertParents(restored);
        Assert.Equal("(f*)", Describe(DockLayoutSerializer.FromData(back.Floating[0].Root, Resolve)!));
    }

    [Fact]
    public void Workspace_DroppedTabsCollapseGroupsAndSplits()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var layout = new DockLayout(Group(a, b, c));
        DockOperations.Move(layout, b, layout, new DockDropTarget(DockZone.Right, a.Group));
        DockOperations.Move(layout, c, layout, new DockDropTarget(DockZone.Bottom, b.Group));
        var data = DockLayoutSerializer.ToData(layout.Root);

        // b（消えたタグなど）を捨てる → V[b, c] が c に畳まれ、H[a, c] になる
        var root = DockLayoutSerializer.FromData(data, id => id == "b" ? null : new DockItem(id, DockItemKind.Folder));
        var restored = new DockLayout(root);
        Assert.Equal("H[(a*):50,(c*):50]", Describe(restored.Root));
        AssertParents(restored);

        // 全部捨てたら null
        Assert.Null(DockLayoutSerializer.FromData(data, _ => null));
    }

    [Fact]
    public void Workspace_BrokenJsonOrOldVersionReturnsNull()
    {
        Assert.Null(DockLayoutSerializer.FromJson("{ not json"));
        Assert.Null(DockLayoutSerializer.FromJson("{\"version\":1}"));
    }

    [Fact]
    public void ZoneMath_EdgesCenterAndRoot()
    {
        var content = new Rect(100, 100, 400, 200);
        Assert.Equal(DockZone.Left, DockZoneMath.ContentZone(content, new Point(110, 200)));
        Assert.Equal(DockZone.Right, DockZoneMath.ContentZone(content, new Point(490, 200)));
        Assert.Equal(DockZone.Top, DockZoneMath.ContentZone(content, new Point(300, 110)));
        Assert.Equal(DockZone.Bottom, DockZoneMath.ContentZone(content, new Point(300, 290)));
        Assert.Equal(DockZone.Center, DockZoneMath.ContentZone(content, new Point(300, 200)));
        // 角は近い辺（左端から 2%、上端から 10%）
        Assert.Equal(DockZone.Left, DockZoneMath.ContentZone(content, new Point(108, 120)));

        var host = new Rect(0, 0, 1000, 600);
        Assert.Equal(DockZone.RootLeft, DockZoneMath.RootZone(host, new Point(10, 300)));
        Assert.Equal(DockZone.RootBottom, DockZoneMath.RootZone(host, new Point(500, 590)));
        Assert.Equal(DockZone.RootTop, DockZoneMath.RootZone(host, new Point(500, 3)));
        Assert.Null(DockZoneMath.RootZone(host, new Point(500, 20)));
        Assert.Null(DockZoneMath.RootZone(host, new Point(500, 300)));

        var tabs = new List<Rect> { new(0, 0, 100, 30), new(100, 0, 100, 30) };
        Assert.Equal(0, DockZoneMath.TabInsertIndex(tabs, 40));
        Assert.Equal(1, DockZoneMath.TabInsertIndex(tabs, 60));
        Assert.Equal(2, DockZoneMath.TabInsertIndex(tabs, 180));
    }
}
