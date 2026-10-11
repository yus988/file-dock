using System.IO;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;
using Windows.Storage;

namespace FileDock.App.Tests;

/// <summary>並びを付けて開く（DESIGN 4.3）の判定とクエリ。アプリは起動しない（LaunchFileAsync は呼ばない）。</summary>
public sealed class NeighborLauncherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));

    public NeighborLauncherTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
    }

    [Theory]
    [InlineData(SortColumn.Name, "System.ItemNameDisplay")]
    [InlineData(SortColumn.Date, "System.DateModified")]
    [InlineData(SortColumn.Created, "System.DateCreated")]
    [InlineData(SortColumn.Type, "System.ItemTypeText")]
    [InlineData(SortColumn.Size, "System.Size")]
    [InlineData(SortColumn.Extension, "System.FileExtension")]
    [InlineData(SortColumn.Tags, null)]
    [InlineData(SortColumn.Location, null)]
    public void SortProperty_MapsColumns(SortColumn column, string? expected)
        => Assert.Equal(expected, NeighborLauncher.SortProperty(column));

    [Theory]
    [InlineData(@"C:\pics\a.jpg", true)]
    [InlineData(@"C:\pics\a.PNG", true)]
    [InlineData(@"C:\videos\a.mp4", true)]
    [InlineData(@"C:\music\a.flac", true)]
    [InlineData(@"C:\docs\a.pdf", false)]
    [InlineData(@"C:\docs\a.txt", false)]
    [InlineData(@"C:\docs\a.docx", false)]
    [InlineData(@"C:\docs\noext", false)]
    [InlineData(@"\\server\share\a.jpg", false)]
    public void ShouldUseNeighbors_FolderTab(string path, bool expected)
        => Assert.Equal(expected, NeighborLauncher.ShouldUseNeighbors(ItemSourceKind.Folder, path));

    [Fact]
    public void ShouldUseNeighbors_TagTabKeepsShellExecute()
        => Assert.False(NeighborLauncher.ShouldUseNeighbors(ItemSourceKind.Collection, @"C:\pics\a.jpg"));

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

    private async Task<StorageFolder> MakeFolderAsync()
    {
        // 名前・更新日時・サイズでそれぞれ違う並びになるように作る。フォルダは列挙されない（ファイルだけのクエリ）
        (string Name, int Days, int Kb)[] files = [("b10.jpg", 3, 2), ("a2.png", 1, 5), ("C1.jpg", 5, 1), ("a10.mp4", 2, 4), ("z.bmp", 4, 3)];
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Local);
        foreach (var (name, days, kb) in files)
        {
            var p = Path.Combine(_dir, name);
            File.WriteAllBytes(p, new byte[kb * 1000]);
            File.SetLastWriteTime(p, t.AddDays(days));
        }
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        return await StorageFolder.GetFolderFromPathAsync(_dir);
    }

    [Theory]
    [InlineData(SortColumn.Name, false, "a2.png,a10.mp4,b10.jpg,C1.jpg,z.bmp")]
    [InlineData(SortColumn.Name, true, "z.bmp,C1.jpg,b10.jpg,a10.mp4,a2.png")]
    [InlineData(SortColumn.Date, false, "a2.png,a10.mp4,b10.jpg,z.bmp,C1.jpg")]
    [InlineData(SortColumn.Date, true, "C1.jpg,z.bmp,b10.jpg,a10.mp4,a2.png")]
    [InlineData(SortColumn.Size, false, "C1.jpg,b10.jpg,z.bmp,a10.mp4,a2.png")]
    [InlineData(SortColumn.Size, true, "a2.png,a10.mp4,z.bmp,b10.jpg,C1.jpg")]
    public async Task CreateQuery_EnumeratesInListOrder(SortColumn column, bool descending, string expected)
    {
        var folder = await MakeFolderAsync();
        var query = await NeighborLauncher.CreateQueryAsync(folder, column, descending);
        Assert.NotNull(query);
        var files = await query.GetFilesAsync();
        Assert.Equal(expected, string.Join(",", files.Select(f => f.Name)));
    }

    // ライブラリ外のフォルダでは列挙が E_INVALIDARG になる並べ替え・対応するプロパティが無い列は、開く前に null（ShellExecuteEx に戻す）
    [Theory]
    [InlineData(SortColumn.Created)]
    [InlineData(SortColumn.Type)]
    [InlineData(SortColumn.Extension)]
    [InlineData(SortColumn.Tags)]
    public async Task CreateQuery_UnsupportedSortReturnsNull(SortColumn column)
    {
        var folder = await MakeFolderAsync();
        Assert.Null(await NeighborLauncher.CreateQueryAsync(folder, column, descending: false));
    }
}
