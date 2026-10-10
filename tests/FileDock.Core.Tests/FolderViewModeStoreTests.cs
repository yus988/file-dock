using FileDock.Core.Settings;

namespace FileDock.Core.Tests;

public class FolderViewModeStoreTests
{
    [Fact]
    public void SetAndGet_PersistAcrossInstances_CaseInsensitive()
    {
        using var dir = new TempDir();
        var file = dir.Combine(FolderViewModeStore.FileName);
        var store = new FolderViewModeStore(file);
        Assert.Null(store.Get(@"C:\Photos"));
        store.Set(@"C:\Photos", ViewMode.LargeIcons);
        store.Set(@"D:\Work\", ViewMode.Tiles);
        Assert.Null(store.LastSaveError);
        Assert.True(File.Exists(file));
        Assert.False(File.Exists(file + ".tmp"));

        var reloaded = new FolderViewModeStore(file);
        Assert.Equal(ViewMode.LargeIcons, reloaded.Get(@"c:\photos"));
        Assert.Equal(ViewMode.Tiles, reloaded.Get(@"D:\WORK"));
        Assert.Equal(2, reloaded.Count);
    }

    [Fact]
    public void Set_Overwrites()
    {
        var store = new FolderViewModeStore(null);
        store.Set(@"C:\a", ViewMode.LargeIcons);
        store.Set(@"C:\A", ViewMode.Details);
        Assert.Equal(ViewMode.Details, store.Get(@"C:\a"));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void Capacity_EvictsLeastRecentlyUsed()
    {
        using var dir = new TempDir();
        var file = dir.Combine(FolderViewModeStore.FileName);
        var store = new FolderViewModeStore(file, capacity: 3);
        store.Set(@"C:\1", ViewMode.Tiles);
        store.Set(@"C:\2", ViewMode.Tiles);
        store.Set(@"C:\3", ViewMode.Tiles);
        Assert.NotNull(store.Get(@"C:\1")); // 1 を最近使った側へ
        store.Set(@"C:\4", ViewMode.Tiles); // 最も古い 2 が消える
        Assert.Null(store.Get(@"C:\2"));
        Assert.NotNull(store.Get(@"C:\1"));
        Assert.NotNull(store.Get(@"C:\4"));
        Assert.Equal(3, store.Count);

        var reloaded = new FolderViewModeStore(file, capacity: 3);
        Assert.Null(reloaded.Get(@"C:\2"));
        Assert.Equal(3, reloaded.Count);
    }

    [Fact]
    public void DefaultCapacity_Is1000()
    {
        var store = new FolderViewModeStore(null);
        for (var i = 0; i < 1005; i++) store.Set($@"C:\f{i}", ViewMode.MediumIcons);
        Assert.Equal(1000, store.Count);
        Assert.Null(store.Get(@"C:\f0"));
        Assert.NotNull(store.Get(@"C:\f1004"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"folders\":[{\"path\":\"C:\\\\x\",\"mode\":\"bogus\"}]}")]
    public void CorruptFile_IsIgnored_AndRewrittenOnSet(string content)
    {
        using var dir = new TempDir();
        var file = dir.Combine(FolderViewModeStore.FileName);
        File.WriteAllText(file, content);
        var store = new FolderViewModeStore(file);
        Assert.Equal(0, store.Count);
        store.Set(@"C:\y", ViewMode.ExtraLargeIcons);
        Assert.Equal(ViewMode.ExtraLargeIcons, new FolderViewModeStore(file).Get(@"C:\y"));
    }

    [Fact]
    public void InvalidEntries_AreSkipped()
    {
        using var dir = new TempDir();
        var file = dir.Combine(FolderViewModeStore.FileName);
        File.WriteAllText(file, "{\"folders\":[null,{\"path\":null,\"mode\":\"tiles\"},{\"path\":\"C:\\\\ok\",\"mode\":\"largeIcons\"},{\"path\":\"C:\\\\num\",\"mode\":42}]}");
        var store = new FolderViewModeStore(file);
        Assert.Equal(ViewMode.LargeIcons, store.Get(@"C:\ok"));
        Assert.Null(store.Get(@"C:\num"));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void EmptyPath_IsIgnored()
    {
        var store = new FolderViewModeStore(null);
        store.Set("", ViewMode.Tiles);
        store.Set("   ", ViewMode.Tiles);
        Assert.Equal(0, store.Count);
        Assert.Null(store.Get(""));
    }
}
