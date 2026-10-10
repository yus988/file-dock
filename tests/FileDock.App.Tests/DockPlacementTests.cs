using System.Globalization;
using FileDock.App.Docking;

namespace FileDock.App.Tests;

/// <summary>パネル項目のドラッグで開く新しいタブの配置（DockPlacement、DESIGN 4.1）。</summary>
public class DockPlacementTests
{
    private static DockItem Item(string id) => new(id, DockItemKind.Folder);

    private static DockGroup Group(params DockItem[] items)
    {
        var g = new DockGroup();
        foreach (var i in items) DockOperations.AddTab(g, i, activate: false);
        return g;
    }

    /// <summary>H[...] / V[...] は分割（比率は %）、(a b) はグループ（* はアクティブ）。</summary>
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

    private static void AssertConsistent(DockLayout layout)
    {
        Assert.Null(layout.Root.Parent);
        foreach (var node in DockLayout.Enumerate(layout.Root))
        {
            if (node is DockSplit s)
            {
                Assert.True(s.Children.Count >= 2);
                Assert.Equal(1.0, s.Ratios.Sum(), 6);
                foreach (var c in s.Children)
                {
                    Assert.Same(s, c.Parent);
                    Assert.False(c is DockSplit cs && cs.Orientation == s.Orientation);
                    Assert.False(c is DockGroup { Items.Count: 0 });
                }
            }
            else if (node is DockGroup g)
            {
                foreach (var i in g.Items) Assert.Same(g, i.Group);
            }
        }
    }

    /// <summary>[a b] | [c] の木（a のグループ、c のグループ）。</summary>
    private static (DockLayout Layout, DockGroup Left, DockGroup Right) TwoGroups()
    {
        var left = Group(Item("a"), Item("b"));
        var right = Group(Item("c"));
        var root = new DockSplit(DockOrientation.Horizontal);
        root.Add(left, 0.5);
        root.Add(right, 0.5);
        return (new DockLayout(root), left, right);
    }

    [Theory]
    [InlineData(0, "H[(n* a b):50,(c*):50]")]
    [InlineData(1, "H[(a n* b):50,(c*):50]")]
    [InlineData(2, "H[(a b n*):50,(c*):50]")]
    [InlineData(-1, "H[(a b n*):50,(c*):50]")]
    public void Tab_InsertsAtIndexAndActivates(int index, string expected)
    {
        var (layout, left, _) = TwoGroups();
        var n = Item("n");
        Assert.Same(left, DockPlacement.Place(layout, n, new DockDropTarget(DockZone.Tab, left, index)));
        Assert.Equal(expected, Describe(layout.Root));
        AssertConsistent(layout);
    }

    [Fact]
    public void Center_AppendsToGroup()
    {
        var (layout, _, right) = TwoGroups();
        var n = Item("n");
        Assert.Same(right, DockPlacement.Place(layout, n, new DockDropTarget(DockZone.Center, right)));
        Assert.Equal("H[(a* b):50,(c n*):50]", Describe(layout.Root));
        AssertConsistent(layout);
    }

    [Theory]
    [InlineData(DockZone.Right, "H[(a b):50,(c*):25,(n*):25]")]
    [InlineData(DockZone.Left, "H[(a b):50,(n*):25,(c*):25]")]
    [InlineData(DockZone.Bottom, "H[(a b):50,V[(c*):50,(n*):50]:50]")]
    [InlineData(DockZone.Top, "H[(a b):50,V[(n*):50,(c*):50]:50]")]
    public void Edge_SplitsTargetGroup(DockZone zone, string expected)
    {
        var (layout, left, right) = TwoGroups();
        left.ActiveItem = null; // 表記を簡単にする（アクティブ表示を消す）
        var n = Item("n");
        var group = DockPlacement.Place(layout, n, new DockDropTarget(zone, right));
        Assert.NotNull(group);
        Assert.Same(group, n.Group);
        Assert.NotSame(right, group);
        Assert.Equal(expected, Describe(layout.Root));
        AssertConsistent(layout);
    }

    [Theory]
    [InlineData(DockZone.RootRight, "H[(a b):35,(c*):35,(n*):30]")]
    [InlineData(DockZone.RootLeft, "H[(n*):30,(a b):35,(c*):35]")]
    [InlineData(DockZone.RootBottom, "V[H[(a b):50,(c*):50]:70,(n*):30]")]
    [InlineData(DockZone.RootTop, "V[(n*):30,H[(a b):50,(c*):50]:70]")]
    public void Root_SplitsWholeWindow(DockZone zone, string expected)
    {
        var (layout, left, _) = TwoGroups();
        left.ActiveItem = null;
        var n = Item("n");
        Assert.NotNull(DockPlacement.Place(layout, n, new DockDropTarget(zone)));
        Assert.Equal(expected, Describe(layout.Root));
        AssertConsistent(layout);
    }

    [Theory]
    [InlineData(DockZone.Center)]
    [InlineData(DockZone.Tab)]
    [InlineData(DockZone.Left)]
    [InlineData(DockZone.Bottom)]
    [InlineData(DockZone.RootRight)]
    [InlineData(DockZone.RootTop)]
    public void EmptyLayout_PutsItemIntoRootGroup(DockZone zone)
    {
        var layout = new DockLayout();
        var root = (DockGroup)layout.Root;
        var n = Item("n");
        var target = zone is DockZone.RootRight or DockZone.RootTop ? new DockDropTarget(zone) : new DockDropTarget(zone, root, 0);
        Assert.Same(root, DockPlacement.Place(layout, n, target));
        Assert.Equal("(n*)", Describe(layout.Root));
        AssertConsistent(layout);
    }

    [Fact]
    public void FloatNew_MakesSingleItemLayout()
    {
        var n = Item("n");
        var layout = DockPlacement.FloatNew(n);
        Assert.Equal("(n*)", Describe(layout.Root));
        Assert.Same(layout.Root, n.Group);
    }

    [Fact]
    public void MissingGroup_OrGroupOfAnotherLayout_PlacesNothing()
    {
        var (layout, _, _) = TwoGroups();
        var before = Describe(layout.Root);
        var n = Item("n");
        Assert.False(DockPlacement.CanPlace(new DockDropTarget(DockZone.Center)));
        Assert.Null(DockPlacement.Place(layout, n, new DockDropTarget(DockZone.Center)));
        var other = new DockLayout(Group(Item("x")));
        Assert.Null(DockPlacement.Place(layout, n, new DockDropTarget(DockZone.Right, (DockGroup)other.Root)));
        Assert.Null(n.Group);
        Assert.Equal(before, Describe(layout.Root));
    }

    [Fact]
    public void ItemAlreadyInTree_OrFloatTarget_Throws()
    {
        var (layout, left, _) = TwoGroups();
        Assert.Throws<InvalidOperationException>(() => DockPlacement.Place(layout, left.Items[0], new DockDropTarget(DockZone.RootLeft)));
        Assert.Throws<ArgumentException>(() => DockPlacement.Place(layout, Item("n"), new DockDropTarget(DockZone.Float)));
    }
}
