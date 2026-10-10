using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Models;
using FileDock.Core.Settings;
using FileDock.Core.Tags;
using FileDock.Shell;

namespace FileDock.App.Tests;

public class ListColumnLayoutTests
{
    private static string Keys(IEnumerable<ListColumnSetting> layout) => string.Join(",", layout.Select(c => c.Visible ? c.Key : $"-{c.Key}"));

    [Fact]
    public void Null_IsDefault()
    {
        var layout = ListColumnLayout.Normalize(null);
        Assert.Equal("name,location,modified,type,size,tags,-created,-extension", Keys(layout));
        // フォルダのタブでは場所を出さない
        Assert.Equal("name,modified,type,size,tags", Keys(ListColumnLayout.Shown(layout, showLocation: false)));
        Assert.Equal("name,location,modified,type,size,tags", Keys(ListColumnLayout.Shown(layout, showLocation: true)));
    }

    [Fact]
    public void Default_HasEveryDefinedKeyOnce()
        => Assert.Equal(ListColumnLayout.Definitions.Select(d => d.Key).Order(), ListColumnLayout.Default.Select(c => c.Key).Order());

    [Fact]
    public void Normalize_DropsUnknownAndDuplicates_AppendsMissingHidden()
    {
        var layout = ListColumnLayout.Normalize(
        [
            new("size", true, 70),
            new("bogus", true, 100),
            new("NAME", true, 300),
            new("size", false, 10),
            null,
        ]);
        Assert.Equal("size,name,-modified,-created,-type,-tags,-extension,-location", Keys(layout));
        Assert.Equal(70, layout[0].Width);
        Assert.Equal(128, layout.Single(c => c.Key == "modified").Width);
    }

    [Fact]
    public void Normalize_NameIsAlwaysVisible_ButMayBeMoved()
    {
        var layout = ListColumnLayout.Normalize([new("modified", true, 128), new("name", false, 300)]);
        Assert.Equal("modified,name", Keys(layout.Take(2)));
        Assert.True(layout[1].Visible);
    }

    [Fact]
    public void Normalize_MissingName_IsInsertedFirst()
        => Assert.Equal("name", ListColumnLayout.Normalize([new("size", true, 90)])[0].Key);

    [Theory]
    [InlineData(0, 90)]
    [InlineData(-5, 90)]
    [InlineData(double.NaN, 90)]
    [InlineData(5, ListColumnLayout.MinWidth)]
    [InlineData(1e9, ListColumnLayout.MaxWidth)]
    [InlineData(123.5, 123.5)]
    public void Normalize_Width(double saved, double expected)
        => Assert.Equal(expected, ListColumnLayout.Normalize([new("size", true, saved)]).Single(c => c.Key == "size").Width);

    [Fact]
    public void Toggle_NeverHidesName()
    {
        var layout = ListColumnLayout.Normalize(null);
        Assert.True(ListColumnLayout.Toggle(layout, "name")[0].Visible);
        var toggled = ListColumnLayout.Toggle(layout, "created");
        Assert.True(toggled.Single(c => c.Key == "created").Visible);
        Assert.False(ListColumnLayout.Toggle(toggled, "created").Single(c => c.Key == "created").Visible);
    }

    [Fact]
    public void IsSortHidden()
    {
        var layout = ListColumnLayout.Toggle(ListColumnLayout.Normalize(null), "tags");
        Assert.True(ListColumnLayout.IsSortHidden(layout, SortColumn.Tags));
        Assert.True(ListColumnLayout.IsSortHidden(layout, SortColumn.Created));
        Assert.False(ListColumnLayout.IsSortHidden(layout, SortColumn.Date));
        Assert.False(ListColumnLayout.IsSortHidden(layout, SortColumn.Name));
    }

    [Fact]
    public void ApplyShownOrder_KeepsHiddenAndLocationSlots()
    {
        // フォルダのタブ: 場所（位置 1）と非表示の列は出ていない。出ている列の並べ替えはその位置にだけ入る
        var layout = ListColumnLayout.Normalize(null);
        var moved = ListColumnLayout.ApplyShownOrder(layout, ["size", "name", "modified", "type", "tags"]);
        Assert.Equal("size,location,name,modified,type,tags,-created,-extension", Keys(moved));
    }

    [Fact]
    public void ApplyShownOrder_MismatchIsIgnored()
    {
        var layout = ListColumnLayout.Normalize(null);
        Assert.Equal(Keys(layout), Keys(ListColumnLayout.ApplyShownOrder(layout, ["size", "name", "created"])));
        Assert.Equal(Keys(layout), Keys(ListColumnLayout.ApplyShownOrder(layout, ["name", "name"])));
    }

    [Fact]
    public void WithWidths_UpdatesOnlyGivenKeys()
    {
        var layout = ListColumnLayout.WithWidths(ListColumnLayout.Normalize(null), new Dictionary<string, double> { ["type"] = 200, ["size"] = -1 });
        Assert.Equal(200, layout.Single(c => c.Key == "type").Width);
        Assert.Equal(90, layout.Single(c => c.Key == "size").Width);
        Assert.True(ListColumnLayout.SameAs(ListColumnLayout.Normalize(null), ListColumnLayout.Normalize(null)));
        Assert.False(ListColumnLayout.SameAs(ListColumnLayout.Normalize(null), layout));
    }

    [Fact]
    public void EverySortColumnHasDefinition()
    {
        foreach (var column in Enum.GetValues<SortColumn>()) Assert.NotNull(ListColumnLayout.FindBySort(column));
    }
}

public sealed class ItemComparerColumnTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));
    private readonly SqliteTagStore _store;
    private readonly TagCatalog _tags;
    private readonly FileItemContext _context;

    public ItemComparerColumnTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SqliteTagStore(Path.Combine(_dir, "tags.db"));
        _tags = new TagCatalog(_store, Dispatcher.CurrentDispatcher);
        _context = new FileItemContext(new NullIcons(), _tags, a => a());
    }

    public void Dispose()
    {
        _tags.Dispose();
        _store.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private FileItemViewModel Item(string name, bool dir = false, int createdDay = 1)
        => new(_context, new FileEntry(@"C:\x\" + name, name, dir, 0, new DateTime(2026, 1, 1), new DateTime(2026, 1, createdDay), dir ? FileAttributes.Directory : FileAttributes.Normal), null);

    private static string Sorted(IEnumerable<FileItemViewModel> items, SortColumn column, bool desc = false)
    {
        var list = items.ToList();
        list.Sort(new ItemComparer(column, desc));
        return string.Join(",", list.Select(i => i.Name));
    }

    [Fact]
    public void Created_FoldersFirst_ThenByCreationTime()
    {
        var items = new[] { Item("a.txt", createdDay: 3), Item("b.txt", createdDay: 1), Item("dir", dir: true, createdDay: 9), Item("c.txt", createdDay: 2) };
        Assert.Equal("dir,b.txt,c.txt,a.txt", Sorted(items, SortColumn.Created));
        // 降順でもフォルダは先頭
        Assert.Equal("dir,a.txt,c.txt,b.txt", Sorted(items, SortColumn.Created, desc: true));
    }

    [Fact]
    public void Extension_IgnoresCase_TiesByNaturalName()
    {
        var items = new[] { Item("file10.TXT"), Item("file2.txt"), Item("b.doc"), Item("noext"), Item("sub", dir: true) };
        Assert.Equal("sub,noext,b.doc,file2.txt,file10.TXT", Sorted(items, SortColumn.Extension));
    }

    [Fact]
    public void ItemTexts()
    {
        Assert.Equal("txt", Item("a.b.txt").ExtensionText);
        Assert.Equal(string.Empty, Item("dir.x", dir: true).ExtensionText);
        Assert.Equal("2026/01/05 00:00", Item("a", createdDay: 5).CreatedText);
    }

    private sealed class NullIcons : IIconProvider
    {
        public ImageSource? TryGetCached(string path, bool isDirectory, IconSize size) => null;
        public Task<ImageSource> GetIconAsync(string path, bool isDirectory, IconSize size) => Task.FromResult<ImageSource>(new DrawingImage());
        public string GetTypeName(string path, bool isDirectory) => isDirectory ? "フォルダー" : "ファイル";
    }
}
