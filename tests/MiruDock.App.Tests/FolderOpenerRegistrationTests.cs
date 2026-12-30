using MiruDock.App.Services;

namespace MiruDock.App.Tests;

/// <summary>実際のレジストリには書かない（メモリ上の偽物で確かめる）。</summary>
public class FolderOpenerRegistrationTests
{
    private const string Exe = @"C:\Users\me\AppData\Local\Programs\MiruDock\MiruDock.exe";

    private static (FolderOpenerRegistration Registration, FakeUserRegistry Registry, Func<int> Notified) Create()
    {
        var registry = new FakeUserRegistry();
        var count = 0;
        return (new FolderOpenerRegistration(registry, () => count++), registry, () => count);
    }

    [Fact]
    public void Enable_WritesVerbAndDefault_ForDirectoryAndDrive()
    {
        var (reg, registry, notified) = Create();
        Assert.False(reg.IsEnabled);
        reg.Enable(Exe);
        Assert.True(reg.IsEnabled);
        foreach (var cls in new[] { "Directory", "Drive" })
        {
            Assert.Equal("mirudock", registry.GetValue($@"Software\Classes\{cls}\shell", ""));
            Assert.Equal("MiruDock で開く", registry.GetValue($@"Software\Classes\{cls}\shell\mirudock", ""));
            // ドライブは "C:\" を囲むと C:" に壊れるので囲まない
            var expected = cls == "Drive" ? $"\"{Exe}\" %1" : $"\"{Exe}\" \"%1\"";
            Assert.Equal(expected, registry.GetValue($@"Software\Classes\{cls}\shell\mirudock\command", ""));
        }
        Assert.DoesNotContain(registry.Keys.Keys, k => k.Contains(@"Classes\Folder", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, notified());
    }

    [Fact]
    public void Disable_WithoutPreviousDefault_DeletesDefaultAndVerb()
    {
        var (reg, registry, notified) = Create();
        reg.Enable(Exe);
        reg.Disable();
        Assert.False(reg.IsEnabled);
        Assert.Null(registry.GetValue(@"Software\Classes\Directory\shell", ""));
        Assert.Null(registry.GetValue(@"Software\Classes\Drive\shell", ""));
        Assert.DoesNotContain(registry.Keys.Keys, k => k.EndsWith(@"\mirudock", StringComparison.OrdinalIgnoreCase) || k.Contains(@"\mirudock\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(registry.Keys.Keys, k => k.StartsWith(@"Software\MiruDock", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, notified());
    }

    [Fact]
    public void Disable_RestoresPreviousDefaultExactly()
    {
        var (reg, registry, _) = Create();
        registry.SetValue(@"Software\Classes\Directory\shell", "", "opus");
        registry.SetValue(@"Software\Classes\Drive\shell", "", "");
        registry.SetValue(@"Software\Classes\Directory\shell\opus\command", "", "dopus.exe \"%1\"");
        var before = registry.Snapshot();

        reg.Enable(Exe);
        Assert.Equal("opus", registry.GetValue(FolderOpenerRegistration.BackupKey, "Directory"));
        Assert.Equal("", registry.GetValue(FolderOpenerRegistration.BackupKey, "Drive"));

        reg.Disable();
        var after = registry.Snapshot();
        Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (var (key, values) in before) Assert.Equal(values.OrderBy(v => v.Key), after[key].OrderBy(v => v.Key));
    }

    [Fact]
    public void EnableTwice_KeepsOriginalBackup()
    {
        var (reg, registry, _) = Create();
        registry.SetValue(@"Software\Classes\Directory\shell", "", "opus");
        reg.Enable(Exe);
        reg.Enable(Exe);
        Assert.Equal("opus", registry.GetValue(FolderOpenerRegistration.BackupKey, "Directory"));
        reg.Disable();
        Assert.Equal("opus", registry.GetValue(@"Software\Classes\Directory\shell", ""));
    }

    [Fact]
    public void Disable_DoesNotOverwrite_DefaultChangedByAnotherApp()
    {
        var (reg, registry, _) = Create();
        registry.SetValue(@"Software\Classes\Directory\shell", "", "opus");
        reg.Enable(Exe);
        registry.SetValue(@"Software\Classes\Directory\shell", "", "other");
        reg.Disable();
        Assert.Equal("other", registry.GetValue(@"Software\Classes\Directory\shell", ""));
        Assert.Null(registry.GetValue(@"Software\Classes\Directory\shell\mirudock\command", ""));
    }

    [Fact]
    public void IsEnabled_RequiresBothClasses()
    {
        var (reg, registry, _) = Create();
        reg.Enable(Exe);
        registry.DeleteTree(@"Software\Classes\Drive\shell\mirudock");
        Assert.False(reg.IsEnabled);
    }

    [Fact]
    public void ResolveExePath_PrefersInstalledCopy()
    {
        var installed = @"C:\L\Programs\MiruDock\MiruDock.exe";
        Assert.Equal(installed, FolderOpenerRegistration.ResolveExePath(@"C:\L", @"D:\dev\MiruDock.exe", p => p == installed));
        Assert.Equal(@"D:\dev\MiruDock.exe", FolderOpenerRegistration.ResolveExePath(@"C:\L", @"D:\dev\MiruDock.exe", _ => false));
    }
}
