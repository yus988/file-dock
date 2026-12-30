using System.IO;
using MiruDock.App.Services;

namespace MiruDock.App.Tests;

/// <summary>前の名前（FileDock）で入れた物の引き継ぎ（DESIGN 8.2）。一時フォルダーとメモリ上のレジストリで確かめる。</summary>
public sealed class FormerInstallTests : IDisposable
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileDock";
    private readonly string _root = Directory.CreateTempSubdirectory("mirudock-takeover-").FullName;
    private readonly FakeUserRegistry _registry = new();
    private readonly FormerInstall.Places _at;

    public FormerInstallTests()
    {
        _at = new(Dir("Roaming"), Dir("Local"), Dir("StartMenu"), Dir("Desktop"));
        Put(_at.ExePath);
        Put(_at.FormerExe);
        Put(Path.Combine(_at.FormerDir, "runtimes", "a.dll"));
        Put(Path.Combine(_at.AppData, "FileDock", "tags.db"));
        Put(Path.Combine(_at.LocalAppData, "FileDock", "doc-cache", "a.pdf"));
        Directory.CreateDirectory(_at.TaskbarPins);
        _registry.SetValue(Uninstall, "DisplayName", "FileDock");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private static void Put(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    private void Run() => new FormerInstall(_at, _registry, new FolderOpenerRegistration(_registry, () => { })).Run();

    private static dynamic Link(string path)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        return shell.CreateShortcut(path);
    }

    private static void MakeLink(string path, string target)
    {
        var link = Link(path);
        link.TargetPath = target;
        link.Save();
    }

    private static string Target(string path) => Link(path).TargetPath;

    private void FormerIsTheFolderOpener(string? original)
    {
        foreach (var cls in new[] { "Directory", "Drive" })
        {
            _registry.SetValue($@"Software\Classes\{cls}\shell", "", "filedock");
            _registry.SetValue($@"Software\Classes\{cls}\shell\filedock\command", "", $"\"{_at.FormerExe}\" \"%1\"");
            if (original is not null) _registry.SetValue(@"Software\FileDock\ShellBackup", cls, original);
        }
    }

    [Fact]
    public void Takes_over_the_data_and_removes_the_former_program()
    {
        Run();
        Assert.True(File.Exists(Path.Combine(_at.AppData, "MiruDock", "tags.db")));
        Assert.True(File.Exists(Path.Combine(_at.LocalAppData, "MiruDock", "doc-cache", "a.pdf")));
        Assert.False(Directory.Exists(_at.FormerDir));
        Assert.False(Directory.Exists(_at.FormerDir + ".old"));
        Assert.True(File.Exists(_at.ExePath));
        Assert.Null(_registry.GetValue(Uninstall, "DisplayName"));
        Run(); // 2 回目は何もしない
        Assert.True(File.Exists(Path.Combine(_at.AppData, "MiruDock", "tags.db")));
    }

    [Fact]
    public void Shortcuts_and_the_taskbar_pin_point_to_the_new_program()
    {
        var pin = Path.Combine(_at.TaskbarPins, "FileDock.lnk");
        var other = Path.Combine(_at.TaskbarPins, "Other.lnk");
        MakeLink(pin, _at.FormerExe);
        MakeLink(other, Path.Combine(_root, "other.exe"));
        MakeLink(Path.Combine(_at.StartMenu, "FileDock.lnk"), _at.FormerExe);
        MakeLink(Path.Combine(_at.Desktop, "FileDock.lnk"), _at.FormerExe);
        Run();
        Assert.Equal(_at.ExePath, Target(pin), ignoreCase: true);
        Assert.Equal(Path.Combine(_root, "other.exe"), Target(other), ignoreCase: true);
        Assert.False(File.Exists(Path.Combine(_at.StartMenu, "FileDock.lnk")));
        Assert.False(File.Exists(Path.Combine(_at.Desktop, "FileDock.lnk")));
        Assert.Equal(_at.ExePath, Target(Path.Combine(_at.Desktop, "MiruDock.lnk")), ignoreCase: true);
    }

    [Fact]
    public void A_shortcut_of_the_same_name_to_something_else_stays()
    {
        var link = Path.Combine(_at.Desktop, "FileDock.lnk");
        MakeLink(link, Path.Combine(_root, "another-filedock.exe"));
        Run();
        Assert.True(File.Exists(link));
        Assert.False(File.Exists(Path.Combine(_at.Desktop, "MiruDock.lnk")));
    }

    [Fact]
    public void A_former_program_in_use_stays_whole()
    {
        using (new FileStream(Path.Combine(_at.FormerDir, "runtimes", "a.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) Run();
        Assert.True(File.Exists(_at.FormerExe));
        Assert.Equal("FileDock", _registry.GetValue(Uninstall, "DisplayName"));
        Run(); // 閉じた後なら片付く
        Assert.False(Directory.Exists(_at.FormerDir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other")]
    public void The_folder_opener_is_registered_again_and_keeps_the_original(string? original)
    {
        FormerIsTheFolderOpener(original);
        Run();
        var opener = new FolderOpenerRegistration(_registry, () => { });
        Assert.True(opener.IsEnabled);
        Assert.Contains(_at.ExePath, _registry.GetValue(@"Software\Classes\Directory\shell\mirudock\command", ""));
        Assert.DoesNotContain(_registry.Keys.Keys, k => k.Contains("filedock", StringComparison.OrdinalIgnoreCase));
        opener.Disable(); // オフにすると、FileDock を入れる前に戻る
        Assert.Equal(original, _registry.GetValue(@"Software\Classes\Directory\shell", ""));
        Assert.Equal(original, _registry.GetValue(@"Software\Classes\Drive\shell", ""));
    }

    [Fact]
    public void Folder_opening_is_left_alone_when_it_was_off()
    {
        _registry.SetValue(@"Software\Classes\Directory\shell", "", "other");
        Run();
        Assert.Equal("other", _registry.GetValue(@"Software\Classes\Directory\shell", ""));
        Assert.False(new FolderOpenerRegistration(_registry, () => { }).IsEnabled);
    }
}
