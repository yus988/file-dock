using FileDock.Core.FileSystem;
using FileDock.Core.Models;
using FileDock.Core.Tags;

namespace FileDock.App.ViewModels;

public enum ItemSourceKind
{
    /// <summary>1 つのフォルダの直下。履歴・監視・パンくず・背景メニュー・貼り付けが有効。</summary>
    Folder,

    /// <summary>あちこちのフォルダの項目（タグ結果など）。「場所」列を出し、履歴・パンくず・背景メニューは無い。</summary>
    Collection,
}

/// <summary>一覧の中身。Entries と、パス → タグ ID（タグ無しは省略可）。MissingPaths は実体が見つからない項目（灰色表示）。</summary>
public sealed record ItemListing(
    IReadOnlyList<FileEntry> Entries,
    IReadOnlyDictionary<string, IReadOnlyList<long>> TagIds,
    IReadOnlySet<string>? MissingPaths = null);

/// <summary>
/// FolderViewModel が表示する項目の供給元。フォルダ以外（タグ結果など）はこれを実装して
/// FolderViewModel.ShowSource に渡す。
/// </summary>
public interface IItemSource : IDisposable
{
    ItemSourceKind Kind { get; }

    /// <summary>Folder なら対象フォルダ。Collection では null（貼り付け・新規作成・背景メニューは無効）。</summary>
    string? FolderPath { get; }

    /// <summary>タブ名の既定値（フォルダ名・タグ名）。</summary>
    string Title { get; }

    /// <summary>ツールチップ・ステータス用の説明（フルパスなど）。</summary>
    string Description { get; }

    /// <summary>「場所」列を出すか。</summary>
    bool ShowLocationColumn { get; }

    /// <summary>
    /// 全件を読む。スレッドプールで呼ばれる。フォルダが無い / 開けない場合は
    /// DirectoryNotFoundException / UnauthorizedAccessException / IOException を投げてよい（一覧の場所に表示する）。
    /// </summary>
    Task<ItemListing> LoadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 変更の通知（どのスレッドで発火してもよい。VM が UI スレッドへ戻す）。
    /// Collection では RequiresFullRescan=true だけを出せばよい（VM が LoadAsync をやり直して差分を適用する）。
    /// </summary>
    event EventHandler<FolderChangeBatch>? Changed;

    /// <summary>監視の状態（ステータスバー）。監視しないソースは null。</summary>
    FolderWatchMode? WatchMode { get; }

    /// <summary>WatchMode が変わった（どのスレッドでもよい）。</summary>
    event EventHandler? WatchModeChanged;

    /// <summary>購読後に 1 回呼ばれる。監視を始める。</summary>
    void Start();
}

/// <summary>1 フォルダの直下を一覧し、IFolderWatcher で監視する。</summary>
public sealed class FolderItemSource : IItemSource
{
    private readonly IDirectoryLister _lister;
    private readonly ITagStore _tagStore;
    private readonly IFolderWatcherFactory _watcherFactory;
    private IFolderWatcher? _watcher;
    private bool _disposed;

    public FolderItemSource(string folderPath, IDirectoryLister lister, ITagStore tagStore, IFolderWatcherFactory watcherFactory)
    {
        FolderPath = folderPath;
        _lister = lister;
        _tagStore = tagStore;
        _watcherFactory = watcherFactory;
    }

    public ItemSourceKind Kind => ItemSourceKind.Folder;
    public string FolderPath { get; }
    public string Title => Core.Paths.PathUtil.GetDisplayName(FolderPath);
    public string Description => FolderPath;
    public bool ShowLocationColumn => false;

    public event EventHandler<FolderChangeBatch>? Changed;
    public event EventHandler? WatchModeChanged;

    public FolderWatchMode? WatchMode => _watcher is IFolderWatcherStatus s ? s.Mode : (_disposed ? FolderWatchMode.Stopped : FolderWatchMode.NotStarted);

    public async Task<ItemListing> LoadAsync(CancellationToken cancellationToken)
    {
        var entriesTask = _lister.ListAsync(FolderPath, cancellationToken);
        var tagsTask = Task.Run(() => _tagStore.GetTagIdsInFolder(FolderPath), cancellationToken);
        var entries = await entriesTask.ConfigureAwait(false);
        IReadOnlyDictionary<string, IReadOnlyList<long>> tags;
        try
        {
            tags = await tagsTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Services.AppLog.Error("タグの読み込みに失敗", ex);
            tags = new Dictionary<string, IReadOnlyList<long>>();
        }
        return new ItemListing(entries, tags);
    }

    public void Start()
    {
        if (_disposed || _watcher is not null) return;
        try
        {
            var w = _watcherFactory.Create(FolderPath);
            w.Changed += OnWatcherChanged;
            if (w is IFolderWatcherStatus s) s.ModeChanged += OnModeChanged;
            _watcher = w;
            w.Start();
        }
        catch (Exception ex)
        {
            Services.AppLog.Error($"監視を開始できません: {FolderPath}", ex);
        }
        WatchModeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnWatcherChanged(object? sender, FolderChangeBatch e)
    {
        // Dispose 直後に届いた束は捨てる（FolderWatcher は進行中の 1 回だけ完了しうる）
        if (_disposed || !ReferenceEquals(sender, _watcher)) return;
        Changed?.Invoke(this, e);
    }

    private void OnModeChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        WatchModeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var w = _watcher;
        _watcher = null;
        if (w is null) return;
        w.Changed -= OnWatcherChanged;
        if (w is IFolderWatcherStatus s) s.ModeChanged -= OnModeChanged;
        w.Dispose();
    }
}
