using System.Collections.Concurrent;
using FileDock.Core.Tags;

namespace FileDock.Core.Tests;

/// <summary>同じ DB を 2 つのストア（別接続 = 別プロセス相当）で開き、外部変更の検知を確かめる。</summary>
public class TagStoreExternalChangeTests : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private readonly TempDir _temp = new();
    private readonly string _dbPath;

    public TagStoreExternalChangeTests()
    {
        _dbPath = _temp.Combine("tags.db");
    }

    public void Dispose() => _temp.Dispose();

    private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    [Fact]
    public void WriteByOtherConnectionRaisesReloadAll()
    {
        using var a = new SqliteTagStore(_dbPath);
        using var b = new SqliteTagStore(_dbPath);
        var events = new ConcurrentQueue<TagsChangedEventArgs>();
        a.TagsChanged += (_, e) => events.Enqueue(e);
        a.StartExternalChangeMonitoring(Interval);

        var file = _temp.File("x.txt");
        b.AddTag([file], b.FindTagByName("レッド")!.Id);

        Assert.True(WaitFor(() => events.Any(e => e.ReloadAll), TimeSpan.FromSeconds(3)));
        var e = events.First(e => e.ReloadAll);
        Assert.True(e.DefinitionsChanged);
        Assert.Empty(e.AffectedPaths);
        // A からも B の書き込みが読める
        Assert.Single(a.GetTagIds(file));

        // 定義の変更も検知する
        while (events.TryDequeue(out _)) { }
        b.CreateTag("外部", TagColor.Blue);
        Assert.True(WaitFor(() => events.Any(e => e.ReloadAll), TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void OwnWritesNeverRaiseReloadAll()
    {
        using var a = new SqliteTagStore(_dbPath);
        var events = new ConcurrentQueue<TagsChangedEventArgs>();
        a.TagsChanged += (_, e) => events.Enqueue(e);
        a.StartExternalChangeMonitoring(Interval);

        var red = a.FindTagByName("レッド")!.Id;
        var file = _temp.File("own.txt");
        a.AddTag([file], red);
        var t = a.CreateTag("自分", TagColor.Green);
        a.UpdateTag(t.Id, "自分2", TagColor.Red);
        a.RemoveTag([file], red);
        a.DeleteTag(t.Id);

        Thread.Sleep(Interval * 6);
        Assert.False(a.CheckExternalChanges());
        Assert.DoesNotContain(events, e => e.ReloadAll);
        Assert.Contains(events, e => !e.ReloadAll); // 通常の通知は出ている
    }

    [Fact]
    public void OtherConnectionReadsDoNotRaiseReloadAll()
    {
        using var a = new SqliteTagStore(_dbPath);
        using var b = new SqliteTagStore(_dbPath);
        var reloads = 0;
        a.TagsChanged += (_, e) => { if (e.ReloadAll) Interlocked.Increment(ref reloads); };
        a.StartExternalChangeMonitoring(Interval);

        b.GetTags();
        b.GetTagCounts();
        Thread.Sleep(Interval * 5);
        Assert.Equal(0, Volatile.Read(ref reloads));
    }

    [Fact]
    public void DisposeStopsMonitoring()
    {
        var a = new SqliteTagStore(_dbPath);
        using var b = new SqliteTagStore(_dbPath);
        var reloads = 0;
        a.TagsChanged += (_, e) => { if (e.ReloadAll) Interlocked.Increment(ref reloads); };
        a.StartExternalChangeMonitoring(Interval);
        a.Dispose();

        b.CreateTag("破棄後", TagColor.Gray);
        Thread.Sleep(Interval * 6);
        Assert.Equal(0, Volatile.Read(ref reloads));
        Assert.False(a.CheckExternalChanges());
    }

    [Fact]
    public void CheckWithoutMonitoringDoesNothing()
    {
        using var a = new SqliteTagStore(_dbPath);
        using var b = new SqliteTagStore(_dbPath);
        b.CreateTag("未監視", TagColor.Gray);
        Assert.False(a.CheckExternalChanges());
        Assert.Throws<ArgumentOutOfRangeException>(() => a.StartExternalChangeMonitoring(TimeSpan.Zero));
    }
}
