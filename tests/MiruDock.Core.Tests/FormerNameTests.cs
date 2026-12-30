using MiruDock.Core.Settings;

namespace MiruDock.Core.Tests;

/// <summary>前の名前（FileDock）のデータの引き継ぎ（DESIGN 8.2）。</summary>
public sealed class FormerNameTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mirudock-former-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Put(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    [Fact]
    public void New_user_gets_the_current_name()
    {
        Assert.Equal(Path.Combine(_root, "MiruDock"), FormerName.ResolveDataDirectory(_root));
        Assert.False(FormerName.MoveDataDirectory(_root));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public void Resolving_uses_the_former_folder_and_moves_nothing()
    {
        Put(@"FileDock\tags.db", "tags");
        Put(@"MiruDock\logs\a.log", "log"); // ログだけのフォルダーは、使っているデータと数えない
        Assert.Equal(Path.Combine(_root, "FileDock"), FormerName.ResolveDataDirectory(_root));
        Assert.Equal("tags", Read(@"FileDock\tags.db"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Moves_everything(bool logsAlreadyThere)
    {
        Put(@"FileDock\settings.json", "{}");
        Put(@"FileDock\tags.db", "tags");
        Put(@"FileDock\logs\old.log", "old");
        if (logsAlreadyThere) Put(@"MiruDock\logs\new.log", "new");

        Assert.True(FormerName.MoveDataDirectory(_root));

        Assert.False(Directory.Exists(Path.Combine(_root, "FileDock")));
        Assert.Equal("tags", Read(@"MiruDock\tags.db"));
        Assert.Equal("old", Read(@"MiruDock\logs\old.log"));
        if (logsAlreadyThere) Assert.Equal("new", Read(@"MiruDock.before-move\logs\new.log"));
        Assert.Equal(Path.Combine(_root, "MiruDock"), FormerName.ResolveDataDirectory(_root));
        Assert.False(FormerName.MoveDataDirectory(_root)); // 2 回目は何もしない
    }

    [Fact]
    public void Never_overwrites_current_data()
    {
        Put(@"FileDock\tags.db", "former");
        Put(@"MiruDock\settings.json", "current");
        Assert.False(FormerName.MoveDataDirectory(_root));
        Assert.Equal("former", Read(@"FileDock\tags.db"));
        Assert.Equal(Path.Combine(_root, "MiruDock"), FormerName.ResolveDataDirectory(_root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Data_in_use_stays_where_it_is(bool logsAlreadyThere)
    {
        var db = Put(@"FileDock\tags.db", "tags");
        if (logsAlreadyThere) Put(@"MiruDock\logs\new.log", "new");
        using (new FileStream(db, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            Assert.ThrowsAny<Exception>(() => FormerName.MoveDataDirectory(_root));
        Assert.Equal("tags", Read(@"FileDock\tags.db"));
        Assert.Equal(Path.Combine(_root, "FileDock"), FormerName.ResolveDataDirectory(_root));
        if (logsAlreadyThere) Assert.Equal("new", Read(@"MiruDock\logs\new.log"));
        Assert.True(FormerName.MoveDataDirectory(_root)); // 閉じた後なら移せる
    }

    [Fact]
    public void Panel_ids_are_read_as_the_current_ones()
    {
        const string json = """{"active":"FileDock.Panel.Tags","path":"C:\\work\\FileDock.Panel.txt","title":"FileDock"}""";
        Assert.Equal("""{"active":"MiruDock.Panel.Tags","path":"C:\\work\\FileDock.Panel.txt","title":"FileDock"}""", FormerName.UpdatePanelIds(json));
    }
}
