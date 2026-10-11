using FileDock.Core.Paths;
using FileDock.Core.Settings;

namespace FileDock.Core.Tests;

public class JsonSettingsStoreTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void OverrideDirectoryIsUsed()
    {
        var store = new JsonSettingsStore(_temp.Combine("data"));
        Assert.Equal(_temp.Combine("data"), store.DataDirectory);
    }

    [Fact]
    public void MissingFileGivesDefaults()
    {
        var s = new JsonSettingsStore(_temp.Combine("data")).Load();
        Assert.True(s.RestoreSessionOnStartup);
        Assert.Equal(24, s.TabTitleMaxUnits);
        Assert.Empty(s.Favorites);
    }

    [Fact]
    public void RoundTrip()
    {
        var store = new JsonSettingsStore(_temp.Combine("data"));
        var s = new AppSettings
        {
            ShowHiddenFiles = true,
            ShowFileExtensions = false,
            TabTitleMaxUnits = 30,
            ListFontSize = 14.5,
            DefaultPathCopyFormat = PathCopyFormat.Quoted,
            TagDatabasePath = @"D:\tags.db",
            Favorites = [new FavoriteFolder("作業", @"C:\work")],
            PollingIntervalSeconds = 7,
            StartupFolder = @"C:\start",
            RestoreSessionOnStartup = false,
        };
        store.Save(s);
        var json = File.ReadAllText(Path.Combine(store.DataDirectory, "settings.json"));
        Assert.Contains("\"Quoted\"", json);
        Assert.Contains("\n", json);
        Assert.False(File.Exists(Path.Combine(store.DataDirectory, "settings.json.tmp")));

        var loaded = new JsonSettingsStore(_temp.Combine("data")).Load();
        Assert.True(loaded.ShowHiddenFiles);
        Assert.False(loaded.ShowFileExtensions);
        Assert.Equal(30, loaded.TabTitleMaxUnits);
        Assert.Equal(14.5, loaded.ListFontSize);
        Assert.Equal(PathCopyFormat.Quoted, loaded.DefaultPathCopyFormat);
        Assert.Equal(@"D:\tags.db", loaded.TagDatabasePath);
        Assert.Equal([new FavoriteFolder("作業", @"C:\work")], loaded.Favorites);
        Assert.Equal(7, loaded.PollingIntervalSeconds);
        Assert.Equal(@"C:\start", loaded.StartupFolder);
        Assert.False(loaded.RestoreSessionOnStartup);

        store.Save(new AppSettings { TabTitleMaxUnits = 10 });
        Assert.Equal(10, store.Load().TabTitleMaxUnits);
    }

    [Fact]
    public void UnknownAndMissingKeys()
    {
        var dir = _temp.Dir("data");
        File.WriteAllText(Path.Combine(dir, "settings.json"), """{ "TabTitleMaxUnits": 12, "Unknown": 1, "Favorites": null }""");
        var s = new JsonSettingsStore(dir).Load();
        Assert.Equal(12, s.TabTitleMaxUnits);
        Assert.True(s.ShowFileExtensions);
        Assert.NotNull(s.Favorites);
        Assert.True(s.QuickLookOnSpace);
    }

    [Fact]
    public void QuickLookOnSpace_DefaultsOn_AndRoundTripsOff()
    {
        Assert.True(new AppSettings().QuickLookOnSpace);
        var store = new JsonSettingsStore(_temp.Combine("data"));
        store.Save(new AppSettings { QuickLookOnSpace = false });
        Assert.False(store.Load().QuickLookOnSpace);
    }

    [Fact]
    public void Theme_DefaultsToSystem_AndRoundTripsAsName()
    {
        var store = new JsonSettingsStore(_temp.Combine("data"));
        Assert.Equal(AppTheme.System, store.Load().Theme);
        store.Save(new AppSettings { Theme = AppTheme.Dark });
        Assert.Contains("\"Theme\": \"Dark\"", File.ReadAllText(Path.Combine(store.DataDirectory, "settings.json")));
        Assert.Equal(AppTheme.Dark, store.Load().Theme);
    }

    [Fact]
    public void CorruptFileIsBackedUp()
    {
        var dir = _temp.Dir("data");
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{ this is not json");
        var s = new JsonSettingsStore(dir).Load();
        Assert.Equal(24, s.TabTitleMaxUnits);
        Assert.False(File.Exists(path));
        Assert.Equal("{ this is not json", File.ReadAllText(path + ".bak"));
    }
}
