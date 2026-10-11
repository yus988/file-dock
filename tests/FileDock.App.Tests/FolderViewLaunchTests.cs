using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;
using FileDock.Shell;

namespace FileDock.App.Tests;

/// <summary>一覧から開いた形で開く（DESIGN 4.3）の判定と一覧の状態。アプリは起動しない（既定の動詞は実行しない）。</summary>
public sealed class FolderViewLaunchTests
{
    [Theory]
    [InlineData(SortColumn.Name, ShellSortProperty.Name)]
    [InlineData(SortColumn.Date, ShellSortProperty.DateModified)]
    [InlineData(SortColumn.Created, ShellSortProperty.DateCreated)]
    [InlineData(SortColumn.Type, ShellSortProperty.Type)]
    [InlineData(SortColumn.Size, ShellSortProperty.Size)]
    [InlineData(SortColumn.Extension, ShellSortProperty.Extension)]
    [InlineData(SortColumn.Tags, ShellSortProperty.Name)]
    [InlineData(SortColumn.Location, ShellSortProperty.Name)]
    public void ToShellSort_MapsColumns(SortColumn column, ShellSortProperty expected)
        => Assert.Equal(expected, FolderViewLaunch.ToShellSort(column));

    [Theory]
    [InlineData(@"C:\pics\a.jpg", true)]
    [InlineData(@"C:\pics\a.PNG", true)]
    [InlineData(@"C:\videos\a.mp4", true)]
    [InlineData(@"C:\music\a.flac", true)]
    [InlineData(@"\server\share\a.jpg", true)]
    [InlineData(@"C:\docs\a.pdf", false)]
    [InlineData(@"C:\docs\a.txt", false)]
    [InlineData(@"C:\docs\a.docx", false)]
    [InlineData(@"C:\docs\noext", false)]
    public void ShouldUse_FolderTab(string path, bool expected)
        => Assert.Equal(expected, FolderViewLaunch.ShouldUse(ItemSourceKind.Folder, path));

    [Fact]
    public void ShouldUse_TagTabKeepsShellExecute()
        => Assert.False(FolderViewLaunch.ShouldUse(ItemSourceKind.Collection, @"C:\pics\a.jpg"));

    [Fact]
    public void CreateInfo_FocusesOpenedItemInListOrder()
    {
        string[] items = [@"C:\p\sub", @"C:\p\b.jpg", @"C:\p\A.jpg", @"C:\p\c.mp4"];
        var info = FolderViewLaunch.CreateInfo(@"C:\p", items, @"C:\p\a.jpg", SortColumn.Size, descending: true);
        Assert.Equal(@"C:\p", info.FolderPath);
        Assert.Equal(items, info.ItemPaths);
        Assert.Equal(2, info.FocusedIndex);
        Assert.Equal(ShellSortProperty.Size, info.Sort);
        Assert.True(info.Descending);
    }

    [Fact]
    public void CreateInfo_MissingItemHasNoFocus()
        => Assert.Equal(-1, FolderViewLaunch.CreateInfo(@"C:\p", [@"C:\p\b.jpg"], @"C:\p\x.jpg", SortColumn.Name, false).FocusedIndex);

    [Theory]
    [InlineData(2, 1, 5, 3)]
    [InlineData(2, -1, 5, 1)]
    [InlineData(4, 1, 5, 4)]
    [InlineData(0, -1, 5, 0)]
    [InlineData(-1, 1, 5, 0)]
    [InlineData(-1, -1, 5, 4)]
    [InlineData(-1, 1, 0, -1)]
    public void AdjacentIndex_ClampsAtEnds(int current, int delta, int count, int expected)
        => Assert.Equal(expected, FolderView.AdjacentIndex(current, delta, count));
}
