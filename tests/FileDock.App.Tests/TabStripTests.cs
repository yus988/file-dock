using System.IO;
using System.Windows;
using FileDock.App.Docking;
using FileDock.App.Workspace;

namespace FileDock.App.Tests;

/// <summary>タブ帯の並べ方・折り返したタブ帯への挿入・タブの絞り込み・同じフォルダのタブの再利用（DESIGN 4.1 / 4.10）。</summary>
public class TabStripTests
{
    private const double Min = TabStripLayout.MinTabWidth;

    private static double[] Widths(int n, double w) => Enumerable.Repeat(w, n).ToArray();

    [Fact]
    public void Fits_UsesNaturalWidthsOnOneRow()
    {
        var a = TabStripLayout.Compute([100, 150, 80], 400, wrap: true, maxRows: 3);
        Assert.Equal(1, a.Rows);
        Assert.False(a.Scrolls);
        Assert.Equal([0d, 100d, 250d], a.Slots.Select(s => s.X));
        Assert.Equal([100d, 150d, 80d], a.Slots.Select(s => s.Width));
    }

    [Fact]
    public void DoesNotFit_ShrinksAllToSameWidthFillingTheStrip()
    {
        var a = TabStripLayout.Compute(Widths(5, 200), 700, wrap: true, maxRows: 3);
        Assert.Equal(1, a.Rows);
        Assert.False(a.Scrolls);
        Assert.All(a.Slots, s => Assert.Equal(140, s.Width));
        Assert.Equal(700, a.Slots[^1].X + a.Slots[^1].Width);
    }

    [Fact]
    public void ShortTitlesAreWidenedToTheUniformWidth()
    {
        var a = TabStripLayout.Compute([40, 300, 300], 450, wrap: true, maxRows: 3);
        Assert.All(a.Slots, s => Assert.Equal(150, s.Width));
    }

    [Fact]
    public void BelowMinimum_WrapsWithEqualCountsAndAlignedEdges()
    {
        // 702 / 90 = 7 個まで 1 行 → 15 個は 3 行。各行 5 個にそろえ、幅 702 / 5
        var a = TabStripLayout.Compute(Widths(15, 150), 702, wrap: true, maxRows: 3);
        Assert.Equal(3, a.Rows);
        Assert.False(a.Scrolls);
        Assert.Equal([5, 5, 5], a.Slots.GroupBy(s => s.Row).Select(g => g.Count()));
        foreach (var row in a.Slots.GroupBy(s => s.Row))
        {
            var slots = row.OrderBy(s => s.X).ToList();
            Assert.Equal(0, slots[0].X);
            Assert.Equal(702, slots[^1].X + slots[^1].Width);
            for (var i = 1; i < slots.Count; i++) Assert.Equal(slots[i - 1].X + slots[i - 1].Width, slots[i].X);
            Assert.All(slots, s => Assert.InRange(s.Width, Min, 141));
        }
    }

    [Fact]
    public void Wrap_LastRowMayBeShorterButKeepsTheSameWidths()
    {
        // 7 個まで 1 行 → 8 個は 2 行（4 + 4）、9 個は 2 行（5 + 4。最後の行は左寄せで同じ幅）
        var a = TabStripLayout.Compute(Widths(9, 150), 700, wrap: true, maxRows: 3);
        Assert.Equal(2, a.Rows);
        Assert.Equal([5, 4], a.Slots.GroupBy(s => s.Row).Select(g => g.Count()));
        Assert.Equal(a.Slots[0].Width, a.Slots[5].Width);
        Assert.Equal(0, a.Slots[5].X);
    }

    [Fact]
    public void BeyondMaxRows_KeepsMaxRowsAndScrollsAtMinimumWidth()
    {
        var a = TabStripLayout.Compute(Widths(40, 150), 702, wrap: true, maxRows: 3);
        Assert.Equal(3, a.Rows);
        Assert.True(a.Scrolls);
        Assert.All(a.Slots, s => Assert.Equal(Min, s.Width));
        Assert.Equal(14 * Min, a.ExtentWidth);
        Assert.Equal([14, 14, 12], a.Slots.GroupBy(s => s.Row).Select(g => g.Count()));
    }

    [Fact]
    public void SingleRowMode_ShrinksThenScrolls()
    {
        var shrunk = TabStripLayout.Compute(Widths(6, 150), 702, wrap: false, maxRows: 3);
        Assert.Equal(1, shrunk.Rows);
        Assert.False(shrunk.Scrolls);
        Assert.All(shrunk.Slots, s => Assert.Equal(117, s.Width));

        var scrolled = TabStripLayout.Compute(Widths(15, 150), 702, wrap: false, maxRows: 3);
        Assert.Equal(1, scrolled.Rows);
        Assert.True(scrolled.Scrolls);
        Assert.Equal(15 * Min, scrolled.ExtentWidth);
    }

    [Fact]
    public void RowsDependOnlyOnWidth()
    {
        // 同じ幅なら同じ行数（高さ・前回の結果に依存しない = 行数の変化で揺れない）
        var natural = Widths(12, 160);
        var first = TabStripLayout.Compute(natural, 500, true, 3);
        var second = TabStripLayout.Compute(natural, 500, true, 3);
        Assert.Equal(first.Rows, second.Rows);
        Assert.Equal(first.Slots, second.Slots);
    }

    [Fact]
    public void EmptyAndInfiniteWidth()
    {
        Assert.Equal(1, TabStripLayout.Compute([], 300, true, 3).Rows);
        var inf = TabStripLayout.Compute(Widths(30, 100), double.PositiveInfinity, true, 3);
        Assert.Equal(1, inf.Rows);
        Assert.False(inf.Scrolls);
        Assert.Equal(3000, inf.ExtentWidth);
    }

    [Theory]
    [InlineData(0, 50, 30, 0)]      // 見えている
    [InlineData(0, 300, 30, 30)]    // 右にはみ出す → 右端を合わせる
    [InlineData(200, 100, 30, 100)] // 左にはみ出す → 左端を合わせる
    [InlineData(500, 0, 30, 0)]     // 範囲外の位置は丸める
    public void OffsetToShow(double offset, double left, double width, double expected)
    {
        Assert.Equal(expected, TabStripLayout.OffsetToShow(offset, left, width, viewport: 300, extent: 600));
    }

    // ---- 折り返したタブ帯への挿入 ----

    private static readonly IReadOnlyList<Rect> TwoRows =
    [
        new(0, 0, 100, 30), new(100, 0, 100, 30), new(200, 0, 100, 30),
        new(0, 30, 100, 30), new(100, 30, 100, 30),
    ];

    [Theory]
    [InlineData(10, 10, 0)]
    [InlineData(160, 10, 2)]
    [InlineData(290, 10, 3)]   // 1 行目の末尾
    [InlineData(10, 40, 3)]
    [InlineData(160, 40, 5)]   // 2 行目の末尾
    [InlineData(260, 40, 5)]   // 2 行目のタブの無い所
    [InlineData(60, 80, 4)]    // 帯の下（近い行 = 2 行目）
    public void TabInsertIndex_UsesThePointerRow(double x, double y, int expected)
    {
        Assert.Equal(expected, DockZoneMath.TabInsertIndex(TwoRows, new Point(x, y)));
    }

    [Fact]
    public void TabMarker_StaysInThePointerRow()
    {
        var strip = new Rect(0, 0, 322, 60);
        // 1 行目の末尾（index 3 は 2 行目の先頭だが、縦線は 1 行目の最後のタブの右）
        var end = DockZoneMath.TabMarkerRect(TwoRows, 3, strip, new Point(290, 10));
        Assert.Equal(299, end.X);
        Assert.Equal(3, end.Y);
        var second = DockZoneMath.TabMarkerRect(TwoRows, 4, strip, new Point(60, 40));
        Assert.Equal(99, second.X);
        Assert.Equal(33, second.Y);
        var empty = DockZoneMath.TabMarkerRect([], 0, strip, new Point(5, 5));
        Assert.Equal(1, empty.X);
    }

    // ---- 絞り込み ----

    [Theory]
    [InlineData("Documents", @"C:\Users\a\Documents", "doc", true)]
    [InlineData("Documents", @"C:\Users\a\Documents", "USERS", true)]
    [InlineData("Documents", @"C:\Users\a\Documents", "users doc", true)]
    [InlineData("Documents", @"C:\Users\a\Documents", "users xyz", false)]
    [InlineData("タグ", "タグ: 赤", "赤", true)]
    [InlineData("a", null, "", true)]
    [InlineData("a", null, "  ", true)]
    [InlineData("a", null, "b", false)]
    public void TabFilter_MatchesNameOrPath(string title, string? path, string query, bool expected)
    {
        Assert.Equal(expected, TabFilter.Matches(title, path, query));
    }

    // ---- 同じフォルダのタブ ----

    private sealed record Tab(string Name, string? Path);

    [Fact]
    public void FolderTabMatch_IgnoresCaseAndTrailingSeparator()
    {
        var root = Path.GetTempPath();
        var tabs = new[] { new Tab("x", Path.Combine(root, "One")), new Tab("y", Path.Combine(root, "Two")) };
        Assert.Same(tabs[1], FolderTabMatch.Find(tabs, t => t.Path, Path.Combine(root, "two") + "\\"));
        Assert.Null(FolderTabMatch.Find(tabs, t => t.Path, Path.Combine(root, "Three")));
    }

    [Fact]
    public void FolderTabMatch_PrefersTheActiveTab()
    {
        var p = Path.Combine(Path.GetTempPath(), "Same");
        var tabs = new[] { new Tab("first", p), new Tab("active", p) };
        Assert.Same(tabs[1], FolderTabMatch.Find(tabs, t => t.Path, p, preferred: tabs[1]));
        Assert.Same(tabs[0], FolderTabMatch.Find(tabs, t => t.Path, p, preferred: null));
        // アクティブなタブが別のフォルダなら、木の順で最初
        var other = new Tab("other", Path.Combine(Path.GetTempPath(), "Other"));
        Assert.Same(tabs[0], FolderTabMatch.Find(tabs.Append(other), t => t.Path, p, preferred: other));
    }

    [Fact]
    public void FolderTabMatch_SkipsTabsWithoutPathAndBadInput()
    {
        var tabs = new[] { new Tab("tag", null), new Tab("bad", "\0bad") };
        Assert.Null(FolderTabMatch.Find(tabs, t => t.Path, Path.GetTempPath()));
        Assert.False(FolderTabMatch.SamePath("", ""));
        Assert.False(FolderTabMatch.SamePath(null, @"C:\"));
    }
}
