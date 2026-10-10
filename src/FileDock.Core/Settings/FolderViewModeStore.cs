using System.Text.Json;
using System.Text.Json.Serialization;
using FileDock.Core.Paths;

namespace FileDock.Core.Settings;

/// <summary>
/// フォルダごとの表示モードの記憶（DESIGN 4.3.1、DataDirectory\folderviews.json）。
/// パスは大文字小文字を区別せず、最近使った順に Capacity 件まで残す。書き込みは一時ファイル経由（途中で落ちても壊さない）。
/// 読めないファイルは無視して空から始める。スレッドセーフ。
/// </summary>
public sealed class FolderViewModeStore
{
    public const string FileName = "folderviews.json";
    public const int DefaultCapacity = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly object _lock = new();
    private readonly string? _filePath;
    // 古い → 新しいの順。キーは正規化したパス（大文字小文字無視）
    private readonly LinkedList<(string Key, string Path, ViewMode Mode)> _order = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, string Path, ViewMode Mode)>> _map = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="filePath">保存先。null なら保存しない（メモリだけ）。</param>
    public FolderViewModeStore(string? filePath, int capacity = DefaultCapacity)
    {
        _filePath = filePath;
        Capacity = Math.Max(1, capacity);
        Load();
    }

    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_lock) return _map.Count;
        }
    }

    /// <summary>直近の保存に失敗したときの例外（保存できたら null）。</summary>
    public Exception? LastSaveError { get; private set; }

    /// <summary>記憶していなければ null。読んだフォルダは「最近使った」側へ移す（保存は次の Set のとき）。</summary>
    public ViewMode? Get(string folderPath)
    {
        var key = Key(folderPath);
        if (key is null) return null;
        lock (_lock)
        {
            if (!_map.TryGetValue(key, out var node)) return null;
            _order.Remove(node);
            _order.AddLast(node);
            return node.Value.Mode;
        }
    }

    /// <summary>記憶して保存する。上限を超えたら最も古いものから捨てる。</summary>
    public void Set(string folderPath, ViewMode mode)
    {
        var key = Key(folderPath);
        if (key is null) return;
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                node.Value = (key, folderPath, mode);
                _order.AddLast(node);
            }
            else
            {
                _map[key] = _order.AddLast((key, folderPath, mode));
                while (_map.Count > Capacity && _order.First is { } oldest)
                {
                    _order.RemoveFirst();
                    _map.Remove(oldest.Value.Key);
                }
            }
            Save();
        }
    }

    private static string? Key(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return PathUtil.NormalizeFullPath(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Load()
    {
        if (_filePath is null || !File.Exists(_filePath)) return;
        try
        {
            var data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(_filePath), JsonOptions);
            if (data?.Folders is null) return;
            foreach (var f in data.Folders)
            {
                if (f is null || !Enum.IsDefined(f.Mode) || Key(f.Path) is not { } key) continue;
                if (_map.TryGetValue(key, out var existing)) _order.Remove(existing);
                _map[key] = _order.AddLast((key, f.Path!, f.Mode));
            }
            while (_map.Count > Capacity && _order.First is { } oldest)
            {
                _order.RemoveFirst();
                _map.Remove(oldest.Value.Key);
            }
        }
        catch (Exception)
        {
            // 壊れたファイルは無視する（次の保存で作り直す）
            _order.Clear();
            _map.Clear();
        }
    }

    private void Save()
    {
        if (_filePath is null) return;
        try
        {
            var data = new FileData { Folders = _order.Select(e => (FolderData?)new FolderData { Path = e.Path, Mode = e.Mode }).ToList() };
            if (Path.GetDirectoryName(_filePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
            LastSaveError = null;
        }
        catch (Exception ex)
        {
            LastSaveError = ex;
        }
    }

    private sealed class FileData
    {
        public int Version { get; set; } = 1;
        public List<FolderData?>? Folders { get; set; }
    }

    private sealed class FolderData
    {
        public string? Path { get; set; }
        public ViewMode Mode { get; set; }
    }
}
