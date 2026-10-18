using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;
using FileDock.Core.Settings;
using FileDock.Core.Text;
using FileDock.Shell;

namespace FileDock.App.Workspace;

/// <summary>
/// フォルダ・タグのタブ（DockItem 1 つ = FolderView 1 つ）の開閉・切替の窓口。
/// FolderView・パネル・メニューはこれを通してタブを操作する（ドッキングの木を直接触らない）。
/// UI スレッドから呼ぶ。
/// </summary>
public interface ITabManager
{
    /// <summary>最後にアクティブだったフォルダのタブ（パネルにフォーカスがあっても保持）。タブが無ければ null。</summary>
    FolderView? ActiveFolderView { get; }

    /// <summary>開いているすべてのタブ（フローティングを含む。開いた順）。</summary>
    IReadOnlyList<FolderView> AllFolderViews { get; }

    /// <summary>
    /// フォルダのタブを開く（置き場所は DESIGN 4.1: アクティブなフォルダのグループの、アクティブなタブの右隣）。
    /// selectItem はそのフォルダ内の項目のフルパス（開いた後に選択）。
    /// </summary>
    FolderView OpenFolderTab(string path, bool activate = true, string? selectItem = null);

    /// <summary>
    /// 外から渡されたフォルダ・パネルのクリックで新しいタブになるとき（DESIGN 4.10）。設定 ReuseOpenFolderTab がオンで、
    /// 同じフォルダのタブ（フローティングを含む）があれば、新しく作らずにそれをアクティブにして selectItem を選ぶ。無ければ OpenFolderTab。
    /// </summary>
    FolderView OpenOrReuseFolderTab(string path, bool activate = true, string? selectItem = null);

    /// <summary>フォルダ以外の供給元（タグ結果など）のタブを開く。</summary>
    FolderView OpenSourceTab(IItemSource source, bool activate = true);

    /// <summary>タグのタブを開く。同じタグのタブが既にあればそれをアクティブにする。</summary>
    FolderView OpenTagTab(long tagId, bool activate = true);

    void CloseTab(FolderView view);

    /// <summary>ユーザー操作で閉じる（Ctrl+W・メニュー）。ロック中のタブは閉じずにトーストで知らせ、false を返す。</summary>
    bool RequestCloseTab(FolderView view);

    /// <summary>タブのロック（DESIGN 4.1）。閉じられず、別のフォルダへ移るときは右隣の新しいタブで開く。</summary>
    bool IsTabLocked(FolderView view);

    void SetTabLocked(FolderView view, bool locked);

    void ActivateTab(FolderView view);

    /// <summary>タブのドッキング上のアイテム（閉じていれば null）。</summary>
    DockItem? GetItem(FolderView view);

    /// <summary>
    /// タブを新しいグループへ移して分割する。sideBySide=true は右に分割、false は下に分割。
    /// 同じグループにタブが 1 つしか無いときは何もしない（false）。
    /// </summary>
    bool MoveToNewGroup(FolderView view, bool sideBySide);

    /// <summary>タブを新しいフローティングウィンドウへ切り離す。</summary>
    bool FloatTab(FolderView view);

    /// <summary>タブ名・ツールチップを計算し直す（TabTitleBuilder で全タブを一括）。</summary>
    void RefreshTitles();

    /// <summary>Ctrl+Tab / Ctrl+Shift+Tab: 同じグループ内の次 / 前のタブ。</summary>
    void SelectAdjacentTab(FolderView from, bool forward);

    /// <summary>Ctrl+Shift+T: 直近に閉じたタブを開き直す（最大 20 件）。開けたら true。</summary>
    bool ReopenClosedTab();

    event EventHandler<FolderView>? TabOpened;
    event EventHandler<FolderView>? TabClosed;
    event EventHandler? ActiveFolderViewChanged;
}

/// <summary>閉じたタブ・セッションの 1 件（フォルダならパス、タグなら ID）。</summary>
public sealed record TabState(string Kind, string? Path, long? TagId, SortColumn SortColumn = SortColumn.Name, bool SortDescending = false, ViewMode? ViewMode = null, bool Locked = false)
{
    public const string FolderKind = DockItemData.FolderKind;
    public const string TagKind = DockItemData.TagKind;
}

public sealed partial class TabManager : ITabManager
{
    private const int ClosedStackLimit = 20;

    internal const string LockedCloseMessage = "ロック中のタブは閉じられません";

    /// <summary>フォルダのグループが無いときにルートの右へ作るグループの幅（パネルの列の残り）。</summary>
    private const double NewDocumentGroupRatio = 0.78;

    private readonly DockManager _dock;
    private readonly AppServices _services;
    private readonly List<FolderView> _views = [];
    private readonly Dictionary<FolderView, DockItem> _items = new();
    private readonly LinkedList<TabState> _closed = new();
    private FolderView? _active;
    private DockGroup? _lastDocumentGroup;
    private bool _titlesQueued;

    // 背面で続けて開いたタブを、開いた順に並べるための目印（アクティブが変わったら捨てる）
    private DockItem? _lastBackgroundInsert;

    internal TabManager(DockManager dock, AppServices services)
    {
        _dock = dock;
        _services = services;
        _dock.ItemActivated += OnItemActivated;
        _dock.LayoutChanged += (_, _) => QueueRefreshTitles();
        _services.SettingsChanged += (_, _) => RefreshTitles();
        _services.Tags.Changed += OnTagsChanged;
        // タグのタブのアイコン（色の丸の縁取り）はテーマの色で作るので、テーマが変わったら作り直す
        _services.Theme.Changed += (_, _) =>
        {
            foreach (var view in _views.Where(v => v.ViewModel.Source is TagItemSource).ToList()) UpdateIcon(view);
        };
        _dock.CloseBlocked += (_, item) =>
        {
            if (item.Content is FolderView view) view.ShowToast(LockedCloseMessage);
        };
    }

    public FolderView? ActiveFolderView
    {
        get
        {
            if (_active is not null && _items.ContainsKey(_active)) return _active;
            // アクティブだったタブが閉じられた: 表示中のタブで代用（裏に隠れたタブ・最後に開いたタブを選ばない）
            if (_dock.ActiveItem?.Content is FolderView a && _items.ContainsKey(a)) return a;
            if (_lastDocumentGroup is { } last && _dock.LayoutOf(last) is not null
                && last.ActiveItem?.Content is FolderView v && _items.ContainsKey(v)) return v;
            foreach (var group in _dock.Layouts.SelectMany(l => l.Groups))
            {
                if (group.ActiveItem?.Content is FolderView shown && _items.ContainsKey(shown)) return shown;
            }
            return _views.LastOrDefault();
        }
    }

    public IReadOnlyList<FolderView> AllFolderViews => _views;

    public event EventHandler<FolderView>? TabOpened;
    public event EventHandler<FolderView>? TabClosed;
    public event EventHandler? ActiveFolderViewChanged;

    /// <summary>タブ名の再計算が済んだ（タイトルバーの更新用）。</summary>
    public event EventHandler? TitlesRefreshed;

    public FolderView OpenFolderTab(string path, bool activate = true, string? selectItem = null)
    {
        var view = CreateTab(activate, null, DockItemKind.Folder);
        _ = view.ViewModel.NavigateTo(path, selectItem);
        return view;
    }

    /// <summary>
    /// クリップボードのパスを新しいタブで開く（タブ帯の上での Ctrl+V・Ctrl+Shift+V。DESIGN 4.5）。group を渡したらそのグループに置く。
    /// ファイルならその親フォルダーを開いて選ぶ。パスとして読めなければトーストで知らせて false。
    /// </summary>
    public bool OpenClipboardPathInNewTab(DockGroup? group)
    {
        var text = _services.Clipboard.GetText();
        if (!FileDock.Core.Paths.PathInput.TryParse(text, out var target, _services.ResolveShellPath))
        {
            ActiveFolderView?.ShowToast(string.IsNullOrWhiteSpace(text) ? "クリップボードにテキストがありません" : "クリップボードの内容をパスとして解釈できませんでした", isError: true);
            return false;
        }
        if (group is not null && _dock.LayoutOf(group) is not null) _dock.SetActiveGroup(group, fromFocus: false);
        var view = OpenFolderTab(target.FolderPath, activate: true, target.ItemToSelect);
        var requested = FileDock.Core.Paths.PathInput.Normalize(text, _services.ResolveShellPath);
        if (requested is not null && target.ItemToSelect is null && !FileDock.Core.Paths.PathUtil.PathEquals(requested, target.FolderPath))
            view.ShowToast($"見つからないため、{FileDock.Core.Paths.PathUtil.GetDisplayName(target.FolderPath)} を開きました", isError: true);
        return true;
    }

    public FolderView OpenOrReuseFolderTab(string path, bool activate = true, string? selectItem = null)
    {
        if (!_services.Settings.ReuseOpenFolderTab || FindFolderTab(path) is not { } existing) return OpenFolderTab(path, activate, selectItem);
        if (activate)
        {
            ActivateTab(existing);
            if (selectItem is not null) existing.ViewModel.SelectWhenAvailable([selectItem]);
        }
        return existing;
    }

    /// <summary>path を表示しているフォルダのタブ（アクティブなタブを優先、無ければ木の順で最初）。</summary>
    internal FolderView? FindFolderTab(string path) =>
        FolderTabMatch.Find(
            DocumentItems.Select(i => i.Content).OfType<FolderView>().Where(v => v.ViewModel.Mode == ItemSourceKind.Folder),
            v => v.ViewModel.CurrentPath, path, ActiveFolderView);

    public FolderView OpenSourceTab(IItemSource source, bool activate = true)
    {
        var view = CreateTab(activate, null, source is TagItemSource ? DockItemKind.Tag : DockItemKind.Folder);
        _ = view.ViewModel.ShowSource(source);
        // アクティブ化の通知は Source が決まる前に出ているので、パネルの表示（開いているタグ）のために出し直す
        if (activate) ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
        return view;
    }

    public FolderView OpenTagTab(long tagId, bool activate = true)
    {
        var existing = _views.FirstOrDefault(v => v.ViewModel.Source is TagItemSource t && t.TagId == tagId);
        if (existing is not null)
        {
            if (activate) ActivateTab(existing);
            return existing;
        }
        return OpenSourceTab(CreateTagSource(tagId), activate);
    }

    public TagItemSource CreateTagSource(long tagId) => new(tagId, _services.TagStore, _services.DirectoryLister);

    private FolderView CreateTab(bool activate, string? tabId, DockItemKind kind)
    {
        var view = CreateDetachedView(tabId);
        var item = new DockItem(view.TabId, kind, view);
        Register(view, item);
        Place(item, activate);
        if (activate)
        {
            SetActive(view);
            FocusListLater(view);
        }
        else
        {
            _lastBackgroundInsert = item;
        }
        return view;
    }

    /// <summary>レイアウトに入れる前の FolderView を作る（復元時は保存した Id を引き継ぐ）。</summary>
    internal FolderView CreateDetachedView(string? tabId) => new(_services, this, tabId);

    /// <summary>新しいタブの置き場所（DESIGN 4.1）。</summary>
    private void Place(DockItem item, bool activate)
    {
        var group = TargetGroup();
        if (group is null)
        {
            _dock.AddItemAtRoot(_dock.MainLayout, item, DockSide.Right, NewDocumentGroupRatio, activate);
            return;
        }
        var anchor = _lastBackgroundInsert is { } last && ReferenceEquals(last.Group, group) ? last : group.ActiveItem;
        var index = anchor is not null && ReferenceEquals(anchor.Group, group) ? group.Items.ToList().IndexOf(anchor) + 1 : -1;
        _dock.AddItem(group, item, index, activate);
    }

    /// <summary>
    /// アクティブなグループがフォルダ・タグのタブを含んでいればそこ、無ければ最後にアクティブだったフォルダ・タグのグループ。
    /// それも無ければメインのフォルダのグループ（既定レイアウトの空のグループを含む）。どれも無ければ null（ルートの右に作る）。
    /// </summary>
    private DockGroup? TargetGroup()
    {
        static bool HasDocuments(DockGroup g) => g.Items.Any(i => i.IsDocument);
        if (_dock.ActiveGroup is { } active && HasDocuments(active)) return active;
        if (_lastDocumentGroup is { } last && _dock.LayoutOf(last) is not null && (HasDocuments(last) || last.Items.Count == 0)) return last;
        var main = _dock.MainLayout;
        return main.Groups.FirstOrDefault(HasDocuments) ?? main.Groups.FirstOrDefault(g => g.Items.Count == 0);
    }

    /// <summary>FolderView とアイテムを結びつけ、イベントを配線する。</summary>
    private void Register(FolderView view, DockItem item)
    {
        _views.Add(view);
        _items[view] = item;
        if (_hookedViews.Add(view))
        {
            view.ViewModel.PropertyChanged += (_, e) => OnViewModelPropertyChanged(view, e);
            view.ViewModel.Navigating += (_, e) => OnViewNavigating(view, e);
        }
        TabOpened?.Invoke(this, view);
        UpdateIcon(view);
        QueueRefreshTitles();
    }

    private readonly HashSet<FolderView> _hookedViews = [];

    private void OnViewModelPropertyChanged(FolderView view, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FolderViewModel.Title) or nameof(FolderViewModel.Description) or nameof(FolderViewModel.CurrentPath))
        {
            QueueRefreshTitles();
            if (e.PropertyName is nameof(FolderViewModel.CurrentPath) or nameof(FolderViewModel.Title)) UpdateIcon(view);
        }
    }

    public void CloseTab(FolderView view)
    {
        if (!_items.TryGetValue(view, out var item)) return;
        var group = item.Group;
        var layout = _dock.LayoutOf(item);
        var wasActive = ReferenceEquals(_active, view);
        var hadFocus = view.IsKeyboardFocusWithin;
        // グループごと消える（最後のタブ）ときの代わり: 分割の隣のグループ
        var neighbour = group is { Items.Count: 1 } ? DockOperations.NeighbourGroup(group) : null;
        _dock.RemoveItem(item);
        Cleanup(view);
        if (!wasActive && !hadFocus) return;
        // 同じグループの次のタブを表示・アクティブにする。グループが消えたら隣のグループ、同じウィンドウの他のグループ、メインの順
        DockItem? next = null;
        if (group is not null && _dock.LayoutOf(group) is not null) next = group.ActiveItem;
        if (next is null && neighbour is not null && _dock.LayoutOf(neighbour) is not null) next = neighbour.ActiveItem;
        if (next is null && layout is not null && _dock.Layouts.Contains(layout)) next = ShownItemIn(layout);
        next ??= ShownItemIn(_dock.MainLayout);
        if (next is not null) _dock.Activate(next, focus: hadFocus);
    }

    public bool RequestCloseTab(FolderView view)
    {
        if (!_items.TryGetValue(view, out var item)) return false;
        if (item.IsLocked)
        {
            view.ShowToast(LockedCloseMessage);
            return false;
        }
        CloseTab(view);
        return true;
    }

    public bool IsTabLocked(FolderView view) => _items.TryGetValue(view, out var item) && item.IsLocked;

    public void SetTabLocked(FolderView view, bool locked)
    {
        if (_items.TryGetValue(view, out var item)) item.IsLocked = locked;
    }

    /// <summary>
    /// ロック中のタブが別のフォルダへ移ろうとした: このタブは動かさず、右隣の新しいタブで開いてアクティブにする（Tablacus と同じ）。
    /// 設定 ReuseOpenFolderTab がオンで移り先のフォルダのタブが開いていれば、新しく作らずにそれを使う（DESIGN 4.10）。
    /// </summary>
    private void OnViewNavigating(FolderView view, NavigatingEventArgs e)
    {
        if (!_items.TryGetValue(view, out var item) || !item.IsLocked) return;
        e.Cancel = true;
        if (_services.Settings.ReuseOpenFolderTab && FindFolderTab(e.Path) is not null)
        {
            OpenOrReuseFolderTab(e.Path, activate: true, e.SelectItem);
            return;
        }
        var copy = CreateDetachedView(null);
        var copyItem = new DockItem(copy.TabId, DockItemKind.Folder, copy);
        Register(copy, copyItem);
        if (item.Group is { } group) _dock.AddItem(group, copyItem, group.Items.ToList().IndexOf(item) + 1);
        else Place(copyItem, activate: true);
        SetActive(copy);
        FocusListLater(copy);
        _ = copy.ViewModel.NavigateTo(e.Path, e.SelectItem);
    }

    /// <summary>レイアウトの中で表示されているタブ（フォルダ・タグのグループを優先）。</summary>
    private static DockItem? ShownItemIn(DockLayout layout) =>
        layout.Groups.FirstOrDefault(g => g.ActiveItem is { IsDocument: true })?.ActiveItem
        ?? layout.Groups.FirstOrDefault(g => g.ActiveItem is not null)?.ActiveItem;

    public void ActivateTab(FolderView view)
    {
        if (!_items.TryGetValue(view, out var item)) return;
        _dock.Activate(item, focus: true);
        SetActive(view);
        // タブのあるウィンドウを前面に出す（メイン・フローティングとも。キャプチャの見えないウィンドウはアクティブにしない）
        if (_dock.WindowOf(item) is { IsActive: false, ShowActivated: true } w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }
    }

    public DockItem? GetItem(FolderView view) => _items.GetValueOrDefault(view);

    public bool MoveToNewGroup(FolderView view, bool sideBySide)
    {
        if (!_items.TryGetValue(view, out var item)) return false;
        if (!_dock.SplitItem(item, sideBySide ? DockSide.Right : DockSide.Bottom)) return false;
        SetActive(view);
        return true;
    }

    public bool FloatTab(FolderView view)
    {
        if (!_items.TryGetValue(view, out var item)) return false;
        return _dock.Float(item) is not null;
    }

    public void SelectAdjacentTab(FolderView from, bool forward)
    {
        if (_items.TryGetValue(from, out var item)) SelectAdjacentTab(item, forward);
    }

    /// <summary>Ctrl+Tab: item（パネルを含む）と同じグループの次 / 前のタブ。フォーカスは OnItemActivated が移す（スクロールは変えない）。</summary>
    internal void SelectAdjacentTab(DockItem item, bool forward)
    {
        if (item.Group is not { } group) return;
        var items = group.Items;
        if (items.Count < 2) return;
        var index = items.ToList().IndexOf(item);
        var next = items[(index + (forward ? 1 : -1) + items.Count) % items.Count];
        _dock.Activate(next, focus: true);
    }

    /// <summary>キー操作の起点になるタブ: アクティブなグループのアクティブなタブ（パネルを含む）、無ければアクティブなフォルダのタブ。</summary>
    internal DockItem? KeyboardOriginItem =>
        _dock.ActiveItem ?? (ActiveFolderView is { } v ? GetItem(v) : null);

    public bool ReopenClosedTab()
    {
        while (_closed.First is { } node)
        {
            _closed.RemoveFirst();
            var view = OpenState(node.Value, activate: true);
            if (view is not null) return true;
        }
        return false;
    }

    /// <summary>保存した状態からタブを開く（タグが削除済みなら null）。</summary>
    internal FolderView? OpenState(TabState state, bool activate)
    {
        if (state.Kind == TabState.TagKind)
        {
            if (state.TagId is not { } id || _services.TagStore.FindTag(id) is null) return null;
            if (_views.FirstOrDefault(v => v.ViewModel.Source is TagItemSource t && t.TagId == id) is { } existing)
            {
                if (activate) ActivateTab(existing);
                return existing;
            }
            var tagView = CreateTab(activate, null, DockItemKind.Tag);
            tagView.ViewModel.SetSort(state.SortColumn, state.SortDescending);
            tagView.RestoreTabViewMode(state.ViewMode);
            _ = tagView.ViewModel.ShowSource(CreateTagSource(id));
            SetTabLocked(tagView, state.Locked);
            return tagView;
        }
        if (string.IsNullOrEmpty(state.Path)) return null;
        var view = CreateTab(activate, null, DockItemKind.Folder);
        view.ViewModel.SetSort(state.SortColumn, state.SortDescending);
        _ = view.ViewModel.NavigateTo(SessionPaths.NearestExistingFolder(state.Path));
        SetTabLocked(view, state.Locked);
        return view;
    }

    /// <summary>
    /// workspace.json の 1 件からタブを作る（木にはまだ入れない。呼び出し側が組み立てた木に置く）。
    /// 消えたタグ・解釈できない状態なら null。フォルダは存在する最も近い祖先を開く。
    /// </summary>
    internal DockItem? CreateRestoredItem(DockItemData data)
    {
        if (data.Kind == DockItemData.TagKind)
        {
            if (data.TagId is not { } id || _services.TagStore.FindTag(id) is null) return null;
            if (_views.Any(v => v.ViewModel.Source is TagItemSource t && t.TagId == id)) return null;
            var tagView = CreateDetachedView(data.Id);
            var tagItem = new DockItem(tagView.TabId, DockItemKind.Tag, tagView);
            Register(tagView, tagItem);
            tagView.ViewModel.SetSort(data.SortColumn, data.SortDescending);
            tagView.RestoreTabViewMode(data.ViewMode);
            _ = tagView.ViewModel.ShowSource(CreateTagSource(id));
            tagItem.IsLocked = data.Locked == true;
            return tagItem;
        }
        if (data.Kind != DockItemData.FolderKind || string.IsNullOrEmpty(data.Path)) return null;
        var view = CreateDetachedView(data.Id);
        var item = new DockItem(view.TabId, DockItemKind.Folder, view);
        Register(view, item);
        view.ViewModel.SetSort(data.SortColumn, data.SortDescending);
        _ = view.ViewModel.NavigateTo(SessionPaths.NearestExistingFolder(data.Path));
        item.IsLocked = data.Locked == true;
        return item;
    }

    /// <summary>木に置かれなかったタブ（復元の失敗など）を破棄する。閉じたタブの記録には残さない。</summary>
    internal void DiscardUnplaced()
    {
        foreach (var view in _views.Where(v => _items[v].Group is null).ToList()) Cleanup(view, remember: false);
    }

    /// <summary>タブの現在の状態（セッション保存・閉じたタブの記録用）。</summary>
    internal static TabState? CaptureState(FolderView view)
    {
        var vm = view.ViewModel;
        if (vm.Source is TagItemSource tag) return new TabState(TabState.TagKind, null, tag.TagId, vm.SortColumn, vm.SortDescending, view.TabViewModeForSave);
        var path = vm.CurrentPath;
        return path is null ? null : new TabState(TabState.FolderKind, path, null, vm.SortColumn, vm.SortDescending);
    }

    /// <summary>workspace.json に書くタブの状態。</summary>
    internal DockItemData? CaptureData(DockItem item)
    {
        if (item.Content is not FolderView view || CaptureState(view) is not { } s) return null;
        return new DockItemData
        {
            Id = item.Id,
            Kind = s.Kind,
            Path = s.Path,
            TagId = s.TagId,
            SortColumn = s.SortColumn,
            SortDescending = s.SortDescending,
            ViewMode = view.TabViewModeForSave,
            Locked = item.IsLocked ? true : null,
        };
    }

    // ---- フォーカス・アクティブ ----

    /// <summary>
    /// レイアウトの更新（表示）が済んでから、一覧にフォーカスが無ければ移す。
    /// タブの切替・移動なのでスクロール位置は変えない（DESIGN 4.1）。
    /// </summary>
    private static void FocusListLater(FolderView view)
    {
        view.Dispatcher.InvokeAsync(() =>
        {
            // 待っている間に別のタブ・グループへ移っていたら取り返さない（フォーカスが元のペインに戻る違和感の元）
            if (view.IsVisible && !view.IsKeyboardFocusWithin && ReferenceEquals(view.Tabs.ActiveFolderView, view)) view.FocusListKeepScroll();
        }, DispatcherPriority.Loaded);
    }

    private void OnItemActivated(object? sender, DockItemActivatedEventArgs e)
    {
        if (e.Item.IsDocument) _lastDocumentGroup = e.Item.Group;
        if (e.Item.Content is FolderView view && _items.ContainsKey(view))
        {
            SetActive(view);
            if (e.Focus) FocusListLater(view);
        }
        else if (e.Focus && e.Item.Content is UIElement panel)
        {
            panel.Dispatcher.InvokeAsync(() =>
            {
                if (panel.IsVisible && !panel.IsKeyboardFocusWithin) panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }, DispatcherPriority.Loaded);
        }
    }

    private void SetActive(FolderView view)
    {
        if (_items.TryGetValue(view, out var item) && item.Group is { } g) _lastDocumentGroup = g;
        if (ReferenceEquals(_active, view)) return;
        _active = view;
        _lastBackgroundInsert = null;
        ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- タブ名 ----

    private void QueueRefreshTitles()
    {
        if (_titlesQueued) return;
        _titlesQueued = true;
        _services.Dispatcher.InvokeAsync(() =>
        {
            _titlesQueued = false;
            RefreshTitles();
        }, DispatcherPriority.Background);
    }

    public void RefreshTitles()
    {
        var maxUnits = Math.Clamp(_services.Settings.TabTitleMaxUnits, 4, 200);
        // フォルダのタブだけで同名の区別をする（タグのタブはタグ名）
        var folderViews = _views.Where(v => v.ViewModel.Mode == ItemSourceKind.Folder && v.ViewModel.CurrentPath is not null).ToList();
        IReadOnlyList<string> folderTitles;
        try
        {
            folderTitles = TabTitleBuilder.Build(folderViews.Select(v => v.ViewModel.CurrentPath!).ToList(), maxUnits);
        }
        catch (Exception ex)
        {
            AppLog.Error("タブ名の計算に失敗", ex);
            folderTitles = folderViews.Select(v => v.ViewModel.Title).ToList();
        }
        var titles = new Dictionary<FolderView, string>();
        for (var i = 0; i < folderViews.Count; i++) titles[folderViews[i]] = folderTitles[i];

        foreach (var view in _views)
        {
            if (!_items.TryGetValue(view, out var item)) continue;
            var vm = view.ViewModel;
            string title;
            string tooltip;
            if (titles.TryGetValue(view, out var t))
            {
                title = t;
                tooltip = vm.CurrentPath!;
            }
            else if (vm.Source is TagItemSource tag)
            {
                var name = _services.Tags.Find(tag.TagId)?.Name ?? vm.Title;
                title = TitleAbbreviator.Abbreviate(name, maxUnits);
                tooltip = $"タグ: {name}";
            }
            else
            {
                title = string.IsNullOrEmpty(vm.Title) ? "…" : TitleAbbreviator.Abbreviate(vm.Title, maxUnits);
                tooltip = vm.Description;
            }
            item.Title = title;
            item.ToolTip = tooltip;
        }
        _dock.UpdateFloatingTitles();
        TitlesRefreshed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateIcon(FolderView view)
    {
        if (!_items.TryGetValue(view, out var item)) return;
        var vm = view.ViewModel;
        if (vm.Source is TagItemSource tag)
        {
            var color = _services.Tags.Find(tag.TagId)?.Color ?? Core.Tags.TagColor.None;
            item.Icon = TagIcon(color, ThemeManager.FindBrush(null, TagRingBrushKey));
            return;
        }
        if (vm.CurrentPath is not { } path) return;
        var cached = _services.Icons.TryGetCached(path, true, IconSize.Small);
        if (cached is not null)
        {
            item.Icon = cached;
            return;
        }
        item.Icon ??= _services.Icons.TryGetCached(Environment.GetFolderPath(Environment.SpecialFolder.Windows), true, IconSize.Small);
        _ = LoadIconAsync(view, item, path);
    }

    private async Task LoadIconAsync(FolderView view, DockItem item, string path)
    {
        try
        {
            var icon = await _services.Icons.GetIconAsync(path, true, IconSize.Small);
            if (_items.TryGetValue(view, out var current) && ReferenceEquals(current, item)
                && string.Equals(view.ViewModel.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
                item.Icon = icon;
        }
        catch (Exception ex)
        {
            AppLog.Error("タブのアイコンの取得に失敗", ex);
        }
    }

    internal const string TagRingBrushKey = "TagDotRingBrush";

    private static readonly Dictionary<(Core.Tags.TagColor, Color), ImageSource> TagIcons = new();

    /// <summary>タグのタブのアイコン（色の丸）。ring は縁取りの色（テーマの TagDotRingBrush）。</summary>
    internal static ImageSource TagIcon(Core.Tags.TagColor color, Brush ring)
    {
        var key = (color, ring is SolidColorBrush solid ? solid.Color : Colors.Transparent);
        if (TagIcons.TryGetValue(key, out var icon)) return icon;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(TagPalette.ToBrush(color), new Pen(ring, 1), new EllipseGeometry(new Point(8, 8), 5.5, 5.5)));
        var image = new DrawingImage(group);
        image.Freeze();
        TagIcons[key] = image;
        return image;
    }

    private void OnTagsChanged(object? sender, TagCatalogChangedEventArgs e)
    {
        if (!e.DefinitionsChanged) return;
        // 削除されたタグのタブは閉じる。名前・色の変更はタブ名・アイコンへ反映する
        foreach (var view in _views.ToList())
        {
            if (view.ViewModel.Source is not TagItemSource tag) continue;
            if (_services.Tags.Find(tag.TagId) is null)
            {
                CloseTab(view);
                continue;
            }
            UpdateIcon(view);
        }
        RefreshTitles();
    }

    // ---- 後始末 ----

    private void Cleanup(FolderView view, bool remember = true)
    {
        if (!_items.Remove(view, out var item)) return;
        if (item.Group is not null) _dock.RemoveItem(item);
        _views.Remove(view);
        if (remember && CaptureState(view) is { } state)
        {
            _closed.AddFirst(state with { Locked = item.IsLocked });
            while (_closed.Count > ClosedStackLimit) _closed.RemoveLast();
        }
        _hookedViews.Remove(view);
        if (ReferenceEquals(_lastBackgroundInsert, item)) _lastBackgroundInsert = null;
        if (_lastDocumentGroup is { } last && _dock.LayoutOf(last) is null) _lastDocumentGroup = null;
        view.Dispose();
        if (ReferenceEquals(_active, view))
        {
            _active = null;
            ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
        }
        TabClosed?.Invoke(this, view);
        QueueRefreshTitles();
    }

    /// <summary>終了時。タブを閉じずに中身（監視など）だけ破棄する。</summary>
    public void DisposeAll()
    {
        foreach (var v in _views.ToList()) v.Dispose();
    }

    /// <summary>フォルダ・タグのタブのアイテム（木の中の順。木から外れたものは最後）。</summary>
    internal IReadOnlyList<DockItem> DocumentItems =>
        _dock.AllItems.Where(i => i.IsDocument && i.Content is FolderView v && _items.ContainsKey(v))
            .Concat(_items.Values.Where(i => i.Group is null))
            .ToList();

    /// <summary>フォルダの表示用（タブのメニュー・お気に入り）。</summary>
    internal static string? FolderOf(FolderView view) => view.ViewModel.Mode == ItemSourceKind.Folder ? view.ViewModel.CurrentPath : null;

    internal static bool IsUsableFolder(string? path) => !string.IsNullOrEmpty(path) && Directory.Exists(path);
}
