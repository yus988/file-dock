using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.Core.Paths;
using FileDock.Core.Settings;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>
/// アイコン表示のサムネイル（DESIGN 4.3.1）。シェルのサムネイルを非同期で取り、メモリ上限付きの LRU に置く。
/// ネットワーク上のパスは別の低優先度ワーカーで取る（止まったサーバーでローカルの取得を待たせない）。
/// </summary>
public sealed class ThumbnailCache
{
    /// <summary>キャッシュのメモリ上限（デコード後のピクセルで概算）。</summary>
    public const long DefaultMemoryCapBytes = 160L * 1024 * 1024;

    /// <summary>プレビュー パネルの大きなサムネイルのメモリ上限（アイコン表示のキャッシュとは別枠）。</summary>
    public const long PreviewMemoryCapBytes = 64L * 1024 * 1024;

    /// <summary>プレビュー パネルの大きなサムネイルの大きさの範囲（物理ピクセル）。</summary>
    public const int MinPreviewSize = 256;
    public const int MaxPreviewSize = 2048;
    private const int PreviewSizeStep = 256;

    private readonly IThumbnailProvider _local;
    private readonly Lazy<ThumbnailProvider> _network;
    private readonly LruByteCache<string, ImageSource> _cache;
    private readonly LruByteCache<string, ImageSource> _previewCache;

    public ThumbnailCache(IThumbnailProvider local, long memoryCapBytes = DefaultMemoryCapBytes)
    {
        _local = local;
        _network = new Lazy<ThumbnailProvider>(() => new ThumbnailProvider(lowPriority: true));
        _cache = new LruByteCache<string, ImageSource>(memoryCapBytes, EstimateBytes);
        _previewCache = new LruByteCache<string, ImageSource>(PreviewMemoryCapBytes, EstimateBytes);
    }

    private static readonly ConditionalWeakTable<AppServices, ThumbnailCache> Instances = new();

    /// <summary>AppServices ごとに 1 つ。</summary>
    public static ThumbnailCache For(AppServices services) => Instances.GetValue(services, s => new ThumbnailCache(s.Thumbnails));

    public static string Key(string path, DateTime lastWrite, int sizePx)
        => $"{sizePx}|{lastWrite.Ticks}|{path.ToUpperInvariant()}";

    public ImageSource? TryGet(string key) => _cache.TryGet(key, out var v) ? v : null;

    public async Task<ImageSource?> GetAsync(string path, DateTime lastWrite, int sizePx, CancellationToken ct)
    {
        var key = Key(path, lastWrite, sizePx);
        if (_cache.TryGet(key, out var cached)) return cached;
        var provider = ProviderFor(path);
        ImageSource? image;
        try
        {
            image = await provider.GetThumbnailAsync(path, sizePx, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        if (image is null || ct.IsCancellationRequested) return image;
        _cache.Add(key, image);
        return image;
    }

    /// <summary>
    /// プレビュー パネルの大きなサムネイル（DESIGN 4.14）。実物のサムネイルだけ（アイコンしか無ければ null）。
    /// アイコン表示のキャッシュを押し出さないよう別枠に置く。ネットワーク上のパスの振り分けは GetAsync と同じ。
    /// sizePx は PreviewSize で丸めた値を渡す（パネルの大きさが少し変わっただけで取り直さない）。取り消しは OperationCanceledException。
    /// </summary>
    public async Task<ImageSource?> GetPreviewAsync(string path, DateTime lastWrite, int sizePx, CancellationToken ct)
    {
        var key = Key(path, lastWrite, sizePx);
        if (_previewCache.TryGet(key, out var cached)) return cached;
        var image = await ProviderFor(path).GetThumbnailOnlyAsync(path, sizePx, ct);
        if (image is not null && !ct.IsCancellationRequested) _previewCache.Add(key, image);
        return image;
    }

    /// <summary>表示域の長辺（物理ピクセル）から、大きなサムネイルを頼む大きさ（256 刻みに切り上げ、256〜2048）。</summary>
    public static int PreviewSize(double longSidePx)
    {
        if (double.IsNaN(longSidePx) || longSidePx <= 0) return MinPreviewSize;
        var steps = (int)Math.Ceiling(Math.Min(longSidePx, MaxPreviewSize) / PreviewSizeStep);
        return Math.Clamp(steps * PreviewSizeStep, MinPreviewSize, MaxPreviewSize);
    }

    private IThumbnailProvider ProviderFor(string path) => PathUtil.IsNetworkPath(path) ? _network.Value : _local;

    private static long EstimateBytes(ImageSource image)
        => image is BitmapSource b ? Math.Max(1L, (long)b.PixelWidth * b.PixelHeight * 4) : 4096;
}

/// <summary>容量（バイトの概算）で上限を決める LRU。スレッドセーフ。</summary>
public sealed class LruByteCache<TKey, TValue> where TKey : notnull
{
    private readonly object _lock = new();
    private readonly long _capacity;
    private readonly Func<TValue, long> _size;
    private readonly LinkedList<(TKey Key, TValue Value, long Size)> _order = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, long Size)>> _map = new();
    private long _total;

    public LruByteCache(long capacityBytes, Func<TValue, long> size)
    {
        _capacity = Math.Max(1, capacityBytes);
        _size = size;
    }

    public long TotalBytes
    {
        get
        {
            lock (_lock) return _total;
        }
    }

    public int Count
    {
        get
        {
            lock (_lock) return _map.Count;
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddLast(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    public void Add(TKey key, TValue value)
    {
        var size = Math.Max(1, _size(value));
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _order.Remove(existing);
                _total -= existing.Value.Size;
                _map.Remove(key);
            }
            // 1 つで上限を超えるものは置かない
            if (size > _capacity) return;
            _map[key] = _order.AddLast((key, value, size));
            _total += size;
            while (_total > _capacity && _order.First is { } oldest)
            {
                _order.RemoveFirst();
                _map.Remove(oldest.Value.Key);
                _total -= oldest.Value.Size;
            }
        }
    }
}

/// <summary>フォルダごとの表示モードの記憶（AppServices ごとに 1 つ。キャプチャモードでは保存しない）。</summary>
public static class FolderViewModes
{
    private static readonly ConditionalWeakTable<AppServices, FolderViewModeStore> Instances = new();

    public static FolderViewModeStore For(AppServices services) => Instances.GetValue(services, s =>
        new FolderViewModeStore(s.IsCaptureMode ? null : System.IO.Path.Combine(s.SettingsStore.DataDirectory, FolderViewModeStore.FileName)));
}
