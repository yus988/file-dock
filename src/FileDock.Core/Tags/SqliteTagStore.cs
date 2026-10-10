using FileDock.Core.Paths;
using Microsoft.Data.Sqlite;

namespace FileDock.Core.Tags;

/// <summary>
/// SQLite のタグストア。1 接続 + ロックでスレッドセーフ。TagsChanged はコミット後・ロックの外で、変更したスレッドで発火する。
/// ディスクの確認（存在確認・ファイル ID の解決）はロックの外で行う。
/// </summary>
public sealed class SqliteTagStore : ITagStore
{
    private static readonly (string Name, TagColor Color)[] DefaultTags =
    [
        ("レッド", TagColor.Red), ("オレンジ", TagColor.Orange), ("イエロー", TagColor.Yellow), ("グリーン", TagColor.Green),
        ("ブルー", TagColor.Blue), ("パープル", TagColor.Purple), ("グレイ", TagColor.Gray),
    ];

    private readonly object _gate = new();
    private readonly SqliteConnection _connection;
    private bool _disposed;
    private Timer? _monitorTimer;
    private long _dataVersion;
    private int _polling;

    /// <param name="databasePath">DB ファイル。フォルダが無ければ作る。初回作成時だけ 7 色の既定タグを入れる。</param>
    public SqliteTagStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false, // Dispose でファイルを確実に閉じる
            // ロック待ちの上限。Microsoft.Data.Sqlite は busy_timeout の後もこの秒数まで再試行する（既定 30 秒）ので、
            // busy_timeout（5 秒）と合わせて約 5 秒で諦める（DESIGN 4.13）
            DefaultTimeout = 5,
        }.ToString());
        _connection.Open();
        try
        {
            InitializeSchema();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public event EventHandler<TagsChangedEventArgs>? TagsChanged;

    public string DatabasePath { get; }

    /// <summary>
    /// 他の接続・プロセス（filedock-tag.exe 等）による書き込みの監視を始める。interval ごとに PRAGMA data_version を確認し、
    /// 変わっていたら TagsChanged（ReloadAll = true）をタイマーのスレッドで発火する。
    /// data_version は自分の接続のコミットでは変わらないので、このストア自身の書き込みでは発火しない。
    /// 2 回目以降の呼び出しは間隔を変えるだけ。Dispose で止まる。
    /// </summary>
    public void StartExternalChangeMonitoring(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_monitorTimer is not null)
            {
                _monitorTimer.Change(interval, interval);
                return;
            }
            _dataVersion = ReadDataVersion();
            _monitorTimer = new Timer(_ => PollExternalChanges(), null, interval, interval);
        }
    }

    /// <summary>外部の変更を今すぐ確認する（タイマーと同じ処理）。変更があれば TagsChanged（ReloadAll）を発火して true。監視を始めていなければ何もしない。</summary>
    public bool CheckExternalChanges() => PollExternalChanges();

    private bool PollExternalChanges()
    {
        // タイマーの重複実行（前回の発火処理が長い場合）を避ける
        if (Interlocked.Exchange(ref _polling, 1) == 1) return false;
        try
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed || _monitorTimer is null) return false;
                long version;
                try
                {
                    version = ReadDataVersion();
                }
                catch (SqliteException)
                {
                    return false; // 一時的なロック等。次の周期で確かめる
                }
                changed = version != _dataVersion;
                _dataVersion = version;
            }
            if (changed) TagsChanged?.Invoke(this, new TagsChangedEventArgs(true, [], reloadAll: true));
            return changed;
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    // _gate を保持して呼ぶ
    private long ReadDataVersion() => Convert.ToInt64(Scalar("PRAGMA data_version"));

    private void InitializeSchema()
    {
        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA foreign_keys=ON;");
        Execute("PRAGMA busy_timeout=5000;");
        // 作成済みなら書き込みのトランザクションを取らない（読むだけのコマンドが他の書き込みを待たないように）
        if (IsSchemaReady()) return;
        using var tx = _connection.BeginTransaction();
        Execute("""
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS tags(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                color TEXT NOT NULL,
                sort_order INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS file_tags(
                path_key TEXT NOT NULL,
                path TEXT NOT NULL,
                parent_key TEXT NOT NULL,
                tag_id INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
                volume_serial INTEGER,
                file_id BLOB,
                PRIMARY KEY(path_key, tag_id));
            CREATE INDEX IF NOT EXISTS ix_file_tags_parent ON file_tags(parent_key);
            CREATE INDEX IF NOT EXISTS ix_file_tags_tag ON file_tags(tag_id);
            """, tx);

        var seeded = Scalar("SELECT value FROM meta WHERE key='seeded'", tx);
        if (seeded is null)
        {
            var order = 0;
            foreach (var (name, color) in DefaultTags)
            {
                Execute("INSERT OR IGNORE INTO tags(name, color, sort_order) VALUES(@n, @c, @o)", tx,
                    ("@n", name), ("@c", color.ToString()), ("@o", order++));
            }
            Execute("INSERT INTO meta(key, value) VALUES('seeded', '1')", tx);
            Execute("INSERT OR REPLACE INTO meta(key, value) VALUES('schema_version', '1')", tx);
        }
        tx.Commit();
    }

    private bool IsSchemaReady()
    {
        try
        {
            return Scalar("SELECT value FROM meta WHERE key='seeded'") is not null
                   && Scalar("SELECT 1 FROM sqlite_master WHERE type='table' AND name='file_tags'") is not null;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1) // no such table
        {
            return false;
        }
    }

    // ---- タグ定義 ----

    public IReadOnlyList<TagDefinition> GetTags()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return ReadTags("SELECT id, name, color, sort_order FROM tags ORDER BY sort_order, id");
        }
    }

    public TagDefinition? FindTag(long tagId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return ReadTags("SELECT id, name, color, sort_order FROM tags WHERE id=@id", ("@id", tagId)).FirstOrDefault();
        }
    }

    public TagDefinition? FindTagByName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_gate)
        {
            ThrowIfDisposed();
            return ReadTagsUnordered().FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public TagDefinition CreateTag(string name, TagColor color)
    {
        var trimmed = ValidateName(name);
        TagDefinition created;
        lock (_gate)
        {
            ThrowIfDisposed();
            // 名前の確認はトランザクション（書き込みロック）の中で。別プロセスが同時に同じ名前を作る場合に備える
            using var tx = _connection.BeginTransaction();
            EnsureUniqueName(trimmed, null, tx);
            var order = Convert.ToInt32(Scalar("SELECT COALESCE(MAX(sort_order), -1) + 1 FROM tags", tx));
            try
            {
                Execute("INSERT INTO tags(name, color, sort_order) VALUES(@n, @c, @o)", tx,
                    ("@n", trimmed), ("@c", color.ToString()), ("@o", order));
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new ArgumentException($"同じ名前のタグがあります: {trimmed}", nameof(name), ex);
            }
            var id = Convert.ToInt64(Scalar("SELECT last_insert_rowid()", tx));
            tx.Commit();
            created = new TagDefinition(id, trimmed, color, order);
        }
        RaiseChanged(true, []);
        return created;
    }

    /// <summary>
    /// 名前（大文字小文字無視）のタグを返し、無ければ作る。確認と作成を 1 つの書き込みトランザクションで行うので、
    /// 別プロセスが同時に同じ名前で呼んでも重複エラーにならない。
    /// </summary>
    public (TagDefinition Tag, bool Created) FindOrCreateTag(string name, TagColor color)
    {
        var trimmed = ValidateName(name);
        TagDefinition tag;
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            var existing = ReadTagsUnordered(tx).FirstOrDefault(t => string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) return (existing, false);
            var order = Convert.ToInt32(Scalar("SELECT COALESCE(MAX(sort_order), -1) + 1 FROM tags", tx));
            Execute("INSERT INTO tags(name, color, sort_order) VALUES(@n, @c, @o)", tx,
                ("@n", trimmed), ("@c", color.ToString()), ("@o", order));
            var id = Convert.ToInt64(Scalar("SELECT last_insert_rowid()", tx));
            tx.Commit();
            tag = new TagDefinition(id, trimmed, color, order);
        }
        RaiseChanged(true, []);
        return (tag, true);
    }

    public void UpdateTag(long tagId, string name, TagColor color)
    {
        var trimmed = ValidateName(name);
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            EnsureUniqueName(trimmed, tagId, tx);
            int n;
            try
            {
                n = Execute("UPDATE tags SET name=@n, color=@c WHERE id=@id", tx,
                    ("@n", trimmed), ("@c", color.ToString()), ("@id", tagId));
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new ArgumentException($"同じ名前のタグがあります: {trimmed}", nameof(name), ex);
            }
            if (n == 0) throw new ArgumentException($"タグがありません: {tagId}", nameof(tagId));
            tx.Commit();
        }
        RaiseChanged(true, []);
    }

    public void DeleteTag(long tagId)
    {
        List<string> affected;
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            affected = ReadStrings("SELECT path FROM file_tags WHERE tag_id=@t", tx, ("@t", tagId));
            Execute("DELETE FROM file_tags WHERE tag_id=@t", tx, ("@t", tagId));
            var n = Execute("DELETE FROM tags WHERE id=@t", tx, ("@t", tagId));
            tx.Commit();
            if (n == 0 && affected.Count == 0) return;
        }
        RaiseChanged(true, affected);
    }

    public void ReorderTags(IReadOnlyList<long> orderedTagIds)
    {
        ArgumentNullException.ThrowIfNull(orderedTagIds);
        lock (_gate)
        {
            ThrowIfDisposed();
            var current = ReadTags("SELECT id, name, color, sort_order FROM tags ORDER BY sort_order, id").Select(t => t.Id).ToList();
            var order = orderedTagIds.Where(current.Contains).Distinct().ToList();
            order.AddRange(current.Where(id => !order.Contains(id)));
            using var tx = _connection.BeginTransaction();
            for (var i = 0; i < order.Count; i++)
                Execute("UPDATE tags SET sort_order=@o WHERE id=@id", tx, ("@o", i), ("@id", order[i]));
            tx.Commit();
        }
        RaiseChanged(true, []);
    }

    // ---- 付与 ----

    public IReadOnlyList<long> GetTagIds(string path)
    {
        var key = Key(path);
        lock (_gate)
        {
            ThrowIfDisposed();
            return ReadLongs("""
                SELECT f.tag_id FROM file_tags f JOIN tags t ON t.id = f.tag_id
                WHERE f.path_key=@k ORDER BY t.sort_order, t.id
                """, null, ("@k", key));
        }
    }

    public IReadOnlyDictionary<string, IReadOnlyList<long>> GetTagIdsInFolder(string folderPath)
    {
        var key = Key(folderPath);
        var map = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = Command("""
                SELECT f.path, f.tag_id FROM file_tags f JOIN tags t ON t.id = f.tag_id
                WHERE f.parent_key=@k ORDER BY t.sort_order, t.id
                """, null, ("@k", key));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var p = r.GetString(0);
                if (!map.TryGetValue(p, out var list)) map[p] = list = [];
                list.Add(r.GetInt64(1));
            }
        }
        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<long>)kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    public void AddTag(IReadOnlyCollection<string> paths, long tagId)
    {
        ArgumentNullException.ThrowIfNull(paths);
        // ファイル ID の取得（ディスク）はロックの外で
        var items = paths.Select(PathUtil.NormalizeFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (Path: p, Id: FileIdentity.TryGet(p))).ToList();
        if (items.Count == 0) return;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (Scalar("SELECT 1 FROM tags WHERE id=@t", null, ("@t", tagId)) is null)
                throw new ArgumentException($"タグがありません: {tagId}", nameof(tagId));
            using var tx = _connection.BeginTransaction();
            foreach (var (p, id) in items) Upsert(tx, p, tagId, id);
            tx.Commit();
        }
        RaiseChanged(false, items.Select(i => i.Path).ToList());
    }

    public void RemoveTag(IReadOnlyCollection<string> paths, long tagId)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var affected = new List<string>();
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            foreach (var p in paths.Select(PathUtil.NormalizeFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Execute("DELETE FROM file_tags WHERE path_key=@k AND tag_id=@t", tx, ("@k", p.ToUpperInvariant()), ("@t", tagId)) > 0)
                    affected.Add(p);
            }
            tx.Commit();
        }
        if (affected.Count > 0) RaiseChanged(false, affected);
    }

    public void ClearTags(IReadOnlyCollection<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var affected = new List<string>();
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            foreach (var p in paths.Select(PathUtil.NormalizeFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Execute("DELETE FROM file_tags WHERE path_key=@k", tx, ("@k", p.ToUpperInvariant())) > 0)
                    affected.Add(p);
            }
            tx.Commit();
        }
        if (affected.Count > 0) RaiseChanged(false, affected);
    }

    public IReadOnlyList<TaggedPath> GetPathsWithTag(long tagId)
    {
        List<Row> rows;
        lock (_gate)
        {
            ThrowIfDisposed();
            rows = ReadRows("SELECT path_key, path, volume_serial, file_id FROM file_tags WHERE tag_id=@t", ("@t", tagId));
        }

        var (relocations, missing, offline) = CheckOnDisk(rows);
        var affected = ApplyRelocations(relocations);

        var result = new List<TaggedPath>();
        foreach (var row in rows)
        {
            if (relocations.TryGetValue(row.Key, out var moved)) result.Add(new TaggedPath(moved, true));
            else if (offline.Contains(row.Key)) result.Add(new TaggedPath(row.Path, false) { State = TaggedPathState.Offline });
            else result.Add(new TaggedPath(row.Path, !missing.Contains(row.Key)));
        }
        if (affected.Count > 0) RaiseChanged(false, affected);
        return result
            .DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyDictionary<long, int> GetTagCounts()
    {
        var map = new Dictionary<long, int>();
        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = Command("""
                SELECT t.id, COUNT(f.tag_id) FROM tags t LEFT JOIN file_tags f ON f.tag_id = t.id GROUP BY t.id
                """, null);
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetInt64(0)] = r.GetInt32(1);
        }
        return map;
    }

    // ---- パスの追従 ----

    public void NotifyMoved(string oldPath, string newPath, bool replacesDestination = false)
    {
        var from = PathUtil.NormalizeFullPath(oldPath);
        var to = PathUtil.NormalizeFullPath(newPath);
        if (string.Equals(from, to, StringComparison.Ordinal)) return;
        var replaces = replacesDestination && ReplacesFile(from, to);
        List<string> affected;
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            affected = MoveLocked(tx, from, to, copy: false, replaces);
            tx.Commit();
        }
        if (affected.Count > 0) RaiseChanged(false, affected);
    }

    public void NotifyCopied(string sourcePath, string destinationPath, bool replacesDestination = false)
    {
        var from = PathUtil.NormalizeFullPath(sourcePath);
        var to = PathUtil.NormalizeFullPath(destinationPath);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
        var replaces = replacesDestination && ReplacesFile(from, to);
        List<string> affected;
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            affected = MoveLocked(tx, from, to, copy: true, replaces);
            tx.Commit();
        }
        if (affected.Count > 0) RaiseChanged(false, affected);
    }

    public int CountMissing(long tagId)
    {
        var (rows, missing, affected) = FindMissing(tagId);
        if (affected.Count > 0) RaiseChanged(false, affected);
        return rows.Count(r => missing.Contains(r.Key));
    }

    public int PruneMissing(long? tagId = null)
    {
        var (rows, missing, affected) = FindMissing(tagId);

        var deleted = 0;
        if (missing.Count > 0)
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                using var tx = _connection.BeginTransaction();
                foreach (var row in rows.Where(r => missing.Contains(r.Key)))
                {
                    var n = tagId is { } t
                        ? Execute("DELETE FROM file_tags WHERE path_key=@k AND tag_id=@t", tx, ("@k", row.Key), ("@t", t))
                        : Execute("DELETE FROM file_tags WHERE path_key=@k", tx, ("@k", row.Key));
                    if (n > 0)
                    {
                        deleted += n;
                        affected.Add(row.Path);
                    }
                }
                tx.Commit();
            }
        }
        if (affected.Count > 0) RaiseChanged(false, affected);
        return deleted;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _monitorTimer?.Dispose();
            _monitorTimer = null;
            _connection.Dispose();
        }
    }

    // ---- 内部 ----

    private sealed record Row(string Key, string Path, ulong? VolumeSerial, byte[]? FileId);

    /// <summary>整理の対象（確かに無くなった項目）を探す。移動先が見つかったものは先に DB を更新する。</summary>
    private (List<Row> Rows, HashSet<string> Missing, List<string> Affected) FindMissing(long? tagId)
    {
        List<Row> rows;
        lock (_gate)
        {
            ThrowIfDisposed();
            rows = tagId is { } t
                ? ReadRows("SELECT path_key, path, volume_serial, file_id FROM file_tags WHERE tag_id=@t", ("@t", t))
                : ReadRows("SELECT path_key, MIN(path), MIN(volume_serial), MIN(file_id) FROM file_tags GROUP BY path_key");
        }
        var (relocations, missing, _) = CheckOnDisk(rows);
        var affected = ApplyRelocations(relocations);
        return (rows, missing, affected);
    }

    /// <summary>
    /// 実体の有無を確かめ、無いものはファイル ID で移動先を探す（ロックの外で呼ぶ）。
    /// Missing は「場所には届くのに見つからない」ものだけ。外したドライブ・つながらない NAS・別のメディアが入ったドライブの
    /// 項目（オフライン）は Missing に入れない（整理で消さない）。
    /// </summary>
    private static (Dictionary<string, string> Relocations, HashSet<string> Missing, HashSet<string> Offline) CheckOnDisk(List<Row> rows)
    {
        var relocations = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new HashSet<string>(StringComparer.Ordinal);
        var offline = new HashSet<string>(StringComparer.Ordinal);
        var rootOnline = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var volumeMounted = new Dictionary<ulong, bool>();
        foreach (var row in rows.DistinctBy(r => r.Key))
        {
            if (Exists(row.Path)) continue;
            string? found = null;
            if (row.VolumeSerial is { } serial && row.FileId is { } id)
            {
                found = FileIdentity.TryResolve(serial, id);
                if (found is not null && !Exists(found)) found = null;
            }
            if (found is not null && !string.Equals(found, row.Path, StringComparison.OrdinalIgnoreCase))
                relocations[row.Key] = PathUtil.NormalizeFullPath(found);
            else if (IsLocationOnline(row, rootOnline, volumeMounted))
                missing.Add(row.Key);
            else
                offline.Add(row.Key);
        }
        return (relocations, missing, offline);
    }

    /// <summary>その項目のボリューム（共有）が今つながっていて、無いと言い切れるか。</summary>
    private static bool IsLocationOnline(Row row, Dictionary<string, bool> rootOnline, Dictionary<ulong, bool> volumeMounted)
    {
        string? root;
        try
        {
            root = Path.GetPathRoot(row.Path);
        }
        catch (Exception)
        {
            return false;
        }
        if (string.IsNullOrEmpty(root)) return false;
        if (!rootOnline.TryGetValue(root, out var online))
        {
            online = Directory.Exists(root);
            rootOnline[root] = online;
        }
        if (!online) return false;
        // ID を持つ項目は、そのボリュームが今マウントされているときだけ（同じドライブ文字に別のメディアが入っている場合を除く）
        if (row.VolumeSerial is { } serial)
        {
            if (!volumeMounted.TryGetValue(serial, out var mounted))
            {
                mounted = FileIdentity.IsVolumeMounted(serial);
                volumeMounted[serial] = mounted;
            }
            return mounted;
        }
        return true;
    }

    private List<string> ApplyRelocations(Dictionary<string, string> relocations)
    {
        var affected = new List<string>();
        if (relocations.Count == 0) return affected;
        lock (_gate)
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            foreach (var (key, newPath) in relocations)
            {
                var oldPath = Scalar("SELECT path FROM file_tags WHERE path_key=@k LIMIT 1", tx, ("@k", key)) as string;
                if (oldPath is null) continue;
                affected.AddRange(MoveLocked(tx, oldPath, newPath, copy: false));
            }
            tx.Commit();
        }
        return affected;
    }

    /// <summary>移動・コピーで to にあった別のファイルを置き換えたか（ファイルのみ。フォルダの統合は対象外）。ロックの外で呼ぶ。</summary>
    private static bool ReplacesFile(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return false; // 大文字小文字だけの名前変更
        try
        {
            return File.Exists(to);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// from（とフォルダなら配下）の付与を to へ移す / 複製する。影響したパス（旧・新）を返す。
    /// replaceDestination: to のファイルを上書きした。置き換えられたファイルの付与を先に消す。
    /// </summary>
    private List<string> MoveLocked(SqliteTransaction tx, string from, string to, bool copy, bool replaceDestination = false)
    {
        var replaced = new List<string>();
        if (replaceDestination && Execute("DELETE FROM file_tags WHERE path_key=@k", tx, ("@k", to.ToUpperInvariant())) > 0)
            replaced.Add(to);

        var fromKey = from.ToUpperInvariant();
        var prefix = fromKey.EndsWith('\\') ? fromKey : fromKey + "\\";
        // '\' の次の文字は ']'。prefix 以上 prefix の末尾を ']' にした文字列未満 = prefix で始まるもの（索引が効く）
        var prefixEnd = prefix[..^1] + "]";

        var rows = new List<(string Path, long TagId, ulong? Serial, byte[]? FileId)>();
        using (var cmd = Command("""
                   SELECT path, tag_id, volume_serial, file_id FROM file_tags
                   WHERE path_key=@k OR (path_key >= @p AND path_key < @e)
                   """, tx, ("@k", fromKey), ("@p", prefix), ("@e", prefixEnd)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                rows.Add((r.GetString(0), r.GetInt64(1),
                    r.IsDBNull(2) ? null : unchecked((ulong)r.GetInt64(2)),
                    r.IsDBNull(3) ? null : (byte[])r.GetValue(3)));
            }
        }
        if (rows.Count == 0) return replaced;

        if (!copy)
        {
            Execute("DELETE FROM file_tags WHERE path_key=@k OR (path_key >= @p AND path_key < @e)", tx,
                ("@k", fromKey), ("@p", prefix), ("@e", prefixEnd));
        }

        var affected = new HashSet<string>(replaced, StringComparer.OrdinalIgnoreCase);
        var identities = new Dictionary<string, FileIdentity?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, tagId, serial, fileId) in rows)
        {
            var rel = path.Length > from.Length ? path[from.Length..].TrimStart('\\') : string.Empty;
            var newPath = rel.Length == 0 ? to : Path.Join(to, rel);

            // コピー先は別の実体なので ID を取り直す。移動は同一ボリュームなら同じ ID、別ボリュームなら取り直す
            if (!identities.TryGetValue(newPath, out var identity))
                identities[newPath] = identity = FileIdentity.TryGet(newPath);
            if (identity is null && !copy && serial is { } s && fileId is { } f) identity = new FileIdentity(s, f);

            Upsert(tx, newPath, tagId, identity);
            if (!copy) affected.Add(path);
            affected.Add(newPath);
        }
        return affected.ToList();
    }

    private void Upsert(SqliteTransaction tx, string normalizedPath, long tagId, FileIdentity? identity)
    {
        Execute("""
            INSERT INTO file_tags(path_key, path, parent_key, tag_id, volume_serial, file_id)
            VALUES(@k, @p, @pk, @t, @vs, @fid)
            ON CONFLICT(path_key, tag_id) DO UPDATE SET
                path=excluded.path, parent_key=excluded.parent_key,
                volume_serial=excluded.volume_serial, file_id=excluded.file_id
            """, tx,
            ("@k", normalizedPath.ToUpperInvariant()),
            ("@p", normalizedPath),
            ("@pk", ParentKey(normalizedPath)),
            ("@t", tagId),
            ("@vs", identity is null ? DBNull.Value : (object)unchecked((long)identity.VolumeSerial)),
            ("@fid", identity is null ? DBNull.Value : (object)identity.FileId));
    }

    private static string Key(string path) => PathUtil.NormalizeFullPath(path).ToUpperInvariant();

    private static string ParentKey(string normalizedPath)
    {
        var parent = Path.GetDirectoryName(normalizedPath);
        return parent is null ? string.Empty : Key(parent);
    }

    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Trim();
        if (trimmed.Length == 0) throw new ArgumentException("タグ名が空です。", nameof(name));
        return trimmed;
    }

    // _gate を保持して呼ぶ。SQLite の NOCASE は ASCII だけなので、全角英字なども含めてここで確かめる
    private void EnsureUniqueName(string name, long? exceptId, SqliteTransaction? tx)
    {
        if (ReadTagsUnordered(tx).Any(t => t.Id != exceptId && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"同じ名前のタグがあります: {name}", nameof(name));
    }

    private List<TagDefinition> ReadTagsUnordered(SqliteTransaction? tx = null) => ReadTagsIn(tx, "SELECT id, name, color, sort_order FROM tags");

    private List<TagDefinition> ReadTags(string sql, params (string, object)[] parameters) => ReadTagsIn(null, sql, parameters);

    private List<TagDefinition> ReadTagsIn(SqliteTransaction? tx, string sql, params (string, object)[] parameters)
    {
        var list = new List<TagDefinition>();
        using var cmd = Command(sql, tx, parameters);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var color = Enum.TryParse<TagColor>(r.GetString(2), out var c) ? c : TagColor.None;
            list.Add(new TagDefinition(r.GetInt64(0), r.GetString(1), color, r.GetInt32(3)));
        }
        return list;
    }

    private List<Row> ReadRows(string sql, params (string, object)[] parameters)
    {
        var list = new List<Row>();
        using var cmd = Command(sql, null, parameters);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new Row(r.GetString(0), r.GetString(1),
                r.IsDBNull(2) ? null : unchecked((ulong)r.GetInt64(2)),
                r.IsDBNull(3) ? null : (byte[])r.GetValue(3)));
        }
        return list;
    }

    private List<string> ReadStrings(string sql, SqliteTransaction? tx, params (string, object)[] parameters)
    {
        var list = new List<string>();
        using var cmd = Command(sql, tx, parameters);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private List<long> ReadLongs(string sql, SqliteTransaction? tx, params (string, object)[] parameters)
    {
        var list = new List<long>();
        using var cmd = Command(sql, tx, parameters);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetInt64(0));
        return list;
    }

    private SqliteCommand Command(string sql, SqliteTransaction? tx, params (string Name, object Value)[] parameters)
    {
        var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private int Execute(string sql, SqliteTransaction? tx = null, params (string, object)[] parameters)
    {
        using var cmd = Command(sql, tx, parameters);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, SqliteTransaction? tx = null, params (string, object)[] parameters)
    {
        using var cmd = Command(sql, tx, parameters);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private void RaiseChanged(bool definitionsChanged, IReadOnlyList<string> affectedPaths)
        => TagsChanged?.Invoke(this, new TagsChangedEventArgs(definitionsChanged,
            affectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
}
