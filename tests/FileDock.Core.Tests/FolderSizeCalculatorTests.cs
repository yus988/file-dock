using System.Diagnostics;
using FileDock.Core.FileSystem;
using FileDock.Core.Preview;

namespace FileDock.Core.Tests;

public class FolderSizeCalculatorTests
{
    [Fact]
    public void CountsBytesFilesAndFoldersRecursively()
    {
        using var dir = new TempDir();
        dir.File("a.txt", "12345");
        dir.File(@"sub\b.txt", "123");
        dir.File(@"sub\deep\c.txt", "1234567890");
        dir.Dir("empty");
        var hidden = dir.File(".hidden", "12");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        var r = FolderSizeCalculator.Calculate(dir.Path);

        Assert.True(r.Completed);
        Assert.Equal(5 + 3 + 10 + 2, r.Bytes);
        Assert.Equal(4, r.Files);
        Assert.Equal(3, r.Folders);
        Assert.Equal(0, r.Inaccessible);
    }

    [Fact]
    public void MissingFolderIsInaccessible()
    {
        var r = FolderSizeCalculator.Calculate(Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N")));
        Assert.True(r.Completed);
        Assert.Equal(1, r.Inaccessible);
        Assert.Equal(0, r.Files);
    }

    [Fact]
    public void ReportsProgressAndHonorsCancellation()
    {
        using var dir = new TempDir();
        for (var i = 0; i < 50; i++) dir.File($@"d{i % 5}\f{i}.txt", "abc");
        var reports = new List<FolderSizeResult>();
        var progress = new SyncProgress(reports.Add);

        var r = FolderSizeCalculator.Calculate(dir.Path, progress, TimeSpan.Zero);
        Assert.Equal(50, r.Files);
        Assert.NotEmpty(reports);
        Assert.All(reports, p => Assert.False(p.Completed));
        Assert.True(reports[^1].Files <= 50);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => FolderSizeCalculator.Calculate(dir.Path, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task DoesNotFollowJunctionLoop()
    {
        using var dir = new TempDir();
        dir.File(@"sub\a.txt", "1234");
        var link = dir.Combine("sub", "loop");
        // 親を指すジャンクション（辿るとループする）。一時フォルダの中だけに作る
        Assert.True(MakeJunction(link, dir.Path), "mklink /J に失敗");
        try
        {
            var r = await Task.Run(() => FolderSizeCalculator.Calculate(dir.Path)).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(4, r.Bytes);
            Assert.Equal(1, r.Files);
            Assert.Equal(2, r.Folders); // sub と loop（loop は数えるが中には入らない）
        }
        finally
        {
            // リンクだけを外す（中身を辿らない）。TempDir の後始末がループに入らないように先に消す
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    [Fact]
    public void FormatsProgressAndCounts()
    {
        var r = new FolderSizeResult(1_288_490_189, 3400, 12, 0, false);
        Assert.Equal("1.2 GB（3,400 ファイル）", FolderSizeCalculator.FormatProgress(r));
        Assert.Equal("ファイル 3,400 個、フォルダー 12 個", FolderSizeCalculator.FormatCounts(r));
    }

    [Fact]
    public void CacheIsInvalidatedByFolderTime()
    {
        var cache = new FolderSizeCache();
        var t = new DateTime(2026, 10, 10, 1, 2, 3, DateTimeKind.Utc);
        var done = new FolderSizeResult(10, 1, 0, 0, true);
        cache.Set(@"C:\x\", t, done);
        Assert.True(cache.TryGet(@"c:\X", t, out var hit));
        Assert.Equal(done, hit);
        Assert.False(cache.TryGet(@"C:\x", t.AddSeconds(1), out _));
        cache.Set(@"C:\y", t, done with { Completed = false });
        Assert.False(cache.TryGet(@"C:\y", t, out _));
    }

    private static bool MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit(10_000);
        return p.ExitCode == 0 && Directory.Exists(link);
    }

    private sealed class SyncProgress(Action<FolderSizeResult> report) : IProgress<FolderSizeResult>
    {
        public void Report(FolderSizeResult value) => report(value);
    }
}

public class WaveformPeakBuilderTests
{
    [Fact]
    public void BucketsPeaksAcrossChannels()
    {
        // 2 チャンネル、8 フレーム、4 バケット（1 バケット = 2 フレーム）
        var b = new WaveformPeakBuilder(4, 2, 8);
        b.Add([0.1f, -0.2f, 0.0f, 0.05f]);          // フレーム 0, 1 → バケット 0: 0.2
        b.Add([-0.9f]);                               // フレームの途中で区切る
        b.Add([0.3f, 0.1f, 0.1f, 0.4f, 0.0f, 0.0f, 0.0f, 0.0f, -1.5f, 0.2f, 0.0f]);
        var peaks = b.Build();
        Assert.Equal(new[] { 0.2f, 0.9f, 0.4f, 1f }, peaks);
        Assert.Equal(8, b.Frames);
    }

    [Fact]
    public void ShorterThanEstimateIsTrimmed()
    {
        var b = new WaveformPeakBuilder(10, 1, 100);
        b.Add(Enumerable.Repeat(0.5f, 30).ToArray());
        Assert.Equal(3, b.Build().Length);
    }

    [Fact]
    public void EmptyGivesNoPeaks()
    {
        Assert.Empty(new WaveformPeakBuilder(10, 1, 100).Build());
    }
}
