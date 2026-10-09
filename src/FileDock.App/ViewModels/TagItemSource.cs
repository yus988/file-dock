using System.IO;
using FileDock.Core.FileSystem;
using FileDock.Core.Models;
using FileDock.Core.Tags;

namespace FileDock.App.ViewModels;

/// <summary>
/// タグのタブ（DESIGN 4.7）。そのタグが付いた全項目を場所に関係なく並べる。
/// 実体が見つからない項目は MissingPaths に入れて灰色表示にする。TagsChanged で読み直す。
/// </summary>
public sealed class TagItemSource : IItemSource
{
    private readonly ITagStore _store;
    private readonly IDirectoryLister _lister;
    private bool _started;
    private bool _disposed;

    public TagItemSource(long tagId, ITagStore store, IDirectoryLister lister)
    {
        TagId = tagId;
        _store = store;
        _lister = lister;
    }

    public long TagId { get; }

    public ItemSourceKind Kind => ItemSourceKind.Collection;
    public string? FolderPath => null;
    public string Title => _store.FindTag(TagId)?.Name ?? "タグ";
    public string Description => $"タグ: {Title}";
    public bool ShowLocationColumn => true;
    public FolderWatchMode? WatchMode => null;

    public event EventHandler<FolderChangeBatch>? Changed;
    public event EventHandler? WatchModeChanged { add { } remove { } }

    public Task<ItemListing> LoadAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var tagged = _store.GetPathsWithTag(TagId);
        var entries = new List<FileEntry>(tagged.Count);
        var tagIds = new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var t in tagged)
        {
            if ((++count & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(t.Path)) continue;
            var entry = t.Exists ? _lister.TryGetEntry(t.Path) : null;
            if (entry is null)
            {
                // 実体が無い: 名前だけの仮の項目にする
                var name = Path.GetFileName(t.Path.TrimEnd('\\'));
                entry = new FileEntry(t.Path, string.IsNullOrEmpty(name) ? t.Path : name, false, 0,
                    DateTime.MinValue, DateTime.MinValue, FileAttributes.Normal);
                missing.Add(t.Path);
            }
            entries.Add(entry);
            try
            {
                tagIds[entry.FullPath] = _store.GetTagIds(t.Path);
            }
            catch (Exception ex)
            {
                Services.AppLog.Error($"タグの読み込みに失敗: {t.Path}", ex);
            }
        }
        return new ItemListing(entries, tagIds, missing);
    }, cancellationToken);

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _store.TagsChanged += OnTagsChanged;
    }

    private void OnTagsChanged(object? sender, TagsChangedEventArgs e)
    {
        if (_disposed) return;
        // 付与・定義のどちらが変わっても読み直す（差分は VM が ListingDiff で当てる）
        Changed?.Invoke(this, new FolderChangeBatch(string.Empty, [], RequiresFullRescan: true, FolderMissing: false));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_started) _store.TagsChanged -= OnTagsChanged;
    }
}
