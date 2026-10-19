using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.Core.FileSystem;
using FileDock.Core.Models;
using FileDock.Core.Navigation;
using FileDock.Core.Paths;
using FileDock.Core.Text;

namespace FileDock.App.ViewModels;

public sealed record Breadcrumb(string Path, string Name);

public sealed class ToastEventArgs(string message, bool isError) : EventArgs
{
    public string Message { get; } = message;
    public bool IsError { get; } = isError;
}

/// <summary>別のフォルダへ移る前の問い合わせ（ロック中のタブ。DESIGN 4.1）。Cancel にすると移動しない（受け手が新しいタブで開く）。</summary>
public sealed class NavigatingEventArgs(string path, string? selectItem) : EventArgs
{
    public string Path { get; } = path;
    public string? SelectItem { get; } = selectItem;
    public bool Cancel { get; set; }
}

/// <summary>Items の Reset の後。ScrollToTop はユーザーが並べ替えを変えたとき（ビューは選択を保ったまま先頭へスクロールする。DESIGN 4.3）。</summary>
public sealed class VisibleItemsResetEventArgs(bool scrollToTop) : EventArgs
{
    public static readonly VisibleItemsResetEventArgs KeepPosition = new(false);

    public bool ScrollToTop { get; } = scrollToTop;
}

/// <summary>VM からビューへの選択要求（行の選択・フォーカス・インライン名前変更の開始）。</summary>
public sealed class SelectionRequestEventArgs(IReadOnlyList<FileItemViewModel> items, bool focus, bool beginRename) : EventArgs
{
    public IReadOnlyList<FileItemViewModel> Items { get; } = items;
    public bool Focus { get; } = focus;
    public bool BeginRename { get; } = beginRename;
}

/// <summary>
/// ブラウズビューの状態。表示項目は IItemSource から読み、監視の差分を UI スレッドで反映する。
/// フォルダモード（NavigateTo）と、コレクションモード（ShowSource。タグ結果など）を持つ。
/// メニュー・ドラッグ&ドロップ・名前変更の入力処理はビュー（FolderView）側にある。
/// </summary>
public sealed class FolderViewModel : ObservableBase, IDisposable
{
    private const int IncrementalLimit = 200;
    private const int DiffResetThreshold = 1000;

    private readonly AppServices _services;
    private readonly Dispatcher _dispatcher;
    private readonly FileItemContext _context;
    private readonly NavigationHistory<string> _history = new();
    private readonly Dictionary<string, FileItemViewModel> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<FolderChangeBatch> _batchQueue = new();

    private IItemSource? _source;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private bool _processing;
    private bool _rescanAfterLoad;
    /// <summary>読み込みに失敗して破棄した供給元（その後に届いた通知を無視する）。</summary>
    private IItemSource? _failedSource;
    /// <summary>タグの付け外しの通番と、パスごとの最後の通番（再読み込みが古いタグで上書きしないように）。</summary>
    private long _tagChangeSeq;
    private readonly Dictionary<string, long> _tagChangedAt = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <summary>求められた並び（見出しの表示・保存・次の読み込みに使う）。</summary>
    private ItemComparer _comparer = new(SortColumn.Name, false);
    /// <summary>Items の今の並び（差分の挿入位置に使う）。バックグラウンドの並べ替えを反映するまでは _comparer と違う。</summary>
    private ItemComparer _itemsOrder = new(SortColumn.Name, false);
    /// <summary>Items の中身・並び・行の並べ替えキーが変わるたびに増やす（バックグラウンドで並べた結果が古くないかの確認）。</summary>
    private int _orderVersion;
    /// <summary>並べ替えの要求の通番（後の要求が来たら前の結果は捨てる）。</summary>
    private int _sortRequest;
    private Task _pendingSort = Task.CompletedTask;
    /// <summary>ユーザーが選んだ並び（これを反映する Reset で先頭へスクロールさせる）。反映したら null。</summary>
    private ItemComparer? _userSortComparer;
    private bool _showHidden;
    private string _filterText = string.Empty;
    private readonly HashSet<long> _tagFilter = [];

    private HashSet<string>? _pendingSelect;
    private DateTime _pendingSelectDeadline;
    private string? _pendingRenamePath;

    private string? _currentPath;
    private string _title = string.Empty;
    private string _description = string.Empty;
    private bool _isLoading;
    private string? _errorMessage;
    private string _itemCountText = string.Empty;
    private string _selectionText = string.Empty;
    private string _watchStatusText = string.Empty;
    private IReadOnlyList<FileItemViewModel> _selectedItems = [];
    private CancellationTokenSource? _selectionSizeCts;
    /// <summary>直近に合計を出した選択（件数・ファイルの合計・フォルダ）と、数え終えたか。</summary>
    private string? _selectionSizeKey;
    private bool _selectionSizeDone;

    public FolderViewModel(AppServices services)
    {
        _services = services;
        _dispatcher = services.Dispatcher;
        _context = new FileItemContext(services.Icons, services.Tags, a => _dispatcher.InvokeAsync(a))
        {
            ShowExtensions = services.Settings.ShowFileExtensions,
        };
        _showHidden = services.Settings.ShowHiddenFiles;
        _services.SettingsChanged += OnSettingsChanged;
        _services.Tags.Changed += OnTagsChanged;
        _services.TaggedPathsRemoved += OnTaggedPathsRemoved;
        Items.CollectionChanged += (_, _) => _orderVersion++;
    }

    // ---- 公開状態 ----

    /// <summary>表示中の項目（絞り込み・並べ替え済み）。</summary>
    public BulkObservableCollection<FileItemViewModel> Items { get; } = new();

    public ObservableCollection<Breadcrumb> Breadcrumbs { get; } = new();

    public IItemSource? Source => _source;

    public ItemSourceKind Mode => _source?.Kind ?? ItemSourceKind.Folder;

    /// <summary>フォルダモードの現在のフォルダ。コレクションモードでは null。</summary>
    public string? CurrentPath
    {
        get => _currentPath;
        private set => Set(ref _currentPath, value);
    }

    /// <summary>タブ名の既定値（フォルダ名・タグ名）。</summary>
    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    /// <summary>フルパスなど（ツールチップ用）。</summary>
    public string Description
    {
        get => _description;
        private set => Set(ref _description, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    /// <summary>一覧の場所に出すエラー（アクセス拒否・見つからない）。null なら一覧を出す。</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => Set(ref _errorMessage, value);
    }

    public string ItemCountText
    {
        get => _itemCountText;
        private set => Set(ref _itemCountText, value);
    }

    public string SelectionText
    {
        get => _selectionText;
        private set => Set(ref _selectionText, value);
    }

    public string WatchStatusText
    {
        get => _watchStatusText;
        private set => Set(ref _watchStatusText, value);
    }

    public bool CanGoBack => Mode == ItemSourceKind.Folder && _history.CanGoBack;
    public bool CanGoForward => Mode == ItemSourceKind.Folder && _history.CanGoForward;
    public bool CanGoUp => Mode == ItemSourceKind.Folder && _currentPath is not null && Path.GetDirectoryName(_currentPath) is not null;

    public SortColumn SortColumn => _comparer.Column;
    public bool SortDescending => _comparer.Descending;

    public string FilterText
    {
        get => _filterText;
        set
        {
            value ??= string.Empty;
            if (Set(ref _filterText, value)) RebuildVisible();
        }
    }

    /// <summary>タグの絞り込み（OR）。空なら絞り込まない。変更後は SetTagFilter で反映する。</summary>
    public IReadOnlyCollection<long> TagFilter => _tagFilter;

    public void SetTagFilter(IEnumerable<long> tagIds)
    {
        _tagFilter.Clear();
        foreach (var id in tagIds) _tagFilter.Add(id);
        RebuildVisible();
    }

    public IReadOnlyList<FileItemViewModel> SelectedItems => _selectedItems;

    /// <summary>拡張子表示の状態（名前変更時の選択範囲に使う）。</summary>
    public bool ShowExtensions => _context.ShowExtensions;

    // ---- イベント ----

    public event EventHandler<ToastEventArgs>? ToastRequested;
    public event EventHandler<SelectionRequestEventArgs>? SelectionRequested;

    /// <summary>Items を Reset する直前・直後（ビューが選択とスクロール位置を退避・復元する）。</summary>
    public event EventHandler? VisibleItemsResetting;
    public event EventHandler<VisibleItemsResetEventArgs>? VisibleItemsReset;

    /// <summary>新しい場所の読み込みを始めた（ビューは絞り込み・名前変更の状態を戻す）。</summary>
    public event EventHandler? Navigated;

    /// <summary>今のフォルダから別のフォルダへ移ろうとしている（移動・戻る・進む・上へ）。再読み込み・同じフォルダでは出さない。</summary>
    public event EventHandler<NavigatingEventArgs>? Navigating;

    /// <summary>ビューの選択が変わった（SetSelection の後。プレビュー パネルが追う）。</summary>
    public event EventHandler? SelectionChanged;

    public void ShowToast(string message, bool isError = false) => ToastRequested?.Invoke(this, new ToastEventArgs(message, isError));

    // ---- ナビゲーション ----

    /// <summary>フォルダを開く。selectItem はそのフォルダ内のフルパス（選択してフォーカス）。</summary>
    public Task NavigateTo(string path, string? selectItem = null) => NavigateCore(path, selectItem, addToHistory: true, redirectable: true);

    private Task NavigateCore(string path, string? selectItem, bool addToHistory, bool redirectable)
    {
        string normalized;
        try
        {
            normalized = PathUtil.NormalizeFullPath(path);
        }
        catch (Exception)
        {
            ShowToast($"パスを解釈できませんでした: {path}", isError: true);
            return Task.CompletedTask;
        }
        if (redirectable && IsRedirected(normalized, selectItem)) return Task.CompletedTask;
        if (addToHistory) _history.Navigate(normalized);
        else _history.ReplaceCurrent(normalized);
        var src = new FolderItemSource(normalized, _services.DirectoryLister, _services.TagStore, _services.WatcherFactory);
        return LoadSourceAsync(src, selectItem);
    }

    /// <summary>フォルダ以外の供給元（タグ結果など）を表示する。履歴は使わない。</summary>
    public Task ShowSource(IItemSource source) => LoadSourceAsync(source, null);

    public void GoBack()
    {
        if (!CanGoBack) return;
        var from = _currentPath;
        var peek = _history.BackItems[0];
        if (IsRedirected(peek, ChildToSelect(peek, from))) return;
        var target = _history.GoBack();
        _ = LoadSourceAsync(CreateFolderSource(target), ChildToSelect(target, from));
    }

    public void GoForward()
    {
        if (!CanGoForward) return;
        var from = _currentPath;
        var peek = _history.ForwardItems[0];
        if (IsRedirected(peek, ChildToSelect(peek, from))) return;
        var target = _history.GoForward();
        _ = LoadSourceAsync(CreateFolderSource(target), ChildToSelect(target, from));
    }

    public void GoUp()
    {
        if (!CanGoUp || _currentPath is null) return;
        var parent = Path.GetDirectoryName(_currentPath);
        if (parent is null) return;
        _ = NavigateTo(parent, _currentPath);
    }

    /// <summary>F5。差分ではなく読み直す（選択は保つ）。</summary>
    public void Refresh()
    {
        if (_source is null) return;
        if (_source is FolderItemSource fs)
        {
            var selected = _selectedItems.Select(i => i.FullPath).ToList();
            _ = LoadSourceAsync(CreateFolderSource(fs.FolderPath), null, selected);
        }
        else
        {
            _ = RescanAsync(_generation);
        }
    }

    /// <summary>
    /// ウィンドウがアクティブに戻ったとき。エラー表示中・監視停止中なら読み直す。
    /// タグのタブはファイルを監視しないので、他アプリでの削除・移動を拾うため毎回読み直す。
    /// </summary>
    public void RefreshIfUnhealthy()
    {
        if (_source is null || IsLoading) return;
        if (ErrorMessage is not null || _source.WatchMode == FolderWatchMode.Stopped || _source is TagItemSource) Refresh();
    }

    /// <summary>別のフォルダへ移る前に Navigating で問い合わせる。受け手が取り消したら true（このタブは移動しない）。</summary>
    private bool IsRedirected(string target, string? selectItem)
    {
        if (Navigating is null || Mode != ItemSourceKind.Folder || _currentPath is null || PathUtil.PathEquals(target, _currentPath)) return false;
        var args = new NavigatingEventArgs(target, selectItem);
        Navigating(this, args);
        return args.Cancel;
    }

    private FolderItemSource CreateFolderSource(string path)
        => new(path, _services.DirectoryLister, _services.TagStore, _services.WatcherFactory);

    private static string? ChildToSelect(string target, string? from)
    {
        // 戻った先が元の場所の祖先なら、通ってきた子フォルダを選ぶ
        if (from is null || !PathUtil.IsSameOrDescendant(target, from) || PathUtil.PathEquals(target, from)) return null;
        var rel = Path.GetRelativePath(target, from);
        var first = rel.Split('\\')[0];
        return Path.Combine(target, first);
    }

    private async Task LoadSourceAsync(IItemSource src, string? selectItem, IReadOnlyList<string>? reselect = null)
    {
        if (_disposed)
        {
            src.Dispose();
            return;
        }

        var gen = ++_generation;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        var old = _source;
        if (old is not null)
        {
            old.Changed -= OnSourceChanged;
            old.WatchModeChanged -= OnWatchModeChanged;
            old.Dispose();
        }
        _source = src;
        _tagChangedAt.Clear();
        _batchQueue.Clear();
        _processing = false;
        _rescanAfterLoad = false;
        _pendingSelect = null;
        _pendingRenamePath = null;

        CurrentPath = src.Kind == ItemSourceKind.Folder ? src.FolderPath : null;
        Title = src.Title;
        Description = src.Description;
        UpdateBreadcrumbs();
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        ErrorMessage = null;
        IsLoading = true;
        _byPath.Clear();
        _selectedItems = [];
        VisibleItemsResetting?.Invoke(this, EventArgs.Empty);
        Items.ReplaceAll([]);
        VisibleItemsReset?.Invoke(this, VisibleItemsResetEventArgs.KeepPosition);
        UpdateCounts();
        Navigated?.Invoke(this, EventArgs.Empty);

        src.Changed += OnSourceChanged;
        src.WatchModeChanged += OnWatchModeChanged;
        src.Start();
        UpdateWatchStatus();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var comparer = _comparer;
            var context = _context;
            var filter = CaptureFilter(src.Kind);
            // 並べ替えまでバックグラウンドで済ませる（種類列だけはシェルの種類名を使うので UI スレッドで）
            var sortInBackground = comparer.Column != SortColumn.Type;
            var (all, visible) = await Task.Run(async () =>
            {
                var listing = await src.LoadAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var built = BuildItems(context, listing);
                var vis = built.Where(i => filter.Passes(i)).ToList();
                if (sortInBackground) vis = comparer.SortCopy(vis);
                return (built, vis);
            }, ct);
            if (gen != _generation) return;

            foreach (var item in all) _byPath[item.FullPath] = item;
            // 読み込み中に並べ替え・絞り込みが変わった（タブの複製、見出しのクリック、絞り込みの入力など）: 今の条件で作り直す
            if (!ReferenceEquals(comparer, _comparer) || !filter.SameAs(CaptureFilter(src.Kind)))
            {
                comparer = _comparer;
                var current = CaptureFilter(src.Kind);
                visible = all.Where(current.Passes).ToList();
                sortInBackground = false;
            }
            if (!sortInBackground) visible = comparer.SortCopy(visible);
            Items.ReplaceAll(visible);
            _itemsOrder = comparer;
            // 読み込みの一覧は先頭から出るので、読み込み中に選んだ並べ替えの「先頭へ」は済んだものとする
            _userSortComparer = null;
            IsLoading = false;
            UpdateCounts();
            if (stopwatch.ElapsedMilliseconds > 300 || _services.IsCaptureMode)
                AppLog.Info($"一覧の読み込み: {all.Count:N0} 件 {stopwatch.ElapsedMilliseconds} ms ({src.Description})");

            var toSelect = new List<FileItemViewModel>();
            if (selectItem is not null && _byPath.TryGetValue(selectItem, out var sel)) toSelect.Add(sel);
            if (reselect is not null)
            {
                foreach (var p in reselect)
                    if (_byPath.TryGetValue(p, out var it)) toSelect.Add(it);
            }
            SelectionRequested?.Invoke(this, new SelectionRequestEventArgs(toSelect, focus: true, beginRename: false));
            // 読み込み中に頼まれた選択（シェルからの「エクスプローラーで表示」など）。期限は読み込みの後から数える
            if (_pendingSelect is not null)
            {
                _pendingSelectDeadline = DateTime.UtcNow.AddSeconds(5);
                RaisePendingSelection();
            }

            if (_rescanAfterLoad)
            {
                _rescanAfterLoad = false;
                _batchQueue.Enqueue(new FolderChangeBatch(src.FolderPath ?? string.Empty, [], true, false));
                StartProcessing();
            }
        }
        catch (OperationCanceledException) when (gen != _generation || ct.IsCancellationRequested)
        {
            // 次の移動で取り消された
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            IsLoading = false;
            // 読み込み中に届いた監視の通知（消失など）は捨て、エラー表示に揃える（届く順で結果が変わらないように）
            _batchQueue.Clear();
            _rescanAfterLoad = false;
            _failedSource = src;
            ErrorMessage = DescribeLoadError(ex, src);
            if (ex is not (DirectoryNotFoundException or UnauthorizedAccessException or IOException))
                AppLog.Error($"一覧の読み込みに失敗: {src.Description}", ex);
            // 開けないフォルダは監視しない
            src.Changed -= OnSourceChanged;
            src.WatchModeChanged -= OnWatchModeChanged;
            src.Dispose();
            UpdateWatchStatus(forceStopped: true);
            UpdateCounts();
        }
    }

    private static List<FileItemViewModel> BuildItems(FileItemContext context, ItemListing listing)
    {
        var list = new List<FileItemViewModel>(listing.Entries.Count);
        foreach (var e in listing.Entries)
        {
            listing.TagIds.TryGetValue(e.FullPath, out var tags);
            var missing = listing.MissingPaths?.Contains(e.FullPath) ?? false;
            list.Add(new FileItemViewModel(context, e, tags, missing));
        }
        return list;
    }

    private static string DescribeLoadError(Exception ex, IItemSource src) => ex switch
    {
        DirectoryNotFoundException => $"フォルダーが見つかりません。\n{src.Description}",
        UnauthorizedAccessException => $"このフォルダーを開くアクセス許可がありません。\n{src.Description}",
        IOException io => $"フォルダーを開けませんでした。\n{io.Message}",
        _ => $"一覧を読み込めませんでした。\n{ex.Message}",
    };

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        if (_currentPath is null) return;
        try
        {
            foreach (var p in PathUtil.GetAncestry(_currentPath))
                Breadcrumbs.Add(new Breadcrumb(p, PathUtil.GetDisplayName(p)));
        }
        catch (Exception)
        {
            Breadcrumbs.Add(new Breadcrumb(_currentPath, _currentPath));
        }
    }

    // ---- 表示の絞り込みと並べ替え ----

    private bool Passes(FileItemViewModel item) => CaptureFilter(Mode).Passes(item);

    /// <summary>表示条件のスナップショット（バックグラウンドでも使えるように）。</summary>
    private FilterState CaptureFilter(ItemSourceKind mode)
        => new(_showHidden || mode != ItemSourceKind.Folder, _filterText, _tagFilter.Count > 0 ? [.. _tagFilter] : null);

    private sealed record FilterState(bool ShowHidden, string Text, HashSet<long>? Tags)
    {
        public bool Passes(FileItemViewModel item)
        {
            if (!ShowHidden && item.IsHidden) return false;
            if (Text.Length > 0 && item.Name.IndexOf(Text, StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (Tags is not null && !item.TagIds.Any(Tags.Contains)) return false;
            return true;
        }

        /// <summary>同じ条件か（record の既定の比較は HashSet を参照で比べるため使わない）。</summary>
        public bool SameAs(FilterState other)
            => ShowHidden == other.ShowHidden && string.Equals(Text, other.Text, StringComparison.Ordinal)
               && (Tags is null ? other.Tags is null : other.Tags is not null && Tags.SetEquals(other.Tags));
    }

    /// <summary>ヘッダークリック。同じ列なら昇順 ↔ 降順。ユーザーの並べ替えとして先頭へスクロールさせる。</summary>
    public void SortBy(SortColumn column)
    {
        // 同じ列をもう一度押したら逆順。別の列は、日時・サイズなら降順から（設定）、それ以外は昇順から
        var desc = _comparer.Column == column
            ? !_comparer.Descending
            : _services.Settings.DateAndSizeSortDescendingFirst && column is SortColumn.Date or SortColumn.Created or SortColumn.Size;
        SetSort(column, desc, userRequest: true);
    }

    /// <summary>
    /// 並びを変える。SortColumn・SortDescending はすぐ変わり、Items は並べ終えてから 1 回の Reset で入れ替える
    /// （キーは UI スレッドで取り出し、比較はバックグラウンド。1 万件でも UI を止めない）。
    /// userRequest はユーザーが並べ替えを選んだとき（見出し・メニュー）。反映の Reset でビューを先頭へスクロールさせる
    /// （復元・列を隠したときの戻しなどはスクロール位置を保つ）。
    /// </summary>
    public void SetSort(SortColumn column, bool descending, bool userRequest = false)
    {
        _comparer = new ItemComparer(column, descending);
        _userSortComparer = userRequest ? _comparer : null;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        _pendingSort = SortItemsAsync(++_sortRequest);
    }

    /// <summary>並べ替えの反映を待つ（確認用。反映済みならすぐ終わる）。</summary>
    internal Task WhenSorted => _pendingSort;

    private async Task SortItemsAsync(int request)
    {
        // 並べている間に一覧が変わったら（監視の差分など）、今の中身で並べ直す。変化が続くときは UI スレッドで並べて終える
        for (var attempt = 0; ; attempt++)
        {
            var comparer = _comparer;
            if (ReferenceEquals(comparer, _itemsOrder)) return;
            if (attempt == 3)
            {
                RebuildVisible();
                return;
            }
            var version = _orderVersion;
            var keys = comparer.ExtractKeys(Items);
            var sorted = await Task.Run(() => comparer.SortKeys(keys));
            if (request != _sortRequest || _disposed) return;
            if (version != _orderVersion) continue;
            ApplyVisible(sorted, comparer);
            return;
        }
    }

    private void RebuildVisible()
    {
        var filter = CaptureFilter(Mode);
        var visible = _comparer.SortCopy(_byPath.Values.Where(filter.Passes).ToList());
        ApplyVisible(visible, _comparer);
    }

    /// <summary>並べ終えた表示項目を 1 回の Reset で入れ替える（ビューが選択とスクロール位置を退避・復元する）。</summary>
    private void ApplyVisible(List<FileItemViewModel> visible, ItemComparer order)
    {
        VisibleItemsResetting?.Invoke(this, EventArgs.Empty);
        Items.ReplaceAll(visible);
        _itemsOrder = order;
        var toTop = _userSortComparer is not null && ReferenceEquals(order, _userSortComparer);
        if (toTop) _userSortComparer = null;
        VisibleItemsReset?.Invoke(this, toTop ? new VisibleItemsResetEventArgs(true) : VisibleItemsResetEventArgs.KeepPosition);
        UpdateCounts();
    }

    private int FindInsertIndex(FileItemViewModel item, int skipIndex = -1)
    {
        var count = Items.Count - (skipIndex >= 0 ? 1 : 0);
        int lo = 0, hi = count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            var real = skipIndex >= 0 && mid >= skipIndex ? mid + 1 : mid;
            if (_itemsOrder.Compare(Items[real], item) <= 0) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>表示条件・並び位置を合わせ直す（選択を保つため Move を使う）。</summary>
    private void Reposition(FileItemViewModel item)
    {
        // 行のキーが変わったかもしれない（並べている途中の結果は使わない）
        _orderVersion++;
        var visible = Passes(item);
        var idx = Items.IndexOf(item);
        if (visible && idx < 0)
        {
            Items.Insert(FindInsertIndex(item), item);
        }
        else if (!visible && idx >= 0)
        {
            Items.RemoveAt(idx);
        }
        else if (visible)
        {
            var target = FindInsertIndex(item, idx);
            if (target != idx) Items.Move(idx, target);
        }
    }

    // ---- 項目の追加・更新・削除 ----

    private FileItemViewModel Upsert(FileEntry entry, IReadOnlyList<long>? tagIds)
    {
        if (_byPath.TryGetValue(entry.FullPath, out var item))
        {
            item.Update(entry);
            if (tagIds is not null && !tagIds.SequenceEqual(item.TagIds)) item.SetTagIds(tagIds);
            Reposition(item);
        }
        else
        {
            item = new FileItemViewModel(_context, entry, tagIds);
            _byPath[entry.FullPath] = item;
            if (Passes(item)) Items.Insert(FindInsertIndex(item), item);
            OnItemArrived(item);
        }
        return item;
    }

    private void Remove(string path)
    {
        if (!_byPath.Remove(path, out var item)) return;
        item.IsRenaming = false;
        Items.Remove(item);
        // フォルダの一覧から消えたタグ付きの項目を、タグのタブへ知らせる
        if (Mode == ItemSourceKind.Folder && item.TagIds.Count > 0) _services.NotifyTaggedPathsRemoved([path]);
    }

    /// <summary>別のタブでタグ付きの項目が消えた。タグのタブで表示中なら読み直す（実体が無ければ灰色になる）。</summary>
    private void OnTaggedPathsRemoved(object? sender, IReadOnlyList<string> paths)
    {
        if (_disposed || _source is not TagItemSource || !paths.Any(_byPath.ContainsKey)) return;
        if (IsLoading)
        {
            _rescanAfterLoad = true;
            return;
        }
        _batchQueue.Enqueue(new FolderChangeBatch(string.Empty, [], true, false));
        StartProcessing();
    }

    private void Rekey(FileItemViewModel item, FileEntry entry, IReadOnlyList<long>? tagIds)
    {
        _byPath.Remove(item.FullPath);
        item.Update(entry);
        _byPath[entry.FullPath] = item;
        if (tagIds is not null) item.SetTagIds(tagIds);
        Reposition(item);
    }

    public FileItemViewModel? Find(string path) => _byPath.GetValueOrDefault(path);

    /// <summary>
    /// アプリ内の作成・名前変更の直後に、監視を待たずにその項目を反映する（監視の後続イベントとは冪等）。
    /// 現在のフォルダ直下でなければ何もしない。
    /// </summary>
    public FileItemViewModel? UpsertNow(string path, IReadOnlyList<long>? tagIds = null)
    {
        if (!IsDirectChild(path)) return null;
        var entry = _services.DirectoryLister.TryGetEntry(path);
        if (entry is null) return null;
        var item = Upsert(entry, tagIds ?? SafeGetTagIds(path));
        UpdateCounts();
        return item;
    }

    /// <summary>アプリ内の削除の直後。実体が無くなっていれば一覧から外す。</summary>
    public void RemoveIfGone(string path)
    {
        if (!_byPath.ContainsKey(path)) return;
        if (File.Exists(path) || Directory.Exists(path)) return;
        Remove(path);
        UpdateCounts();
    }

    /// <summary>アプリ内の名前変更の直後。選択を保ったまま行を書き換える。</summary>
    public FileItemViewModel? ApplyRename(string oldPath, string newPath)
    {
        var entry = _services.DirectoryLister.TryGetEntry(newPath);
        if (entry is null) return null;
        if (_byPath.TryGetValue(oldPath, out var item) && !_byPath.ContainsKey(newPath))
        {
            Rekey(item, entry, SafeGetTagIds(newPath));
            UpdateCounts();
            return item;
        }
        return UpsertNow(newPath);
    }

    private bool IsDirectChild(string path)
    {
        if (Mode != ItemSourceKind.Folder || _currentPath is null) return false;
        var parent = Path.GetDirectoryName(path);
        return parent is not null && PathUtil.PathEquals(parent, _currentPath);
    }

    private IReadOnlyList<long> SafeGetTagIds(string path)
    {
        try
        {
            return _services.TagStore.GetTagIds(path);
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの取得に失敗", ex);
            return [];
        }
    }

    // ---- 作成・貼り付け後の選択 ----

    /// <summary>
    /// これらのパスが一覧に現れたら選択する（監視の反映を待つ。数秒で期限切れ）。
    /// beginRename=true なら最初の 1 件でインライン名前変更を始める。
    /// </summary>
    public void SelectWhenAvailable(IEnumerable<string> paths, bool beginRename = false)
    {
        _pendingSelect = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        _pendingSelectDeadline = DateTime.UtcNow.AddSeconds(5);
        _pendingRenamePath = beginRename ? _pendingSelect.FirstOrDefault() : null;
        RaisePendingSelection();
    }

    private void OnItemArrived(FileItemViewModel item)
    {
        if (_pendingSelect is null) return;
        if (DateTime.UtcNow > _pendingSelectDeadline)
        {
            _pendingSelect = null;
            _pendingRenamePath = null;
            return;
        }
        if (_pendingSelect.Contains(item.FullPath)) RaisePendingSelection();
    }

    private void RaisePendingSelection()
    {
        if (_pendingSelect is null) return;
        var present = _pendingSelect.Select(p => _byPath.GetValueOrDefault(p)).OfType<FileItemViewModel>().ToList();
        if (present.Count == 0) return;
        var rename = _pendingRenamePath is not null && present.Count == 1
                     && string.Equals(present[0].FullPath, _pendingRenamePath, StringComparison.OrdinalIgnoreCase);
        if (rename) _pendingRenamePath = null;
        SelectionRequested?.Invoke(this, new SelectionRequestEventArgs(present, focus: true, beginRename: rename));
        if (present.Count == _pendingSelect.Count) _pendingSelect = null;
    }

    /// <summary>ビューの選択が変わった。</summary>
    public void SetSelection(IReadOnlyList<FileItemViewModel> selected)
    {
        _selectedItems = selected;
        UpdateSelectionText();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 監視の反映 ----

    private void OnSourceChanged(object? sender, FolderChangeBatch batch)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || !ReferenceEquals(sender, _source)) return;
            // 読み込みに失敗してエラー表示中（供給元は破棄済み）。後から届いた通知では動かない
            if (ReferenceEquals(sender, _failedSource)) return;
            if (IsLoading)
            {
                _rescanAfterLoad = true;
                if (batch.FolderMissing)
                {
                    _batchQueue.Enqueue(batch);
                }
                return;
            }
            _batchQueue.Enqueue(batch);
            StartProcessing();
        });
    }

    private void OnWatchModeChanged(object? sender, EventArgs e)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || !ReferenceEquals(sender, _source)) return;
            UpdateWatchStatus();
        });
    }

    private void StartProcessing()
    {
        if (_processing) return;
        _ = ProcessQueueAsync(_generation);
    }

    private async Task ProcessQueueAsync(int gen)
    {
        _processing = true;
        try
        {
            while (_batchQueue.Count > 0 && gen == _generation && !_disposed)
            {
                var batch = _batchQueue.Dequeue();
                if (batch.FolderMissing && Mode == ItemSourceKind.Folder)
                {
                    _batchQueue.Clear();
                    HandleFolderMissing();
                    return;
                }
                if (batch.RequiresFullRescan || batch.Changes.Count > IncrementalLimit)
                {
                    // 再列挙はそれまでの変更を全部含むので、溜まった束も捨てる
                    _batchQueue.Clear();
                    await RescanAsync(gen);
                    continue;
                }
                await ApplyChangesAsync(batch.Changes, gen);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("変更の反映に失敗", ex);
        }
        finally
        {
            if (gen == _generation) _processing = false;
        }
    }

    private sealed record ResolvedChange(FolderChange Change, FileEntry? Entry, IReadOnlyList<long>? TagIds);

    private async Task ApplyChangesAsync(IReadOnlyList<FolderChange> changes, int gen)
    {
        var lister = _services.DirectoryLister;
        var tagStore = _services.TagStore;
        var isFolder = Mode == ItemSourceKind.Folder;
        var known = new HashSet<string>(_byPath.Keys, StringComparer.OrdinalIgnoreCase);

        // ディスクと DB はバックグラウンドで読む
        var resolved = await Task.Run(() =>
        {
            var list = new List<ResolvedChange>(changes.Count);
            for (var i = 0; i < changes.Count; i++)
            {
                var c = changes[i];
                var entry = lister.TryGetEntry(c.FullPath);
                IReadOnlyList<long>? tags = null;
                if (entry is not null)
                {
                    try
                    {
                        if (c.Kind == FolderChangeKind.Renamed && c.OldFullPath is not null && isFolder
                            && !OldPathReoccupied(c, changes, i, lister))
                        {
                            // アプリ外の名前変更にもタグを追従させる（アプリ内操作で既に移していれば何もしない）
                            tagStore.NotifyMoved(c.OldFullPath, c.FullPath);
                        }
                        if (c.Kind is FolderChangeKind.Created or FolderChangeKind.Renamed || !known.Contains(c.FullPath))
                            tags = tagStore.GetTagIds(c.FullPath);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("タグの追従に失敗", ex);
                    }
                }
                list.Add(new ResolvedChange(c, entry, tags));
            }
            return list;
        });
        if (gen != _generation || _disposed) return;

        foreach (var r in resolved)
        {
            var c = r.Change;
            if (c.Kind == FolderChangeKind.Renamed && c.OldFullPath is not null)
            {
                if (r.Entry is null)
                {
                    Remove(c.OldFullPath);
                    Remove(c.FullPath);
                }
                else if (_byPath.TryGetValue(c.OldFullPath, out var oldItem) && !_byPath.ContainsKey(c.FullPath)
                         && !string.Equals(c.OldFullPath, c.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    Rekey(oldItem, r.Entry, r.TagIds);
                }
                else
                {
                    if (!string.Equals(c.OldFullPath, c.FullPath, StringComparison.OrdinalIgnoreCase)) Remove(c.OldFullPath);
                    if (IsAcceptable(r.Entry)) Upsert(r.Entry, r.TagIds);
                }
                continue;
            }

            if (r.Entry is null) Remove(c.FullPath);
            else if (IsAcceptable(r.Entry)) Upsert(r.Entry, r.TagIds);
        }
        UpdateCounts();
        UpdateSelectionText();
    }

    /// <summary>
    /// 名前変更の元の名前に、すぐ別のファイルができた（元をバックアップ名へ変えて差し替える保存。File.Replace など）。
    /// このときタグは元の名前のまま（編集中の文書）に残し、バックアップへは移さない。大文字小文字だけの変更は対象外。
    /// </summary>
    private static bool OldPathReoccupied(FolderChange rename, IReadOnlyList<FolderChange> changes, int index, IDirectoryLister lister)
    {
        var old = rename.OldFullPath!;
        if (string.Equals(old, rename.FullPath, StringComparison.OrdinalIgnoreCase)) return false;
        if (lister.TryGetEntry(old) is not null) return true;
        for (var j = index + 1; j < changes.Count; j++)
        {
            var later = changes[j];
            if (later.Kind is FolderChangeKind.Created or FolderChangeKind.Renamed
                && string.Equals(later.FullPath, old, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>フォルダモードでは直下の子だけを受け付ける（監視の取りこぼし対策）。</summary>
    private bool IsAcceptable(FileEntry entry) => Mode != ItemSourceKind.Folder || IsDirectChild(entry.FullPath);

    private async Task RescanAsync(int gen)
    {
        var src = _source;
        if (src is null) return;
        if (ErrorMessage is not null)
        {
            // エラー表示中は差分ではなく読み直す
            if (src is FolderItemSource fs) _ = LoadSourceAsync(CreateFolderSource(fs.FolderPath), null);
            else if (src is TagItemSource ts)
                _ = LoadSourceAsync(new TagItemSource(ts.TagId, _services.TagStore, _services.DirectoryLister), null);
            return;
        }

        var ct = _loadCts?.Token ?? CancellationToken.None;
        var tagSeqAtStart = _tagChangeSeq;
        ItemListing listing;
        try
        {
            listing = await Task.Run(() => src.LoadAsync(ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (DirectoryNotFoundException) when (src.Kind == ItemSourceKind.Folder)
        {
            if (gen == _generation) HandleFolderMissing();
            return;
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            ErrorMessage = DescribeLoadError(ex, src);
            UpdateCounts();
            return;
        }
        if (gen != _generation || _disposed) return;

        var before = _byPath.Values.Select(i => i.Entry).ToList();
        var diff = ListingDiff.Compute(before, listing.Entries);

        if (diff.Added.Count + diff.RemovedPaths.Count > DiffResetThreshold)
        {
            var all = BuildItems(_context, listing);
            _byPath.Clear();
            foreach (var item in all) _byPath[item.FullPath] = item;
            RebuildVisible();
            return;
        }

        foreach (var p in diff.RemovedPaths) Remove(p);
        foreach (var e in diff.Updated) Upsert(e, null);
        foreach (var e in diff.Added) Upsert(e, listing.TagIds.GetValueOrDefault(e.FullPath) ?? []);

        // タグ・欠落状態の変化（コレクションモードの再読み込みで主に使う）
        foreach (var item in _byPath.Values)
        {
            var tags = listing.TagIds.GetValueOrDefault(item.FullPath) ?? [];
            // 読み込みの間に付け外ししたタグは、読み込み開始時の古い値で上書きしない（OnTagsChanged が最新を反映する）
            var changedDuringLoad = _tagChangedAt.TryGetValue(item.FullPath, out var seq) && seq > tagSeqAtStart;
            if (!changedDuringLoad && !tags.SequenceEqual(item.TagIds))
            {
                item.SetTagIds(tags);
                AfterTagsChanged(item);
            }
            var missing = listing.MissingPaths?.Contains(item.FullPath) ?? false;
            if (missing != item.IsMissing)
            {
                // 種類名が「見つかりません」に変わる（並べ替えのキー）
                item.IsMissing = missing;
                _orderVersion++;
            }
        }
        UpdateCounts();
        UpdateSelectionText();
    }

    private async void HandleFolderMissing()
    {
        var path = _currentPath;
        if (path is null) return;
        var gen = _generation;
        var src = _source;
        // 祖先の確認はネットワークでは長く止まりうるので UI スレッドでしない
        var (ancestor, unreachable) = await Task.Run(() => FindExistingAncestor(path));
        if (gen != _generation || _disposed || !ReferenceEquals(src, _source)) return;
        if (ancestor is null)
        {
            // 届かない場所（NAS の停止・ドライブの取り外し）は移動せずに知らせる。ウィンドウに戻ったときに読み直す
            ErrorMessage = unreachable
                ? $"この場所に接続できません（ネットワークやドライブを確認してください）。\n{path}"
                : $"フォルダーが見つかりません。\n{path}";
            _source?.Dispose();
            UpdateWatchStatus(forceStopped: true);
            return;
        }
        ShowToast($"フォルダーが見つからないため、{PathUtil.GetDisplayName(ancestor)} に移動しました", isError: true);
        // 開いていたフォルダが消えた後の退避なので、ロック中のタブでもこのタブで移る
        _ = NavigateCore(ancestor, null, addToHistory: true, redirectable: false);
    }

    /// <summary>存在する最も近い祖先。ボリューム（共有）のルートに届かなければ (null, true)。</summary>
    private static (string? Ancestor, bool Unreachable) FindExistingAncestor(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return (null, true);
        }
        catch (Exception)
        {
            return (null, true);
        }
        for (var p = Path.GetDirectoryName(path); p is not null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (Directory.Exists(p)) return (p, false);
            }
            catch (Exception)
            {
                // 次の祖先へ
            }
        }
        return (null, false);
    }

    // ---- タグ・設定の変化 ----

    private void OnTagsChanged(object? sender, TagCatalogChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.DefinitionsChanged)
        {
            foreach (var item in _byPath.Values) item.RefreshTagDisplay();
            // タグのタブはタグ名が見出し・場所の欄に出るので、名前の変更を反映する
            if (_source is TagItemSource tagSource && _services.Tags.Find(tagSource.TagId) is not null)
            {
                Title = tagSource.Title;
                Description = tagSource.Description;
            }
        }

        if (e.ReloadAll)
        {
            ReloadAllTags(e.DefinitionsChanged);
            return;
        }

        var affected = e.AffectedPaths.Select(p => _byPath.GetValueOrDefault(p)).OfType<FileItemViewModel>().Distinct().ToList();
        if (affected.Count > 0)
        {
            var seq = ++_tagChangeSeq;
            foreach (var item in affected) _tagChangedAt[item.FullPath] = seq;
            var gen = _generation;
            var store = _services.TagStore;
            var paths = affected.Select(i => i.FullPath).ToList();
            _ = Task.Run(() => paths.Select(p =>
            {
                try
                {
                    return store.GetTagIds(p);
                }
                catch (Exception)
                {
                    return (IReadOnlyList<long>)[];
                }
            }).ToList()).ContinueWith(t =>
            {
                if (t.IsFaulted || gen != _generation || _disposed) return;
                for (var i = 0; i < affected.Count; i++)
                {
                    affected[i].SetTagIds(t.Result[i]);
                    AfterTagsChanged(affected[i]);
                }
                UpdateCounts();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        else if (e.DefinitionsChanged && (_comparer.Column == SortColumn.Tags || _itemsOrder.Column == SortColumn.Tags || _tagFilter.Count > 0))
        {
            RebuildVisible();
        }
    }

    /// <summary>
    /// 他のプロセスがタグを書き換えた（DESIGN 4.13）。どのパスが変わったか分からないので、表示中の全項目のタグを読み直す。
    /// 項目はその場で書き換えるので、選択とスクロールは保たれる。
    /// </summary>
    private void ReloadAllTags(bool definitionsChanged)
    {
        // タグのタブは TagItemSource が ITagStore.TagsChanged で自分で読み直す（ここで二重に読まない）
        if (_source is not FolderItemSource folder) return;
        if (IsLoading)
        {
            // 読み込み中の一覧は変更前のタグを持っているかもしれない。読み込み後に読み直す
            _rescanAfterLoad = true;
            return;
        }
        var seq = ++_tagChangeSeq;
        foreach (var path in _byPath.Keys) _tagChangedAt[path] = seq;
        var gen = _generation;
        var store = _services.TagStore;
        var folderPath = folder.FolderPath;
        _ = Task.Run(() => store.GetTagIdsInFolder(folderPath)).ContinueWith(t =>
        {
            if (gen != _generation || _disposed) return;
            if (t.IsFaulted)
            {
                AppLog.Error($"タグの再読み込みに失敗: {folderPath}", t.Exception!.GetBaseException());
                return;
            }
            var map = t.Result;
            var reposition = _itemsOrder.Column == SortColumn.Tags || _tagFilter.Count > 0;
            foreach (var item in _byPath.Values.ToList())
            {
                var tags = map.GetValueOrDefault(item.FullPath) ?? [];
                if (tags.SequenceEqual(item.TagIds)) continue;
                item.SetTagIds(tags);
                AfterTagsChanged(item);
            }
            // 定義（並び順・名前）が変わったときだけ全体を並べ直す。付与だけなら変わった項目の位置だけ直す（選択・フォーカスを崩さない）
            if (definitionsChanged && reposition) RebuildVisible();
            UpdateCounts();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>行のタグを変えた後。タグの列で並んでいる・タグで絞り込んでいれば位置を直す（並べている途中の結果も古くなる）。</summary>
    private void AfterTagsChanged(FileItemViewModel item)
    {
        _orderVersion++;
        if (_itemsOrder.Column == SortColumn.Tags || _tagFilter.Count > 0) Reposition(item);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        var s = _services.Settings;
        if (s.ShowFileExtensions != _context.ShowExtensions)
        {
            _context.ShowExtensions = s.ShowFileExtensions;
            foreach (var item in _byPath.Values) item.RefreshDisplayName();
        }
        if (s.ShowHiddenFiles != _showHidden)
        {
            _showHidden = s.ShowHiddenFiles;
            RebuildVisible();
        }
    }

    // ---- ステータスバー ----

    private void UpdateCounts()
    {
        if (ErrorMessage is not null)
        {
            ItemCountText = string.Empty;
            return;
        }
        var total = _byPath.Count;
        var visible = Items.Count;
        ItemCountText = visible == total
            ? $"{visible:N0} 個の項目"
            : $"{visible:N0} 個の項目（全 {total:N0} 個）";
    }

    private void UpdateSelectionText()
    {
        // 前の選択のフォルダの数え上げは取り消す
        _selectionSizeCts?.Cancel();
        _selectionSizeCts = null;
        var n = _selectedItems.Count;
        if (n == 0)
        {
            _selectionSizeKey = null;
            SelectionText = string.Empty;
            return;
        }
        long size = 0;
        var anyFile = false;
        var folders = new List<string>();
        foreach (var i in _selectedItems)
        {
            if (i.IsMissing) continue;
            if (i.IsDirectory)
            {
                folders.Add(i.FullPath);
                continue;
            }
            anyFile = true;
            size += i.Size;
        }
        if (folders.Count == 0 || _disposed)
        {
            _selectionSizeKey = null;
            SelectionText = FormatSelection(n, anyFile ? size : null, computing: false);
            return;
        }
        // フォルダを含むときは中身まで数えた合計（プレビューと数え上げ・キャッシュを共有。DESIGN 4.3）。
        // 同じ選択の数え直し（並べ替え・自動更新）では、終わるまで前の合計を出したままにする（「計算中…」でちらつかせない）
        var key = $"{n}|{size}|{string.Join("|", folders)}";
        var quiet = key == _selectionSizeKey && _selectionSizeDone;
        _selectionSizeKey = key;
        _selectionSizeDone = false;
        if (!quiet) SelectionText = FormatSelection(n, size, computing: true);
        var cts = new CancellationTokenSource();
        _selectionSizeCts = cts;
        _ = ComputeSelectionSizeAsync(n, size, folders, quiet, cts.Token);
    }

    /// <summary>キャプチャ用: 選択の合計を途中経過のまま止める（数え上げは進めるが、終わっても表示を確定しない）。</summary>
    internal bool HoldSelectionSizeForCapture
    {
        get => _holdSelectionSize;
        set
        {
            _holdSelectionSize = value;
            _selectionSizeKey = null;
        }
    }

    private bool _holdSelectionSize;

    /// <summary>選択を素早く移している間は数え始めない（プレビューと同じくらい待つ）。</summary>
    private static readonly TimeSpan SelectionSizeDelay = TimeSpan.FromMilliseconds(120);

    private async Task ComputeSelectionSizeAsync(int count, long fileBytes, IReadOnlyList<string> folders, bool quiet, CancellationToken ct)
    {
        var finished = false;
        try
        {
            await Task.Delay(SelectionSizeDelay, ct);
            var total = fileBytes;
            foreach (var folder in folders)
            {
                var before = total;
                // 途中経過は届いた順に出す（数え終わった後に遅れて届いたものでは上書きしない）
                var progress = new Progress<FolderSizeResult>(p =>
                {
                    if (!finished && !quiet && !ct.IsCancellationRequested) SelectionText = FormatSelection(count, before + p.Bytes, computing: true);
                });
                var result = await _services.FolderSizes.GetAsync(folder, progress, ct);
                total += result.Bytes;
                if (!quiet && !ct.IsCancellationRequested) SelectionText = FormatSelection(count, total, computing: true);
            }
            finished = true;
            if (ct.IsCancellationRequested || HoldSelectionSizeForCapture) return;
            SelectionText = FormatSelection(count, total, computing: false);
            _selectionSizeDone = true;
        }
        catch (OperationCanceledException)
        {
            finished = true;
            // ファイル操作のために数え上げを止めた（選択はそのまま）: 件数だけにする
            if (!ct.IsCancellationRequested) SelectionText = FormatSelection(count, null, computing: false);
        }
    }

    /// <summary>
    /// ステータスバーの選択の表示（DESIGN 4.3）: "3 個を選択  1.2 GB"。bytes が null なら件数だけ（フォルダだけを選び、数えられなかったとき）。
    /// computing はフォルダの中身を数えている途中（"計算中… 1.2 GB"。まだ 0 なら "計算中…"）。
    /// </summary>
    internal static string FormatSelection(int count, long? bytes, bool computing)
    {
        var head = $"{count:N0} 個を選択";
        if (computing) return bytes is > 0 ? $"{head}  計算中… {SizeFormatter.FormatShort(bytes.Value)}" : $"{head}  計算中…";
        return bytes is { } b ? $"{head}  {SizeFormatter.FormatShort(b)}" : head;
    }

    private void UpdateWatchStatus(bool forceStopped = false)
    {
        var mode = forceStopped ? FolderWatchMode.Stopped : _source?.WatchMode;
        WatchStatusText = mode switch
        {
            null => string.Empty,
            FolderWatchMode.Watching => "自動更新",
            FolderWatchMode.Polling => "ポーリング",
            FolderWatchMode.NotStarted => string.Empty,
            _ => "監視停止",
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _generation++;
        _selectionSizeCts?.Cancel();
        _selectionSizeCts = null;
        _services.SettingsChanged -= OnSettingsChanged;
        _services.Tags.Changed -= OnTagsChanged;
        _services.TaggedPathsRemoved -= OnTaggedPathsRemoved;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        if (_source is not null)
        {
            _source.Changed -= OnSourceChanged;
            _source.WatchModeChanged -= OnWatchModeChanged;
            _source.Dispose();
            _source = null;
        }
        _batchQueue.Clear();
    }
}
