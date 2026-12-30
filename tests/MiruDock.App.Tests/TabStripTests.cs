using System.IO;
using System.Windows;
using MiruDock.App.Docking;
using MiruDock.App.Workspace;

namespace MiruDock.App.Tests;

/// <summary>タブ帯の並べ方・折り返したタブ帯への挿入・タブの絞り込み・同じフォルダのタブの再利用（DESIGN 4.1 / 4.10）。</summary>
public class TabStripTests
{
    private const double Min = TabStripLayout.MinTabWidth;

    [Fact]
    public void CellsDependOnTheStripNotOnTheNumberOfTabs()
    {
        // 770 / 140 = 5 列。右端までそろえて 154
        var full = TabStripLayout.Compute(15, 770, wrap: true, maxRows: 3);
        Assert.Equal(5, full.Columns);
        Assert.Equal(3, full.Rows);
        Assert.False(full.Scrolls);
        Assert.All(full.Slots, s => Assert.Equal(154, s.Width));
        Assert.Equal(770, full.Slots[4].X + full.Slots[4].Width);
        // 数が違っても、同じ番号のタブは同じ所・同じ大きさ
        for (var n = 1; n < 15; n++)
        {
            var a = TabStripLayout.Compute(n, 770, wrap: true, maxRows: 3);
            Assert.Equal(full.Slots.Take(n), a.Slots);
            Assert.Equal((n + 4) / 5, a.Rows);
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(723)]
    [InlineData(561)]
    public void EdgesAreWholeAndAlignedFromFourColumns(double width)
    {
        var a = TabStripLayout.Compute(9, width, wrap: true, maxRows: 5);
        Assert.True(a.Columns >= 4);
        foreach (var row in a.Slots.GroupBy(s => s.Row))
        {
            var slots = row.ToList();
            Assert.Equal(0, slots[0].X);
            for (var i = 1; i < slots.Count; i++) Assert.Equal(slots[i - 1].X + slots[i - 1].Width, slots[i].X);
            if (slots.Count == a.Columns) Assert.Equal(width, slots[^1].X + slots[^1].Width);
        }
    }

    [Theory]
    [InlineData(300, 2, 150)]
    [InlineData(270, 1, 175)] // 1 列でも、帯いっぱいまでは広げない
    [InlineData(120, 1, 120)] // 帯より広くはしない
    public void NarrowStrips(double width, int columns, double cell)
    {
        var a = TabStripLayout.Compute(3, width, wrap: true, maxRows: 5);
        Assert.Equal(columns, a.Columns);
        Assert.Equal(cell, a.Slots[0].Width);
    }

    [Fact]
    public void TooManyForTheRows_AddsColumnsThenScrolls()
    {
        // 5 列 × 3 行 = 15 個まで。16 個からは列を増やす
        var more = TabStripLayout.Compute(16, 770, wrap: true, maxRows: 3);
        Assert.Equal((6, 3, false), (more.Columns, more.Rows, more.Scrolls));
        Assert.Equal(770, more.Slots[5].X + more.Slots[5].Width);
        // 770 / 90 = 8 列 × 3 行 = 24 個を超えたら、最小の幅で横スクロール
        var scrolled = TabStripLayout.Compute(40, 770, wrap: true, maxRows: 3);
        Assert.Equal((14, 3, true), (scrolled.Columns, scrolled.Rows, scrolled.Scrolls));
        Assert.All(scrolled.Slots, s => Assert.Equal(Min, s.Width));
        Assert.Equal(14 * Min, scrolled.ExtentWidth);
    }

    [Fact]
    public void SingleRowMode_NarrowsThenScrolls()
    {
        Assert.Equal(154, TabStripLayout.Compute(2, 770, wrap: false, maxRows: 3).Slots[0].Width);
        var narrow = TabStripLayout.Compute(7, 770, wrap: false, maxRows: 3);
        Assert.Equal((7, 1, false), (narrow.Columns, narrow.Rows, narrow.Scrolls));
        var scrolled = TabStripLayout.Compute(15, 770, wrap: false, maxRows: 3);
        Assert.Equal((1, true, 15 * Min), (scrolled.Rows, scrolled.Scrolls, scrolled.ExtentWidth));
    }

    [Fact]
    public void WhileClosing_ColumnsAndRowsAreHeld()
    {
        var before = TabStripLayout.Compute(16, 770, wrap: true, maxRows: 3);
        for (var n = 15; n >= 1; n--)
        {
            var a = TabStripLayout.Compute(n, 770, wrap: true, maxRows: 3, hold: before);
            Assert.Equal(before.Slots.Take(n), a.Slots);
            Assert.Equal(before.Rows, a.Rows);
        }
        var scrolling = TabStripLayout.Compute(40, 770, wrap: true, maxRows: 3);
        Assert.Equal(scrolling.Slots.Take(20), TabStripLayout.Compute(20, 770, wrap: true, maxRows: 3, hold: scrolling).Slots);
        // 増えたときは、保っていても足りるだけ増やす
        Assert.Equal(7, TabStripLayout.Compute(20, 770, wrap: true, maxRows: 3, hold: before).Columns);
    }

    [Fact]
    public void WidthSettingChangesTheColumns()
    {
        Assert.Equal(3, TabStripLayout.Compute(3, 770, true, 3, tabWidth: 220).Columns);
        Assert.Equal(8, TabStripLayout.Compute(3, 770, true, 3, tabWidth: 10).Columns); // 最小の幅より狭くはしない
    }

    [Fact]
    public void EmptyAndInfiniteWidth()
    {
        Assert.Equal(1, TabStripLayout.Compute(0, 300, true, 3).Rows);
        var inf = TabStripLayout.Compute(30, double.PositiveInfinity, true, 3);
        Assert.Equal(1, inf.Rows);
        Assert.False(inf.Scrolls);
        Assert.Equal(30 * 140, inf.ExtentWidth);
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
