using FileDock.App.Services;

namespace FileDock.App.Tests;

/// <summary>実際のレジストリには書かない（メモリ上の偽物で確かめる）。</summary>
public class FolderOpenerRegistrationTests
{
    private const string Exe = @"C:\Users\me\AppData\Local\Programs\FileDock\FileDock.exe";

    private sealed class FakeRegistry : IUserRegistry
    {
        // キー（大文字小文字無視）→ 値の名前 → 値。キーだけあって値が無い状態も持てる
        public readonly Dictionary<string, Dictionary<string, string>> Keys = new(StringComparer.OrdinalIgnoreCase);

        public string? GetValue(string keyPath, string name) =>
            Keys.TryGetValue(keyPath, out var values) && values.TryGetValue(name, out var v) ? v : null;

        public void SetValue(string keyPath, string name, string value)
        {
            if (!Keys.TryGetValue(keyPath, out var values)) Keys[keyPath] = values = new(StringComparer.OrdinalIgnoreCase);
            values[name] = value;
        }

        public void DeleteValue(string keyPath, string name)
        {
            if (Keys.TryGetValue(keyPath, out var values)) values.Remove(name);
        }

        public void DeleteTree(string keyPath)
        {
            foreach (var key in Keys.Keys.Where(k => k.Equals(keyPath, StringComparison.OrdinalIgnoreCase)
                         || k.StartsWith(keyPath + @"\", StringComparison.OrdinalIgnoreCase)).ToList())
                Keys.Remove(key);
        }

        public Dictionary<string, Dictionary<string, string>> Snapshot() =>
            Keys.ToDictionary(k => k.Key, k => new Dictionary<string, string>(k.Value), StringComparer.OrdinalIgnoreCase);
    }

    private static (FolderOpenerRegistration Registration, FakeRegistry Registry, Func<int> Notified) Create()
    {
        var registry = new FakeRegistry();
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
            Assert.Equal("filedock", registry.GetValue($@"Software\Classes\{cls}\shell", ""));
            Assert.Equal("FileDock で開く", registry.GetValue($@"Software\Classes\{cls}\shell\filedock", ""));
            // ドライブは "C:\" を囲むと C:" に壊れるので囲まない
            var expected = cls == "Drive" ? $"\"{Exe}\" %1" : $"\"{Exe}\" \"%1\"";
            Assert.Equal(expected, registry.GetValue($@"Software\Classes\{cls}\shell\filedock\command", ""));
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
        Assert.DoesNotContain(registry.Keys.Keys, k => k.EndsWith(@"\filedock", StringComparison.OrdinalIgnoreCase) || k.Contains(@"\filedock\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(registry.Keys.Keys, k => k.StartsWith(@"Software\FileDock", StringComparison.OrdinalIgnoreCase));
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
        Assert.Null(registry.GetValue(@"Software\Classes\Directory\shell\filedock\command", ""));
    }

    [Fact]
    public void IsEnabled_RequiresBothClasses()
    {
        var (reg, registry, _) = Create();
        reg.Enable(Exe);
        registry.DeleteTree(@"Software\Classes\Drive\shell\filedock");
        Assert.False(reg.IsEnabled);
    }

    [Fact]
    public void ResolveExePath_PrefersInstalledCopy()
    {
        var installed = @"C:\L\Programs\FileDock\FileDock.exe";
        Assert.Equal(installed, FolderOpenerRegistration.ResolveExePath(@"C:\L", @"D:\dev\FileDock.exe", p => p == installed));
        Assert.Equal(@"D:\dev\FileDock.exe", FolderOpenerRegistration.ResolveExePath(@"C:\L", @"D:\dev\FileDock.exe", _ => false));
    }
}
