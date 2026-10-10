using FileDock.Core.FileSystem;
using FileDock.Core.Models;
using FileDock.Core.Navigation;

namespace FileDock.Core.Tests;

public class ListingDiffTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0);

    private static FileEntry E(string name, long size = 1, DateTime? time = null, FileAttributes attr = FileAttributes.Archive)
        => new(@"C:\d\" + name, name, false, size, time ?? T0, T0, attr);

    [Fact]
    public void AddRemoveUpdate()
    {
        var before = new[] { E("a.txt"), E("b.txt"), E("c.txt"), E("d.txt") };
        var after = new[] { E("a.txt"), E("B.TXT"), E("c.txt", size: 2), E("d.txt", time: T0.AddSeconds(1)), E("e.txt") };
        var diff = ListingDiff.Compute(before, after);

        Assert.Equal(["e.txt"], diff.Added.Select(e => e.Name));
        Assert.Empty(diff.RemovedPaths);
        Assert.Equal(["B.TXT", "c.txt", "d.txt"], diff.Updated.Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Removed()
    {
        var diff = ListingDiff.Compute([E("a"), E("b")], [E("a")]);
        Assert.Equal([@"C:\d\b"], diff.RemovedPaths);
        Assert.Empty(diff.Added);
        Assert.Empty(diff.Updated);
    }

    [Fact]
    public void AttributeChangeIsUpdate()
    {
        var diff = ListingDiff.Compute([E("a")], [E("a", attr: FileAttributes.Hidden)]);
        Assert.Single(diff.Updated);
    }

    [Fact]
    public void CreationTimeChangeIsUpdate()
    {
        var changed = E("a") with { CreationTime = T0.AddYears(-20) };
        var diff = ListingDiff.Compute([E("a")], [changed]);
        Assert.Equal([changed], diff.Updated);
    }

    [Fact]
    public void Identical()
    {
        var diff = ListingDiff.Compute([E("a"), E("b")], [E("b"), E("a")]);
        Assert.Empty(diff.Added);
        Assert.Empty(diff.RemovedPaths);
        Assert.Empty(diff.Updated);
    }
}

public class NavigationHistoryTests
{
    [Fact]
    public void BackAndForward()
    {
        var h = new NavigationHistory<string>();
        Assert.Null(h.Current);
        Assert.False(h.CanGoBack);
        h.Navigate("a");
        h.Navigate("b");
        h.Navigate("c");
        Assert.Equal("c", h.Current);
        Assert.Equal(["b", "a"], h.BackItems);
        Assert.Equal("b", h.GoBack());
        Assert.Equal("a", h.GoBack());
        Assert.False(h.CanGoBack);
        Assert.True(h.CanGoForward);
        Assert.Equal(["b", "c"], h.ForwardItems);
        Assert.Equal("b", h.GoForward());
        Assert.Throws<InvalidOperationException>(() => new NavigationHistory<string>().GoBack());
    }

    [Fact]
    public void NavigateTruncatesForward()
    {
        var h = new NavigationHistory<string>();
        h.Navigate("a");
        h.Navigate("b");
        h.Navigate("c");
        h.GoBack();
        h.GoBack();
        h.Navigate("x");
        Assert.False(h.CanGoForward);
        Assert.Equal(["a"], h.BackItems);
        Assert.Equal("x", h.Current);
    }

    [Fact]
    public void SameAsCurrentIsIgnored()
    {
        var h = new NavigationHistory<string>();
        h.Navigate("a");
        h.Navigate("a");
        Assert.False(h.CanGoBack);
    }

    [Fact]
    public void CapacityDropsOldest()
    {
        var h = new NavigationHistory<string>(3);
        foreach (var s in new[] { "a", "b", "c", "d", "e" }) h.Navigate(s);
        Assert.Equal(["d", "c"], h.BackItems);
        h.GoBack();
        h.GoBack();
        Assert.False(h.CanGoBack);
        Assert.Equal("c", h.Current);
    }

    [Fact]
    public void ReplaceCurrent()
    {
        var h = new NavigationHistory<string>();
        h.Navigate("a");
        h.Navigate("b");
        h.ReplaceCurrent("B2");
        Assert.Equal("B2", h.Current);
        Assert.Equal(["a"], h.BackItems);
        h.GoBack();
        Assert.Equal(["B2"], h.ForwardItems);

        var empty = new NavigationHistory<string>();
        empty.ReplaceCurrent("z");
        Assert.Equal("z", empty.Current);
    }
}

public class DirectoryListerTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task ListsAllIncludingHidden()
    {
        _temp.File("a.txt", "12345");
        var hidden = _temp.File("hidden.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        _temp.Dir("sub");
        _temp.File(@"sub\deep.txt"); // 直下ではないので出ない

        var entries = await new DirectoryLister().ListAsync(_temp.Path);
        Assert.Equal(["a.txt", "hidden.txt", "sub"], entries.Select(e => e.Name).Order());
        var a = entries.Single(e => e.Name == "a.txt");
        Assert.Equal(5, a.Size);
        Assert.False(a.IsDirectory);
        Assert.Equal(Path.Combine(_temp.Path, "a.txt"), a.FullPath);
        Assert.True(entries.Single(e => e.Name == "hidden.txt").IsHidden);
        var sub = entries.Single(e => e.Name == "sub");
        Assert.True(sub.IsDirectory);
        Assert.Equal(0, sub.Size);
    }

    [Fact]
    public async Task MissingFolderThrows()
        => await Assert.ThrowsAsync<DirectoryNotFoundException>(() => new DirectoryLister().ListAsync(_temp.Combine("nope")));

    [Fact]
    public async Task AccessDeniedFolderThrows()
    {
        // 管理者でなければ System Volume Information は開けない。開けてしまう環境では検証を省く
        var svi = @"C:\System Volume Information";
        if (!Directory.Exists(svi)) return;
        var canOpen = true;
        try
        {
            using var e = new DirectoryInfo(svi).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false }).GetEnumerator();
            e.MoveNext();
        }
        catch (UnauthorizedAccessException)
        {
            canOpen = false;
        }
        if (canOpen) return;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new DirectoryLister().ListAsync(svi));
    }

    [Fact]
    public async Task Cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DirectoryLister().ListAsync(_temp.Path, cts.Token));
    }

    [Fact]
    public void TryGetEntry()
    {
        var f = _temp.File("x.bin", "abc");
        var lister = new DirectoryLister();
        var e = lister.TryGetEntry(f);
        Assert.NotNull(e);
        Assert.Equal(3, e.Size);
        Assert.True(lister.TryGetEntry(_temp.Path)!.IsDirectory);
        Assert.Null(lister.TryGetEntry(_temp.Combine("missing")));
    }
}
