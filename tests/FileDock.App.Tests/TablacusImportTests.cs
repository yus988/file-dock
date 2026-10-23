using System.IO;
using FileDock.App.Services;
using FileDock.App.Views;
using FileDock.Core.Settings;
using FileDock.Shell;

namespace FileDock.App.Tests;

public sealed class TablacusImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FileDockAppTests", Guid.NewGuid().ToString("N"));

    public TablacusImportTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 一時フォルダ */ }
    }

    /// <summary>シェルを呼ばない既知の場所（"Dropbox" と shell:Downloads だけ解決できる）。</summary>
    private sealed class FakeKnownLocations(string cloud, string downloads) : IKnownLocations
    {
        public IReadOnlyList<LocationEntry> GetQuickAccess() => [new("Dropbox", cloud, LocationKind.Cloud)];
        public IReadOnlyList<LocationEntry> GetDrives() => [];
        public string? ResolveShellPath(string input)
            => string.Equals(input, "shell:Downloads", StringComparison.OrdinalIgnoreCase) ? downloads : null;
        public IReadOnlyList<LocationEntry> GetExplorerPinned() => GetQuickAccess();
        public IReadOnlyList<string> GetDropboxRoots() => [cloud];
        public Task<IReadOnlyList<LocationEntry>> GetExplorerPinnedAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(GetExplorerPinned());
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private string WriteMenus(params (string Name, string Target)[] items)
    {
        var xml = "<TablacusExplorer><Favorites Base=\"8\" Pos=\"-1\">"
            + string.Concat(items.Select(i => $"<Item Name=\"{i.Name}\" Filter=\"\" Type=\"Open\" Icon=\"\">{i.Target}</Item>"))
            + "</Favorites></TablacusExplorer>";
        var path = Path.Combine(Dir("te"), "config", "menus.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, xml);
        return path;
    }

    [Fact]
    public void ParseCommandLine_DetectsFlagPathAndDataDir()
    {
        Assert.False(TablacusImport.ParseCommandLine([@"C:\x"]).IsImport);

        var a = TablacusImport.ParseCommandLine(["--import-tablacus-favorites", @"C:\te\config\menus.xml", "--data-dir", @"C:\d"]);
        Assert.True(a.IsImport);
        Assert.Equal(@"C:\te\config\menus.xml", a.MenusPath);
        Assert.Equal(@"C:\d", a.DataDirectory);
        Assert.Null(a.Error);

        var b = TablacusImport.ParseCommandLine(["--data-dir", @"C:\d", "--import-tablacus-favorites"]);
        Assert.True(b.IsImport);
        Assert.Null(b.MenusPath);
        Assert.Equal(@"C:\d", b.DataDirectory);

        Assert.NotNull(TablacusImport.ParseCommandLine(["--import-tablacus-favorites", "x.xml", "--capture", "o.png"]).Error);
        Assert.NotNull(TablacusImport.ParseCommandLine(["--import-tablacus-favorites", "--data-dir"]).Error);
    }

    [Fact]
    public void RunHeadless_AppendsToIsolatedSettingsAndIsIdempotent()
    {
        var cloud = Dir("cloud");
        var downloads = Dir("downloads");
        var work = Dir("work");
        var menus = WriteMenus(("PC", "17"), ("Dropbox", "Dropbox"), ("ダウンロード", "ダウンロード"),
            ("作業", work), ("消えた", Path.Combine(_root, "gone")));
        var dataDir = Path.Combine(_root, "data");
        var known = new FakeKnownLocations(cloud, downloads);
        var command = new TablacusImport.CommandLine(true, menus, dataDir, null);

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, TablacusImport.RunHeadless(command, known, output, error));
        Assert.Equal(string.Empty, error.ToString());
        Assert.Contains("追加: 3 件", output.ToString());
        Assert.Contains("消えた", output.ToString());

        var settings = new JsonSettingsStore(dataDir).Load();
        Assert.Equal(
            [("Dropbox", cloud), ("ダウンロード", downloads), ("作業", work)],
            settings.Favorites.Select(f => (f.Name, f.Path)).ToArray());

        // 2 回目は全部重複で、設定は変わらない
        output = new StringWriter();
        Assert.Equal(0, TablacusImport.RunHeadless(command, known, output, error));
        Assert.Contains("追加: 0 件 / すでにある: 3 件", output.ToString());
        Assert.Equal(3, new JsonSettingsStore(dataDir).Load().Favorites.Count);
    }

    [Fact]
    public void RunHeadless_FolderArgumentFindsConfigMenus()
    {
        var work = Dir("work");
        var menus = WriteMenus(("作業", work));
        var teFolder = Path.GetDirectoryName(Path.GetDirectoryName(menus))!;
        var dataDir = Path.Combine(_root, "data");
        var output = new StringWriter();
        var code = TablacusImport.RunHeadless(new TablacusImport.CommandLine(true, teFolder, dataDir, null),
            new FakeKnownLocations(_root, _root), output, new StringWriter());
        Assert.Equal(0, code);
        Assert.Single(new JsonSettingsStore(dataDir).Load().Favorites);
    }

    [Fact]
    public void RunHeadless_MissingFileOrBadXml_ReturnsErrorWithoutSaving()
    {
        var dataDir = Path.Combine(_root, "data");
        var known = new FakeKnownLocations(_root, _root);
        var error = new StringWriter();
        Assert.Equal(2, TablacusImport.RunHeadless(new TablacusImport.CommandLine(true, Path.Combine(_root, "none.xml"), dataDir, null),
            known, new StringWriter(), error));
        Assert.Contains("見つかりません", error.ToString());

        var bad = Path.Combine(_root, "bad.xml");
        File.WriteAllText(bad, "<TablacusExplorer><Favorites>");
        Assert.Equal(1, TablacusImport.RunHeadless(new TablacusImport.CommandLine(true, bad, dataDir, null),
            known, new StringWriter(), new StringWriter()));
        Assert.False(File.Exists(Path.Combine(dataDir, "settings.json")));
    }

    [Fact]
    public void RunHeadless_DefaultDataDirWhileAppRunning_RefusesWithExit3()
    {
        var menus = WriteMenus(("作業", Dir("work2")));
        var error = new StringWriter();
        var asked = false;
        var code = TablacusImport.RunHeadless(new TablacusImport.CommandLine(true, menus, null, null),
            new FakeKnownLocations(_root, _root), new StringWriter(), error, () => asked = true);
        Assert.True(asked);
        Assert.Equal(TablacusImport.ExitAppRunning, code);
        Assert.Contains("起動中", error.ToString());
    }

    [Fact]
    public void RunHeadless_ExplicitDataDir_DoesNotCheckRunningApp()
    {
        var menus = WriteMenus(("作業", Dir("work3")));
        var dataDir = Path.Combine(_root, "data3");
        var code = TablacusImport.RunHeadless(new TablacusImport.CommandLine(true, menus, dataDir, null),
            new FakeKnownLocations(_root, _root), new StringWriter(), new StringWriter(), () => throw new InvalidOperationException("呼ばれない"));
        Assert.Equal(0, code);
    }

    [Fact]
    public void RunHeadless_UnreadableSettings_FailsWithoutOverwriting()
    {
        var menus = WriteMenus(("作業", Dir("work4")));
        var dataDir = Path.Combine(_root, "data4");
        Directory.CreateDirectory(dataDir);
        var settingsPath = Path.Combine(dataDir, "settings.json");
        const string original = "{\"ShowHiddenFiles\": true}";
        File.WriteAllText(settingsPath, original);
        int code;
        using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            code = TablacusImport.RunHeadless(new TablacusImport.CommandLine(true, menus, dataDir, null),
                new FakeKnownLocations(_root, _root), new StringWriter(), new StringWriter());
        }
        Assert.Equal(1, code);
        Assert.Equal(original, File.ReadAllText(settingsPath));
    }

    [Fact]
    public void ToggleSection_AddsAndRemovesIgnoringCase()
    {
        var a = QuickAccessPanel.ToggleSection([], "drives");
        Assert.Equal(["drives"], a);
        var b = QuickAccessPanel.ToggleSection(["quick", "DRIVES", "quick"], "drives");
        Assert.Equal(["quick"], b);
    }
}
