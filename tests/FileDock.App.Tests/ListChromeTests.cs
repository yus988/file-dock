using System.IO;
using System.Windows;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Tests;

/// <summary>アイコン・タイル表示の並べ替えの見出し（DESIGN 4.3.1）。</summary>
public class SortBarTests
{
    [Fact]
    public void FollowsListColumns_OrderAndVisibility()
    {
        // 既定は 名前 / 更新日時 / 種類 / サイズ / タグ。サイズを先頭へ動かし、タグを隠す
        var layout = ListColumnLayout.Normalize(ListColumnLayout.Default);
        layout = ListColumnLayout.ApplyShownOrder(layout, [ListColumnLayout.Size, ListColumnLayout.Name, ListColumnLayout.Modified, ListColumnLayout.Type, ListColumnLayout.Tags]);
        layout = ListColumnLayout.Toggle(layout, ListColumnLayout.Tags);
        var bar = ColumnHeaderContent.ForSortBar(layout, showLocation: false, SortColumn.Size, descending: true);
        Assert.Equal([SortColumn.Size, SortColumn.Name, SortColumn.Date, SortColumn.Type], bar.Select(b => b.Column));
        Assert.Equal(ColumnHeaderContent.DescendingGlyph, bar[0].SortGlyph);
        Assert.All(bar.Skip(1), b => Assert.False(b.IsSorted));
    }

    [Fact]
    public void Widths_AreClamped()
    {
        var layout = ListColumnLayout.WithWidths(ListColumnLayout.Normalize(ListColumnLayout.Default),
            new Dictionary<string, double> { [ListColumnLayout.Name] = 900, [ListColumnLayout.Modified] = 24, [ListColumnLayout.Type] = 400 });
        var bar = ColumnHeaderContent.ForSortBar(layout, false, SortColumn.Name, false);
        Assert.Equal(ColumnHeaderContent.SortBarNameMaxWidth, bar.Single(b => b.Column == SortColumn.Name).Width);
        Assert.Equal(ColumnHeaderContent.SortBarMinWidth, bar.Single(b => b.Column == SortColumn.Date).Width);
        Assert.Equal(ColumnHeaderContent.SortBarMaxWidth, bar.Single(b => b.Column == SortColumn.Type).Width);
        Assert.Equal(ColumnHeaderContent.AscendingGlyph, bar.Single(b => b.Column == SortColumn.Name).SortGlyph);
    }

    [Fact]
    public void Location_OnlyInTagTabs()
    {
        var layout = ListColumnLayout.Normalize(ListColumnLayout.Default);
        Assert.DoesNotContain(ColumnHeaderContent.ForSortBar(layout, false, SortColumn.Name, false), b => b.Column == SortColumn.Location);
        Assert.Contains(ColumnHeaderContent.ForSortBar(layout, true, SortColumn.Name, false), b => b.Column == SortColumn.Location);
    }
}

/// <summary>ステータスバーの選択の表示（DESIGN 4.3）。</summary>
public class SelectionTextTests
{
    [Fact]
    public void FilesOnly_ShowsSize() => Assert.Equal("2 個を選択  1.5 KB", FolderViewModel.FormatSelection(2, 1536, computing: false));

    [Fact]
    public void FoldersNotCounted_ShowsCountOnly() => Assert.Equal("1 個を選択", FolderViewModel.FormatSelection(1, null, computing: false));

    [Fact]
    public void Computing_ShowsProgress()
    {
        Assert.Equal("3 個を選択  計算中…", FolderViewModel.FormatSelection(3, 0, computing: true));
        Assert.Equal("1,200 個を選択  計算中… 2 MB", FolderViewModel.FormatSelection(1200, 2 * 1024 * 1024, computing: true));
    }
}

/// <summary>フォルダの合計の共有（プレビューとステータスバー）。</summary>
public class FolderSizeServiceTests
{
    [Fact]
    public async Task CachesByFolderStamp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir, "a.bin"), new byte[100]);
            await File.WriteAllBytesAsync(Path.Combine(dir, "sub", "b.bin"), new byte[50]);
            var service = new FolderSizeService();
            var first = await service.GetAsync(dir, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(150, first.Bytes);
            Assert.Equal(0, service.RunningCount);
            // 深い階層の変更ではフォルダ自体の更新日時は変わらない: キャッシュを返す（数え直さない）
            await File.WriteAllBytesAsync(Path.Combine(dir, "sub", "c.bin"), new byte[25]);
            var cached = await service.GetAsync(dir, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(150, cached.Bytes);
            // 直下の変更で更新日時が変わったら数え直す
            await File.WriteAllBytesAsync(Path.Combine(dir, "d.bin"), new byte[5]);
            Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow.AddMinutes(1));
            var recounted = await service.GetAsync(dir, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(180, recounted.Bytes);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Cancelled_Throws()
    {
        var service = new FolderSizeService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAsync(Path.GetTempPath(), null, cts.Token));
        Assert.Equal(0, service.RunningCount);
    }
}

/// <summary>中ボタンの自動スクロールの速さ。</summary>
public class AutoScrollMathTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(12, 0)] // 起点のまわりは止まる
    [InlineData(-12, 0)]
    [InlineData(22, 90)] // (22 - 12) × 9
    [InlineData(-112, -900)]
    [InlineData(100000, AutoScrollMath.MaxSpeed)]
    public void Speed(double offset, double expected) => Assert.Equal(expected, AutoScrollMath.Speed(offset));
}

/// <summary>ウィンドウのリサイズの当たり（WM_NCHITTEST）。</summary>
public class WindowResizeZonesTests
{
    private static readonly Thickness Border = new(WindowResizeZones.Edge);

    [Theory]
    [InlineData(18, 18, WindowResizeZones.HtTopLeft)]
    [InlineData(18, 582, WindowResizeZones.HtBottomLeft)]
    [InlineData(782, 582, WindowResizeZones.HtBottomRight)]
    [InlineData(799, 0, WindowResizeZones.HtTopRight)]
    [InlineData(799, 18, WindowResizeZones.HtTopRight)] // 右端の帯の上の方
    [InlineData(400, 2, WindowResizeZones.HtTop)]
    [InlineData(797, 25, WindowResizeZones.HtRight)] // キャプションの右端
    public void Hits(double x, double y, int expected)
        => Assert.Equal(expected, WindowResizeZones.Hit(x, y, 800, 600, Border, WindowTitleBar.BarHeight, 1.0));

    [Theory]
    [InlineData(782, 18)] // 右上の内側（閉じるボタン）は枠にしない
    [InlineData(400, 300)] // 中身
    [InlineData(790, 300)] // 右の辺の帯より内側（一覧のスクロールバー）
    [InlineData(-1, 10)] // 外
    public void Misses(double x, double y)
        => Assert.Null(WindowResizeZones.Hit(x, y, 800, 600, Border, WindowTitleBar.BarHeight, 1.0));

    [Fact]
    public void ScalesWithDpi()
    {
        // 150%: 角は 33px
        Assert.Equal(WindowResizeZones.HtBottomLeft, WindowResizeZones.Hit(30, 1170, 1600, 1200, Border, WindowTitleBar.BarHeight, 1.5));
        Assert.Null(WindowResizeZones.Hit(40, 600, 1600, 1200, Border, WindowTitleBar.BarHeight, 1.5));
    }
}
