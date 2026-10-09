using System.Collections.Concurrent;
using FileDock.Core.FileSystem;

namespace FileDock.Core.Tests;

public class FolderWatcherTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private readonly TempDir _temp = new();
    private readonly string _watched;

    public FolderWatcherTests()
    {
        _watched = _temp.Dir("watched");
    }

    public void Dispose() => _temp.Dispose();

    private sealed class Recorder : IDisposable
    {
        private int _concurrent;
        public ConcurrentQueue<FolderChangeBatch> Batches { get; } = new();
        public bool OverlapDetected { get; private set; }
        public FolderWatcher Watcher { get; }

        public Recorder(FolderWatcher watcher)
        {
            Watcher = watcher;
            watcher.Changed += (_, b) =>
            {
                if (Interlocked.Increment(ref _concurrent) > 1) OverlapDetected = true;
                Thread.Sleep(5);
                Batches.Enqueue(b);
                Interlocked.Decrement(ref _concurrent);
            };
            watcher.Start();
        }

        public IEnumerable<FolderChange> AllChanges => Batches.SelectMany(b => b.Changes);

        public bool WaitFor(Func<Recorder, bool> condition, TimeSpan timeout)
        {
            var until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until)
            {
                if (condition(this)) return true;
                Thread.Sleep(50);
            }
            return condition(this);
        }

        public void Dispose() => Watcher.Dispose();
    }

    [Fact]
    public void UsesFileSystemWatcherForLocalFolder()
    {
        using var r = new Recorder(new FolderWatcher(_watched));
        Assert.Equal(FolderWatchMode.Watching, r.Watcher.Mode);
    }

    [Fact]
    public void CreateRenameDeleteProduceBatches()
    {
        using var r = new Recorder(new FolderWatcher(_watched));
        var a = Path.Combine(_watched, "a.txt");
        var b = Path.Combine(_watched, "b.txt");

        File.WriteAllText(a, "1");
        Assert.True(r.WaitFor(x => x.AllChanges.Any(c => c.Kind == FolderChangeKind.Created && c.FullPath == a), Timeout));

        File.Move(a, b);
        Assert.True(r.WaitFor(x => x.AllChanges.Any(c => c.Kind == FolderChangeKind.Renamed && c.FullPath == b && c.OldFullPath == a), Timeout));

        File.Delete(b);
        Assert.True(r.WaitFor(x => x.AllChanges.Any(c => c.Kind == FolderChangeKind.Deleted && c.FullPath == b), Timeout));

        Assert.All(r.Batches, batch =>
        {
            Assert.False(batch.FolderMissing);
            Assert.Equal(_watched, batch.FolderPath);
        });
        Assert.False(r.OverlapDetected);
    }

    [Fact]
    public void BurstIsDebouncedIntoFewBatches()
    {
        using var r = new Recorder(new FolderWatcher(_watched));
        for (var i = 0; i < 100; i++) File.WriteAllText(Path.Combine(_watched, $"f{i:D3}.txt"), "x");

        Assert.True(r.WaitFor(x => x.Batches.Any(b => b.RequiresFullRescan)
                                   || x.AllChanges.Count(c => c.Kind == FolderChangeKind.Created) >= 100, Timeout));
        Thread.Sleep(700); // 残りの束が届くのを待つ
        Assert.InRange(r.Batches.Count, 1, 10);
        Assert.False(r.OverlapDetected);
    }

    [Fact]
    public void SubfolderContentIsNotReported()
    {
        var sub = _temp.Dir(@"watched\sub");
        using var r = new Recorder(new FolderWatcher(_watched));
        File.WriteAllText(Path.Combine(sub, "inner.txt"), "x");
        File.WriteAllText(Path.Combine(_watched, "marker.txt"), "x");
        Assert.True(r.WaitFor(x => x.AllChanges.Any(c => c.FullPath.EndsWith("marker.txt")), Timeout));
        Assert.DoesNotContain(r.AllChanges, c => c.FullPath.EndsWith("inner.txt"));
    }

    [Fact]
    public void DeletingWatchedFolderReportsMissing()
    {
        using var r = new Recorder(new FolderWatcher(_watched));
        File.WriteAllText(Path.Combine(_watched, "x.txt"), "x");
        Directory.Delete(_watched, true);
        Assert.True(r.WaitFor(x => x.Batches.Any(b => b.FolderMissing), Timeout));
        Assert.Equal(FolderWatchMode.Stopped, r.Watcher.Mode);
    }

    [Fact]
    public void RenamingWatchedFolderReportsMissing()
    {
        using var r = new Recorder(new FolderWatcher(_watched));
        Directory.Move(_watched, _watched + "-renamed");
        Assert.True(r.WaitFor(x => x.Batches.Any(b => b.FolderMissing), Timeout));
    }

    [Fact]
    public void DisposeStopsEvents()
    {
        var r = new Recorder(new FolderWatcher(_watched));
        File.WriteAllText(Path.Combine(_watched, "first.txt"), "x");
        Assert.True(r.WaitFor(x => !x.Batches.IsEmpty, Timeout));
        r.Dispose();
        var count = r.Batches.Count;

        File.WriteAllText(Path.Combine(_watched, "second.txt"), "x");
        Directory.Delete(_watched, true);
        Thread.Sleep(3000);
        Assert.Equal(count, r.Batches.Count);
        Assert.Equal(FolderWatchMode.Stopped, r.Watcher.Mode);
    }

    [Fact]
    public void PollingDetectsChangesAndMissing()
    {
        using var r = new Recorder(new FolderWatcher(_watched, () => TimeSpan.FromMilliseconds(300), forcePolling: true));
        Assert.Equal(FolderWatchMode.Polling, r.Watcher.Mode);
        Thread.Sleep(500); // 初回の署名を取らせる

        File.WriteAllText(Path.Combine(_watched, "p.txt"), "x");
        Assert.True(r.WaitFor(x => x.Batches.Any(b => b.RequiresFullRescan), Timeout));

        Directory.Delete(_watched, true);
        Assert.True(r.WaitFor(x => x.Batches.Any(b => b.FolderMissing), Timeout));
        Assert.False(r.OverlapDetected);
    }

    private static string UnusedDriveFolder()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var letter = Enumerable.Range('G', 'Z' - 'G' + 1).Select(c => (char)c).First(c => !used.Contains(c));
        return $@"{letter}:\photos";
    }

    [Fact]
    public void ProbeSeparatesMissingFromUnreachable()
    {
        Assert.Equal(FolderWatcher.FolderPresence.Exists, FolderWatcher.Probe(_watched));
        Assert.Equal(FolderWatcher.FolderPresence.Missing, FolderWatcher.Probe(Path.Combine(_watched, "gone")));
        Assert.Equal(FolderWatcher.FolderPresence.Missing, FolderWatcher.Probe(Path.Combine(_watched, "gone", "deeper")));
        // 外したドライブ・届かない共有は「無い」ではない
        Assert.Equal(FolderWatcher.FolderPresence.Unreachable, FolderWatcher.Probe(UnusedDriveFolder()));
        Assert.Equal(FolderWatcher.FolderPresence.Unreachable, FolderWatcher.Probe(@"\\localhost\FileDockNoSuchShare\dir"));
    }

    [Fact]
    public void PollingUnreachableFolderStopsWithoutReportingMissing()
    {
        using var r = new Recorder(new FolderWatcher(UnusedDriveFolder(), () => TimeSpan.FromMilliseconds(200), forcePolling: true));
        Assert.True(r.WaitFor(x => x.Watcher.Mode == FolderWatchMode.Stopped, Timeout));
        Thread.Sleep(1500);
        Assert.DoesNotContain(r.Batches, b => b.FolderMissing);
    }

    [Fact]
    public void PollingIsQuietWithoutChanges()
    {
        File.WriteAllText(Path.Combine(_watched, "stable.txt"), "x");
        using var r = new Recorder(new FolderWatcher(_watched, () => TimeSpan.FromMilliseconds(200), forcePolling: true));
        Thread.Sleep(1500);
        Assert.Empty(r.Batches);
    }

    [Fact]
    public void SignatureReflectsSizeAndName()
    {
        var f = Path.Combine(_watched, "s.txt");
        File.WriteAllText(f, "a");
        var s1 = FolderWatcher.ComputeSignature(_watched);
        Assert.Equal(s1, FolderWatcher.ComputeSignature(_watched));
        File.WriteAllText(f, "abc");
        var s2 = FolderWatcher.ComputeSignature(_watched);
        Assert.NotEqual(s1, s2);
        File.Move(f, Path.Combine(_watched, "t.txt"));
        Assert.NotEqual(s2, FolderWatcher.ComputeSignature(_watched));
    }

    [Fact]
    public void FactoryCreatesWatcher()
    {
        using var w = new FolderWatcherFactory(() => TimeSpan.FromSeconds(5)).Create(_watched + "\\");
        Assert.Equal(_watched, w.FolderPath);
        Assert.IsAssignableFrom<IFolderWatcherStatus>(w);
    }
}
