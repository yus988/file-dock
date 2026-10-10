using System.Windows.Input;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.Views;
using FileDock.Core.Settings;

namespace FileDock.App.Tests;

public class WrapLayoutTests
{
    [Theory]
    [InlineData(1000, 124, 8)]
    [InlineData(123, 124, 1)]
    [InlineData(0, 124, 1)]
    [InlineData(248, 124, 2)]
    [InlineData(247.6, 124, 2)] // 端数の丸め誤差で 1 列減らさない
    public void Columns(double width, double item, int expected) => Assert.Equal(expected, WrapLayout.Columns(width, item));

    [Fact]
    public void Columns_InfiniteWidth_IsOne() => Assert.Equal(1, WrapLayout.Columns(double.PositiveInfinity, 100));

    [Theory]
    [InlineData(0, 4, 0)]
    [InlineData(1, 4, 1)]
    [InlineData(4, 4, 1)]
    [InlineData(5, 4, 2)]
    [InlineData(10_000, 8, 1250)]
    public void Rows(int count, int columns, int expected) => Assert.Equal(expected, WrapLayout.Rows(count, columns));

    [Fact]
    public void RealizedRange_TopWithBuffer()
    {
        // 行の高さ 100、見える高さ 250 → 0〜2 行目 + 下に 2 行
        var (first, last) = WrapLayout.RealizedRange(0, 250, 100, 8, 10_000, 2);
        Assert.Equal(0, first);
        Assert.Equal(5 * 8 - 1, last);
    }

    [Fact]
    public void RealizedRange_MiddleAndEnd()
    {
        var (first, last) = WrapLayout.RealizedRange(1000, 250, 100, 8, 10_000, 2);
        Assert.Equal(8 * 8, first);          // 10 行目 - 2
        Assert.Equal(15 * 8 - 1, last);      // ceil(12.5) - 1 + 2 = 14 行目まで

        var count = 21; // 3 行（最後は 5 件）
        var end = WrapLayout.RealizedRange(10_000, 250, 100, 8, count, 1);
        Assert.Equal(count - 1, end.Last);
        Assert.True(end.First >= 0 && end.First <= end.Last);
    }

    [Fact]
    public void RealizedRange_Empty() => Assert.Equal((0, -1), WrapLayout.RealizedRange(0, 500, 100, 4, 0, 2));

    [Theory]
    [InlineData(0, 0)]       // 見えている
    [InlineData(20, 0)]      // 3 行目（200〜300）は見える範囲 0〜300 に入る
    [InlineData(24, 100)]    // 4 行目（300〜400）は下にはみ出す → 下端を合わせる
    public void OffsetToReveal_Down(int index, double expected)
        => Assert.Equal(expected, WrapLayout.OffsetToReveal(index, 8, 100, 0, 300));

    [Fact]
    public void OffsetToReveal_Up() => Assert.Equal(100, WrapLayout.OffsetToReveal(8, 8, 100, 450, 300));

    [Theory]
    [InlineData(Key.Right, 5, 6)]
    [InlineData(Key.Left, 5, 4)]
    [InlineData(Key.Left, 0, 0)]
    [InlineData(Key.Right, 22, 22)]
    [InlineData(Key.Down, 5, 13)]
    [InlineData(Key.Up, 13, 5)]
    [InlineData(Key.Up, 3, 3)]
    [InlineData(Key.Home, 13, 0)]
    [InlineData(Key.End, 0, 22)]
    // 23 件・8 列: 最後の行は 16〜22。15 の下には項目が無い → 最後の項目へ
    [InlineData(Key.Down, 15, 22)]
    // 最後の行からは動かない
    [InlineData(Key.Down, 20, 20)]
    public void Navigate(Key key, int current, int expected)
        => Assert.Equal(expected, WrapLayout.Navigate(key, current, 23, 8, 2));

    [Fact]
    public void Navigate_PageKeys()
    {
        // 100 件・10 列・1 ページ 3 行
        Assert.Equal(35, WrapLayout.Navigate(Key.PageDown, 5, 100, 10, 3));
        Assert.Equal(95, WrapLayout.Navigate(Key.PageDown, 85, 100, 10, 3)); // 最後の行の同じ列
        Assert.Equal(5, WrapLayout.Navigate(Key.PageUp, 35, 100, 10, 3));
        Assert.Equal(5, WrapLayout.Navigate(Key.PageUp, 15, 100, 10, 3));   // 最初の行の同じ列
        Assert.Equal(92, WrapLayout.Navigate(Key.PageDown, 85, 93, 10, 3));  // 同じ列が無ければ最後の項目
    }

    [Fact]
    public void Navigate_NoCurrent_StartsAtEdges()
    {
        Assert.Equal(0, WrapLayout.Navigate(Key.Down, -1, 10, 4, 2));
        Assert.Equal(9, WrapLayout.Navigate(Key.End, -1, 10, 4, 2));
        Assert.Equal(-1, WrapLayout.Navigate(Key.Down, -1, 0, 4, 2));
        Assert.Equal(-1, WrapLayout.Navigate(Key.A, 3, 10, 4, 2));
    }
}

public class ViewModesTests
{
    [Fact]
    public void Step_FollowsExplorerOrder_AndStopsAtEnds()
    {
        Assert.Equal(ViewMode.Tiles, ViewModes.Step(ViewMode.Details, 1));
        Assert.Equal(ViewMode.MediumIcons, ViewModes.Step(ViewMode.Tiles, 1));
        Assert.Equal(ViewMode.LargeIcons, ViewModes.Step(ViewMode.MediumIcons, 1));
        Assert.Equal(ViewMode.ExtraLargeIcons, ViewModes.Step(ViewMode.LargeIcons, 1));
        Assert.Equal(ViewMode.ExtraLargeIcons, ViewModes.Step(ViewMode.ExtraLargeIcons, 1));
        Assert.Equal(ViewMode.Details, ViewModes.Step(ViewMode.Details, -1));
        Assert.Equal(ViewMode.Tiles, ViewModes.Step(ViewMode.MediumIcons, -3));
    }

    [Theory]
    [InlineData(1, ViewMode.ExtraLargeIcons)]
    [InlineData(2, ViewMode.LargeIcons)]
    [InlineData(3, ViewMode.MediumIcons)]
    [InlineData(6, ViewMode.Details)]
    [InlineData(7, ViewMode.Tiles)]
    public void FromDigit(int digit, ViewMode expected) => Assert.Equal(expected, ViewModes.FromDigit(digit));

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void FromDigit_Unused(int digit) => Assert.Null(ViewModes.FromDigit(digit));

    [Fact]
    public void CellSize_GrowsWithMode()
    {
        var m = ViewModes.CellSize(ViewMode.MediumIcons, 13);
        var l = ViewModes.CellSize(ViewMode.LargeIcons, 13);
        var x = ViewModes.CellSize(ViewMode.ExtraLargeIcons, 13);
        Assert.True(m.Width < l.Width && l.Width < x.Width);
        Assert.True(m.Height < l.Height && l.Height < x.Height);
        // 画像 + 名前 2 行が入る
        Assert.True(x.Height >= 192 + 2 * 13);
        Assert.True(x.Width >= 192);
    }
}

public class FilterBoxLayoutTests
{
    [Theory]
    [InlineData(1200, FilterBoxStage.Wide)]
    [InlineData(820, FilterBoxStage.Wide)]
    [InlineData(819, FilterBoxStage.Medium)]
    [InlineData(640, FilterBoxStage.Medium)]
    [InlineData(600, FilterBoxStage.Narrow)]
    [InlineData(520, FilterBoxStage.Narrow)]
    [InlineData(519, FilterBoxStage.Button)]
    [InlineData(300, FilterBoxStage.Button)]
    public void Stage(double pane, FilterBoxStage expected) => Assert.Equal(expected, FilterBoxLayout.Stage(pane));

    [Fact]
    public void Placeholder_PicksLongestThatFits_NeverClipped()
    {
        static double Measure(string s) => s.Length * 7;
        Assert.Equal("絞り込み (Ctrl+F)", FilterBoxLayout.Placeholder(200, Measure, "絞り込み (Ctrl+F)", "絞り込み"));
        Assert.Equal("絞り込み", FilterBoxLayout.Placeholder(60, Measure, "絞り込み (Ctrl+F)", "絞り込み"));
        Assert.Equal(string.Empty, FilterBoxLayout.Placeholder(20, Measure, "絞り込み (Ctrl+F)", "絞り込み"));
    }

    [Fact]
    public void ExpandedWidth_Is160() => Assert.Equal(160, FilterBoxLayout.BoxWidth(FilterBoxStage.Button));
}

public class LruByteCacheTests
{
    [Fact]
    public void EvictsLeastRecentlyUsed_ByBytes()
    {
        var cache = new LruByteCache<string, int>(100, v => v);
        cache.Add("a", 40);
        cache.Add("b", 40);
        Assert.True(cache.TryGet("a", out _)); // a を最近使った側へ
        cache.Add("c", 40);                    // 120 > 100 → 最も古い b を捨てる
        Assert.True(cache.TryGet("a", out _));
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out _));
        Assert.Equal(80, cache.TotalBytes);
    }

    [Fact]
    public void Replace_UpdatesSize_AndOversizeIsNotStored()
    {
        var cache = new LruByteCache<string, int>(100, v => v);
        cache.Add("a", 30);
        cache.Add("a", 50);
        Assert.Equal(50, cache.TotalBytes);
        cache.Add("huge", 500);
        Assert.False(cache.TryGet("huge", out _));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void ThumbnailKey_IgnoresCase_ButNotSizeOrTime()
    {
        var t = new DateTime(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(ThumbnailCache.Key(@"C:\a\B.jpg", t, 96), ThumbnailCache.Key(@"c:\A\b.JPG", t, 96));
        Assert.NotEqual(ThumbnailCache.Key(@"C:\a\B.jpg", t, 96), ThumbnailCache.Key(@"C:\a\B.jpg", t, 192));
        Assert.NotEqual(ThumbnailCache.Key(@"C:\a\B.jpg", t, 96), ThumbnailCache.Key(@"C:\a\B.jpg", t.AddSeconds(1), 96));
    }
}

public class WorkspaceViewModeTests
{
    [Fact]
    public void TagTabViewMode_RoundTrips_AndIsAbsentForOldFiles()
    {
        var data = new WorkspaceData();
        data.Items.Add(new DockItemData { Id = "t", Kind = DockItemData.TagKind, TagId = 3, ViewMode = ViewMode.LargeIcons });
        data.Items.Add(new DockItemData { Id = "f", Kind = DockItemData.FolderKind, Path = @"C:\x" });
        var json = DockLayoutSerializer.ToJson(data);
        Assert.Contains("\"viewMode\": \"largeIcons\"", json);

        var back = DockLayoutSerializer.FromJson(json)!;
        Assert.Equal(ViewMode.LargeIcons, back.Items[0].ViewMode);
        Assert.Null(back.Items[1].ViewMode);
    }
}
