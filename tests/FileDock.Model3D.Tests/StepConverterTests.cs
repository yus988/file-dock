using System.Diagnostics;
using FileDock.Model3D.Geometry;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Tests;

/// <summary>STEP の変換（外部の変換プログラム）。本物の代わりに .cmd の偽物を使う。</summary>
public class StepConverterTests
{
    private static string Script(TempDir dir, string name, string body)
    {
        var path = dir.Combine(name);
        File.WriteAllText(path, "@echo off\r\n" + body.Replace("\n", "\r\n"));
        return path;
    }

    private static string StepFile(TempDir dir, string name = "part.step")
    {
        var path = dir.Combine(name);
        File.WriteAllText(path, "ISO-10303-21; (テスト用。中身は読まない)");
        return path;
    }

    /// <summary>引数 2（出力）へ用意した FDMESH を写し、進み具合を標準エラーへ出す偽物。</summary>
    private static string GoodConverter(TempDir dir)
    {
        File.WriteAllBytes(dir.Combine("mesh.fdmesh"), TestModels.FdMesh(TestModels.Tetra("body", [1, 0, 0, 1])));
        return Script(dir, "conv.cmd", "echo progress: read 1>&2\ncopy /y \"%~dp0mesh.fdmesh\" %2 >nul\necho progress: mesh 1>&2\nexit /b 0\n");
    }

    [Fact]
    public async Task Converts_through_the_external_program_and_loads()
    {
        using var dir = new TempDir();
        var converter = new StepConverter(GoodConverter(dir), new ModelCache(dir.Combine("cache")));
        var stages = new List<string>();
        var progress = new SyncProgress(p => stages.Add(p.Stage));
        var model = await ModelLoader.LoadAsync(StepFile(dir), converter, progress, CancellationToken.None);
        Assert.Equal(ModelFormat.Step, model.Format);
        Assert.Equal(4, model.Mesh.TriangleCount);
        Assert.Contains("STEP を変換中…", stages);
        Assert.Contains("STEP を読み込み中…", stages);
    }

    [Fact]
    public async Task Second_conversion_uses_the_cache()
    {
        using var dir = new TempDir();
        var cache = new ModelCache(dir.Combine("cache"));
        var step = StepFile(dir);
        var first = new StepConverter(GoodConverter(dir), cache);
        var (path, owns) = await first.ConvertAsync(step, null, CancellationToken.None);
        Assert.False(owns);
        Assert.StartsWith(cache.Directory, path);
        // 変換プログラムが無くても、キャッシュがあれば読める
        var second = new StepConverter(dir.Combine("missing.exe"), cache);
        var (cached, _) = await second.ConvertAsync(step, null, CancellationToken.None);
        Assert.Equal(path, cached);
    }

    [Fact]
    public async Task Without_cache_the_temporary_file_is_owned_by_caller()
    {
        using var dir = new TempDir();
        var converter = new StepConverter(GoodConverter(dir));
        var (path, owns) = await converter.ConvertAsync(StepFile(dir), null, CancellationToken.None);
        Assert.True(owns);
        Assert.True(File.Exists(path));
        StepConverter.TryDelete(path);
    }

    [Fact]
    public async Task Missing_program_has_a_clear_message()
    {
        using var dir = new TempDir();
        var converter = new StepConverter(dir.Combine("step2mesh", StepConverter.ExecutableName));
        var ex = await Assert.ThrowsAsync<ModelLoadException>(() => converter.ConvertAsync(StepFile(dir), null, CancellationToken.None));
        Assert.Contains("変換プログラム", ex.Message);
    }

    [Theory]
    [InlineData(2, "STEP・IGES として読めません")]
    [InlineData(3, "形が空です")]
    public async Task Exit_codes_become_messages(int code, string expected)
    {
        using var dir = new TempDir();
        var exe = Script(dir, "fail.cmd", $"echo something went wrong 1>&2\nexit /b {code}\n");
        var converter = new StepConverter(exe);
        var ex = await Assert.ThrowsAsync<ModelLoadException>(() => converter.ConvertAsync(StepFile(dir), null, CancellationToken.None));
        Assert.StartsWith(expected, ex.Message);
        Assert.Contains("something went wrong", ex.Message);
    }

    [Fact]
    public async Task Cancel_stops_the_program_quickly()
    {
        using var dir = new TempDir();
        var exe = Script(dir, "slow.cmd", "ping -n 60 127.0.0.1 >nul\nexit /b 0\n");
        var converter = new StepConverter(exe);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => converter.ConvertAsync(StepFile(dir), null, cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"{sw.Elapsed}");
    }

    [Fact]
    public void Cache_trims_oldest_files_over_the_limit()
    {
        using var dir = new TempDir();
        var cache = new ModelCache(dir.Combine("cache"), maxBytes: 250);
        var now = DateTime.UtcNow;
        string Put(string key, int age)
        {
            var temp = dir.Combine(key + ".tmp");
            File.WriteAllBytes(temp, new byte[100]);
            var path = cache.Put(key, temp);
            File.SetLastWriteTimeUtc(path, now.AddMinutes(-age));
            return path;
        }
        var oldest = Put("a", 30);
        var middle = Put("b", 20);
        var newest = Put("c", 10);
        cache.Trim();
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public void Cache_key_changes_with_file_contents()
    {
        using var dir = new TempDir();
        var step = StepFile(dir);
        var converter = new StepConverter(dir.Combine("x.exe"));
        var before = converter.CacheKey(new FileInfo(step));
        File.AppendAllText(step, "more");
        var after = converter.CacheKey(new FileInfo(step));
        Assert.NotEqual(before, after);
        Assert.Equal(32, before.Length);
    }

    /// <summary>報告をその場で受け取る IProgress（Progress&lt;T&gt; は同期コンテキストへ回すので、テストでは使わない）。</summary>
    private sealed class SyncProgress(Action<ModelLoadProgress> action) : IProgress<ModelLoadProgress>
    {
        public void Report(ModelLoadProgress value)
        {
            lock (this) action(value);
        }
    }
}
