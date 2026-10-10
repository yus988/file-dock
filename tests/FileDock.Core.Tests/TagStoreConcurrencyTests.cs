using System.Diagnostics;
using FileDock.Core.Settings;
using FileDock.Core.Tags;
using Microsoft.Data.Sqlite;

namespace FileDock.Core.Tests;

/// <summary>別のプロセス（接続）と同時に使うときの挙動: 作成の競合・ロック待ち・オフラインの区別・読み取り専用の設定読み込み。</summary>
public class TagStoreConcurrencyTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string _dbPath;

    public TagStoreConcurrencyTests()
    {
        _dbPath = _temp.Combine("data", "tags.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    [Fact]
    public void FindOrCreateTag_ReturnsExistingIgnoringCase()
    {
        using var a = new SqliteTagStore(_dbPath);
        using var b = new SqliteTagStore(_dbPath);
        var (created, isNew) = a.FindOrCreateTag("Project", TagColor.Green);
        Assert.True(isNew);
        var (found, isNew2) = b.FindOrCreateTag(" project ", TagColor.Red);
        Assert.False(isNew2);
        Assert.Equal(created, found);
        Assert.Single(b.GetTags(), t => t.Name == "Project");
    }

    [Fact]
    public void FindOrCreateTag_ParallelConnectionsCreateOnce()
    {
        using (new SqliteTagStore(_dbPath)) { } // スキーマを作っておく
        var stores = Enumerable.Range(0, 6).Select(_ => new SqliteTagStore(_dbPath)).ToList();
        try
        {
            var results = new (TagDefinition Tag, bool Created)[stores.Count];
            Parallel.For(0, stores.Count, i => results[i] = stores[i].FindOrCreateTag("並列", TagColor.Blue));
            Assert.Single(results, r => r.Created);
            Assert.Single(results.Select(r => r.Tag.Id).Distinct());
        }
        finally
        {
            foreach (var s in stores) s.Dispose();
        }
    }

    [Fact]
    public void OpeningExistingDatabaseDoesNotWaitForWriteLock()
    {
        using (new SqliteTagStore(_dbPath)) { }
        using var holder = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        holder.Open();
        using var tx = holder.BeginTransaction(); // BEGIN IMMEDIATE（書き込みロック）
        var sw = Stopwatch.StartNew();
        using var store = new SqliteTagStore(_dbPath);
        Assert.NotEmpty(store.GetTags()); // 読むだけなら待たない（WAL）
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"読み取り専用の起動がロックを待った: {sw.Elapsed}");
    }

    [Fact]
    public void WriteGivesUpAfterAboutFiveSeconds()
    {
        using var store = new SqliteTagStore(_dbPath);
        using var holder = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        holder.Open();
        using var tx = holder.BeginTransaction();
        var sw = Stopwatch.StartNew();
        Assert.Throws<SqliteException>(() => store.CreateTag("待つ", TagColor.None));
        // busy_timeout 5 秒 + Microsoft.Data.Sqlite の再試行（DefaultTimeout 5 秒）。既定の 30 秒は待たない
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"ロック待ちが長すぎる: {sw.Elapsed}");
    }

    [Fact]
    public void GetPathsWithTag_DistinguishesOfflineFromMissing()
    {
        var offlineDrive = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => $"{(char)c}:\\")
            .FirstOrDefault(root => !Directory.Exists(root));
        if (offlineDrive is null) return; // 空きドライブ文字が無い環境では確かめられない

        using var store = new SqliteTagStore(_dbPath);
        var tag = store.CreateTag("確認", TagColor.Gray);
        var gone = _temp.Combine("gone.txt");
        File.WriteAllText(gone, "x");
        var offline = Path.Combine(offlineDrive, "nas", "見積.pdf");
        store.AddTag([gone, offline], tag.Id);
        File.Delete(gone);

        var items = store.GetPathsWithTag(tag.Id).ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(TaggedPathState.Missing, items[gone].State);
        Assert.Equal(TaggedPathState.Offline, items[offline].State);
        Assert.False(items[offline].Exists);

        Assert.Equal(1, store.PruneMissing(tag.Id)); // オフラインは消さない
        Assert.Equal([offline], store.GetPathsWithTag(tag.Id).Select(p => p.Path));
    }

    [Fact]
    public void TryLoad_DoesNotBackUpBrokenSettings()
    {
        var dir = _temp.Combine("settings");
        Directory.CreateDirectory(dir);
        var store = new JsonSettingsStore(dir);
        File.WriteAllText(store.SettingsFilePath, "{ \"TagDatabasePath\": \"x\" \"ShowHiddenFiles\": true }");

        Assert.False(store.TryLoad(out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.True(File.Exists(store.SettingsFilePath));
        Assert.False(File.Exists(store.SettingsFilePath + ".bak"));

        File.Delete(store.SettingsFilePath);
        Assert.True(store.TryLoad(out var defaults, out _));
        Assert.NotNull(defaults);
    }
}
