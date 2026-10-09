using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using AvalonDock;
using AvalonDock.Controls;
using AvalonDock.Layout;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;
using FileDock.Core.Text;
using FileDock.Shell;

namespace FileDock.App.Workspace;

/// <summary>
/// タブ（AvalonDock の LayoutDocument 1 つ = FolderView 1 つ）の開閉・切替の窓口。
/// FolderView・パネル・メニューはこれを通してタブを操作する（DockingManager を直接触らない）。
/// UI スレッドから呼ぶ。
/// </summary>
public interface ITabManager
{
    /// <summary>最後にアクティブだったフォルダのタブ（パネルにフォーカスがあっても保持）。タブが無ければ null。</summary>
    FolderView? ActiveFolderView { get; }

    /// <summary>開いているすべてのタブ（フローティングを含む。開いた順）。</summary>
    IReadOnlyList<FolderView> AllFolderViews { get; }

    /// <summary>
    /// フォルダのタブを開く。アクティブなタブと同じペインの、その右隣に入れる。
    /// selectItem はそのフォルダ内の項目のフルパス（開いた後に選択）。
    /// </summary>
    FolderView OpenFolderTab(string path, bool activate = true, string? selectItem = null);

    /// <summary>フォルダ以外の供給元（タグ結果など）のタブを開く。</summary>
    FolderView OpenSourceTab(IItemSource source, bool activate = true);

    /// <summary>タグのタブを開く。同じタグのタブが既にあればそれをアクティブにする。</summary>
    FolderView OpenTagTab(long tagId, bool activate = true);

    void CloseTab(FolderView view);

    void ActivateTab(FolderView view);

    LayoutDocument? GetDocument(FolderView view);

    /// <summary>
    /// タブを新しいグループへ移して分割する。sideBySide=true は左右（新しい縦グループ）、false は上下（新しい横グループ）。
    /// 同じペインにタブが 1 つしか無いときは何もしない（false）。
    /// </summary>
    bool MoveToNewGroup(FolderView view, bool sideBySide);

    /// <summary>タブ名・ツールチップを計算し直す（TabTitleBuilder で全タブを一括）。</summary>
    void RefreshTitles();

    /// <summary>Ctrl+Tab / Ctrl+Shift+Tab: 同じペイン内の次 / 前のタブ。</summary>
    void SelectAdjacentTab(FolderView from, bool forward);

    /// <summary>Ctrl+Shift+T: 直近に閉じたタブを開き直す（最大 20 件）。開けたら true。</summary>
    bool ReopenClosedTab();

    event EventHandler<FolderView>? TabOpened;
    event EventHandler<FolderView>? TabClosed;
    event EventHandler? ActiveFolderViewChanged;
}

/// <summary>閉じたタブ・セッションの 1 件（フォルダならパス、タグなら ID）。</summary>
public sealed record TabState(string Kind, string? Path, long? TagId, SortColumn SortColumn = SortColumn.Name, bool SortDescending = false)
{
    public const string FolderKind = "folder";
    public const string TagKind = "tag";
}

public sealed partial class TabManager : ITabManager
{
    private const int ClosedStackLimit = 20;

    private readonly DockingManager _dock;
    private readonly AppServices _services;
    private readonly List<FolderView> _views = [];
    private readonly Dictionary<FolderView, LayoutDocument> _documents = new();
    private readonly LinkedList<TabState> _closed = new();
    private FolderView? _active;
    private bool _titlesQueued;

    // 背面で続けて開いたタブを、開いた順に並べるための目印（アクティブが変わったら捨てる）
    private LayoutDocument? _lastBackgroundInsert;

    static TabManager()
    {
        // タブ見出しのクリックでは AvalonDock がフォーカスを文書の枠（LayoutDocumentControl）に置き、中の FolderView に入らない。
        // FolderView のショートカット（F5・Delete・Ctrl+Shift+C など）は中にフォーカスが無いと効かないので、一覧へ移す。
        // クラスハンドラーなのでフローティングウィンドウ（別のビジュアルツリー）も対象になる
        EventManager.RegisterClassHandler(typeof(LayoutDocumentControl), UIElement.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((s, e) =>
            {
                if (ReferenceEquals(e.NewFocus, s) && s is LayoutDocumentControl { Model.Content: FolderView view })
                    FocusListLater(view);
            }));
    }

    /// <summary>レイアウトの更新（選択・表示）が済んでから、一覧にフォーカスが無ければ移す。</summary>
    private static void FocusListLater(FolderView view)
    {
        view.Dispatcher.InvokeAsync(() =>
        {
            if (view.IsVisible && !view.IsKeyboardFocusWithin) view.FocusList();
        }, DispatcherPriority.Loaded);
    }

    public TabManager(DockingManager dock, AppServices services)
    {
        _dock = dock;
        _services = services;
        _dock.ActiveContentChanged += OnActiveContentChanged;
        _services.SettingsChanged += (_, _) => RefreshTitles();
        _services.Tags.Changed += OnTagsChanged;
        InitializeDocumentContextMenu();
    }

    public FolderView? ActiveFolderView
    {
        get
        {
            if (_active is not null && _documents.ContainsKey(_active)) return _active;
            // アクティブだったタブが閉じられた: 選択中のタブで代用
            var doc = _dock.Layout?.Descendents().OfType<LayoutDocument>().FirstOrDefault(d => d.IsSelected && d.Content is FolderView);
            return doc?.Content as FolderView ?? _views.LastOrDefault();
        }
    }

    public IReadOnlyList<FolderView> AllFolderViews => _views;

    public event EventHandler<FolderView>? TabOpened;
    public event EventHandler<FolderView>? TabClosed;
    public event EventHandler? ActiveFolderViewChanged;

    public FolderView OpenFolderTab(string path, bool activate = true, string? selectItem = null)
    {
        var view = CreateTab(activate, null);
        _ = view.ViewModel.NavigateTo(path, selectItem);
        return view;
    }

    public FolderView OpenSourceTab(IItemSource source, bool activate = true)
    {
        var view = CreateTab(activate, null);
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

    private FolderView CreateTab(bool activate, string? tabId)
    {
        var view = CreateDetachedView(tabId);
        var doc = new LayoutDocument { ContentId = view.TabId, Content = view, Title = "…" };
        var (pane, index) = FindInsertPosition();
        pane.Children.Insert(index, doc);
        Register(view, doc);
        if (activate || pane.ChildrenCount == 1)
        {
            doc.IsSelected = true;
            doc.IsActive = activate;
            if (activate) SetActive(view);
        }
        if (!activate) _lastBackgroundInsert = doc;
        return view;
    }

    /// <summary>レイアウトに入れる前の FolderView を作る（復元時は保存した ContentId を引き継ぐ）。</summary>
    internal FolderView CreateDetachedView(string? tabId) => new(_services, this, tabId);

    /// <summary>レイアウトの LayoutDocument と FolderView を結びつけ、イベントを配線する。</summary>
    private void Register(FolderView view, LayoutDocument doc)
    {
        _views.Add(view);
        _documents[view] = doc;
        doc.Closed += OnDocumentClosed;
        if (!_hookedViews.Contains(view))
        {
            _hookedViews.Add(view);
            view.ViewModel.PropertyChanged += (_, e) => OnViewModelPropertyChanged(view, e);
        }
        TabOpened?.Invoke(this, view);
        QueueRefreshTitles();
    }

    private readonly HashSet<FolderView> _hookedViews = [];

    private void OnViewModelPropertyChanged(FolderView view, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FolderViewModel.Title) or nameof(FolderViewModel.Description) or nameof(FolderViewModel.CurrentPath))
        {
            QueueRefreshTitles();
            if (e.PropertyName == nameof(FolderViewModel.CurrentPath) || e.PropertyName == nameof(FolderViewModel.Title)) UpdateIcon(view);
        }
    }

    private (LayoutDocumentPane Pane, int Index) FindInsertPosition()
    {
        var activeDoc = _active is not null ? _documents.GetValueOrDefault(_active) : null;
        if (activeDoc?.Parent is LayoutDocumentPane activePane)
        {
            var after = _lastBackgroundInsert?.Parent == activePane ? _lastBackgroundInsert : activeDoc;
            return (activePane, activePane.IndexOfChild(after!) + 1);
        }

        var pane = _dock.Layout.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault(p => p.FindParent<LayoutFloatingWindow>() is null)
                   ?? _dock.Layout.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault();
        if (pane is null)
        {
            // 文書領域が消えている（全部閉じた後など）: 作り直す
            pane = new LayoutDocumentPane();
            var group = _dock.Layout.Descendents().OfType<LayoutDocumentPaneGroup>().FirstOrDefault();
            if (group is not null) group.Children.Add(pane);
            else _dock.Layout.RootPanel.Children.Add(new LayoutDocumentPaneGroup(pane));
        }
        return (pane, pane.ChildrenCount);
    }

    public void CloseTab(FolderView view)
    {
        if (!_documents.TryGetValue(view, out var doc)) return;
        doc.Close();
        // Close で Closed が来なかった場合（すでに切り離されていた等）も後始末する
        Cleanup(view);
    }

    public void ActivateTab(FolderView view)
    {
        if (!_documents.TryGetValue(view, out var doc)) return;
        doc.IsSelected = true;
        doc.IsActive = true;
        SetActive(view);
        FocusListLater(view);
    }

    public LayoutDocument? GetDocument(FolderView view) => _documents.GetValueOrDefault(view);

    public bool MoveToNewGroup(FolderView view, bool sideBySide)
    {
        if (!_documents.TryGetValue(view, out var doc)) return false;
        if (doc.Parent is not LayoutDocumentPane pane || pane.ChildrenCount < 2) return false;
        var orientation = sideBySide ? Orientation.Horizontal : Orientation.Vertical;

        var newPane = new LayoutDocumentPane();
        if (pane.Parent is LayoutDocumentPaneGroup group
            && (group.Orientation == orientation || group.ChildrenCount == 1))
        {
            group.Orientation = orientation;
            group.InsertChildAt(group.IndexOfChild(pane) + 1, newPane);
        }
        else if (pane.Parent is ILayoutContainer container && pane.Parent is ILayoutGroup parentGroup)
        {
            // 向きの違うグループの中: ペインを新しいグループで包む
            var index = parentGroup.IndexOfChild(pane);
            var wrapper = new LayoutDocumentPaneGroup { Orientation = orientation };
            container.RemoveChild(pane);
            parentGroup.InsertChildAt(index, wrapper);
            wrapper.Children.Add(pane);
            wrapper.Children.Add(newPane);
        }
        else
        {
            return false;
        }

        pane.Children.Remove(doc);
        newPane.Children.Add(doc);
        doc.IsSelected = true;
        doc.IsActive = true;
        SetActive(view);
        return true;
    }

    public void SelectAdjacentTab(FolderView from, bool forward)
    {
        if (!_documents.TryGetValue(from, out var doc) || doc.Parent is not LayoutDocumentPane pane) return;
        var docs = pane.Children.OfType<LayoutDocument>().Where(d => d.Content is FolderView).ToList();
        if (docs.Count < 2) return;
        var index = docs.IndexOf(doc);
        var next = docs[(index + (forward ? 1 : -1) + docs.Count) % docs.Count];
        ActivateTab((FolderView)next.Content);
        ((FolderView)next.Content).FocusList();
    }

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

    /// <summary>保存した状態からタブを開く（タグが削除済みなら null）。tabId はセッション復元で元の ContentId を引き継ぐとき。</summary>
    internal FolderView? OpenState(TabState state, bool activate, string? tabId = null)
    {
        if (state.Kind == TabState.TagKind)
        {
            if (state.TagId is not { } id || _services.TagStore.FindTag(id) is null) return null;
            if (tabId is null && _views.FirstOrDefault(v => v.ViewModel.Source is TagItemSource t && t.TagId == id) is { } existing)
            {
                if (activate) ActivateTab(existing);
                return existing;
            }
            var tagView = CreateTab(activate, tabId);
            tagView.ViewModel.SetSort(state.SortColumn, state.SortDescending);
            _ = tagView.ViewModel.ShowSource(CreateTagSource(id));
            return tagView;
        }
        if (string.IsNullOrEmpty(state.Path)) return null;
        var view = CreateTab(activate, tabId);
        view.ViewModel.SetSort(state.SortColumn, state.SortDescending);
        _ = view.ViewModel.NavigateTo(SessionStore.NearestExistingFolder(state.Path));
        return view;
    }

    /// <summary>タブの現在の状態（セッション保存・閉じたタブの記録用）。</summary>
    internal static TabState? CaptureState(FolderView view)
    {
        var vm = view.ViewModel;
        if (vm.Source is TagItemSource tag) return new TabState(TabState.TagKind, null, tag.TagId, vm.SortColumn, vm.SortDescending);
        var path = vm.CurrentPath;
        return path is null ? null : new TabState(TabState.FolderKind, path, null, vm.SortColumn, vm.SortDescending);
    }

    // ---- タブ名 ----

    private void QueueRefreshTitles()
    {
        if (_titlesQueued) return;
        _titlesQueued = true;
        _dock.Dispatcher.InvokeAsync(() =>
        {
            _titlesQueued = false;
            RefreshTitles();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    public void RefreshTitles()
    {
        var maxUnits = Math.Clamp(_services.Settings.TabTitleMaxUnits, 6, 200);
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
            if (!_documents.TryGetValue(view, out var doc)) continue;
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
            if (doc.Title != title) doc.Title = title;
            if (!Equals(doc.ToolTip, tooltip)) doc.ToolTip = tooltip;
        }
    }

    private void UpdateIcon(FolderView view)
    {
        if (!_documents.TryGetValue(view, out var doc)) return;
        var vm = view.ViewModel;
        if (vm.Source is TagItemSource tag)
        {
            var color = _services.Tags.Find(tag.TagId)?.Color ?? Core.Tags.TagColor.None;
            doc.IconSource = TagIcon(color);
            return;
        }
        if (vm.CurrentPath is not { } path) return;
        var cached = _services.Icons.TryGetCached(path, true, IconSize.Small);
        if (cached is not null)
        {
            doc.IconSource = cached;
            return;
        }
        doc.IconSource ??= _services.Icons.TryGetCached(Environment.GetFolderPath(Environment.SpecialFolder.Windows), true, IconSize.Small);
        _ = LoadIconAsync(view, doc, path);
    }

    private async Task LoadIconAsync(FolderView view, LayoutDocument doc, string path)
    {
        try
        {
            var icon = await _services.Icons.GetIconAsync(path, true, IconSize.Small);
            if (_documents.TryGetValue(view, out var current) && ReferenceEquals(current, doc)
                && string.Equals(view.ViewModel.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
                doc.IconSource = icon;
        }
        catch (Exception ex)
        {
            AppLog.Error("タブのアイコンの取得に失敗", ex);
        }
    }

    private static readonly Dictionary<Core.Tags.TagColor, ImageSource> TagIcons = new();

    /// <summary>タグのタブのアイコン（色の丸）。</summary>
    internal static ImageSource TagIcon(Core.Tags.TagColor color)
    {
        if (TagIcons.TryGetValue(color, out var icon)) return icon;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(TagPalette.ToBrush(color), new Pen(Brushes.White, 1), new EllipseGeometry(new Point(8, 8), 5.5, 5.5)));
        var image = new DrawingImage(group);
        image.Freeze();
        TagIcons[color] = image;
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

    private void OnDocumentClosed(object? sender, EventArgs e)
    {
        if (sender is LayoutDocument { Content: FolderView view }) Cleanup(view);
    }

    private void Cleanup(FolderView view)
    {
        if (!_documents.Remove(view, out var doc)) return;
        doc.Closed -= OnDocumentClosed;
        _views.Remove(view);
        if (CaptureState(view) is { } state)
        {
            _closed.AddFirst(state);
            while (_closed.Count > ClosedStackLimit) _closed.RemoveLast();
        }
        _hookedViews.Remove(view);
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

    // ---- レイアウトの差し替え（復元・リセット） ----

    /// <summary>
    /// レイアウトを丸ごと差し替えた後に呼ぶ。新しいレイアウトにある FolderView を登録し直し、
    /// レイアウトから消えたタブは破棄する。
    /// </summary>
    internal void AdoptFromLayout(IEnumerable<FolderView> createdViews)
    {
        foreach (var (view, oldDoc) in _documents.ToList()) oldDoc.Closed -= OnDocumentClosed;
        var previous = _views.ToList();
        _views.Clear();
        _documents.Clear();

        var docs = AllDocuments().Where(d => d.Content is FolderView).ToList();
        var adopted = new HashSet<FolderView>();
        foreach (var doc in docs)
        {
            var view = (FolderView)doc.Content;
            if (!adopted.Add(view)) continue;
            Register(view, doc);
            UpdateIcon(view);
        }
        foreach (var v in previous.Concat(createdViews).Distinct())
        {
            if (adopted.Contains(v)) continue;
            _hookedViews.Remove(v);
            v.Dispose();
        }
        _active = null;
        var selected = docs.FirstOrDefault(d => d.IsActive) ?? docs.FirstOrDefault(d => d.IsSelected);
        if (selected?.Content is FolderView sv) SetActive(sv);
        ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
        RefreshTitles();
    }

    /// <summary>
    /// 既定レイアウトへ戻すときに、今のタブを新しい LayoutDocument へ載せ替える（FolderView は破棄しない）。
    /// 古い LayoutDocument からは中身を外しておく（同じ要素を 2 か所に置かないため）。
    /// 載せ替えたレイアウトを DockingManager に設定した後で AdoptFromLayout を呼ぶこと。
    /// </summary>
    internal void MoveAllInto(LayoutDocumentPane target)
    {
        var active = ActiveFolderView;
        foreach (var view in _views.ToList())
        {
            if (!_documents.TryGetValue(view, out var old)) continue;
            var doc = new LayoutDocument { ContentId = view.TabId, Title = old.Title, ToolTip = old.ToolTip, IconSource = old.IconSource };
            old.Content = null;
            doc.Content = view;
            target.Children.Add(doc);
            if (ReferenceEquals(view, active)) doc.IsSelected = true;
        }
    }

    internal IEnumerable<LayoutDocument> AllDocuments()
    {
        var layout = _dock.Layout;
        if (layout is null) return [];
        return layout.Descendents().OfType<LayoutDocument>()
            .Concat(layout.FloatingWindows.SelectMany(f => f.Descendents().OfType<LayoutDocument>()))
            .Distinct();
    }

    private void OnActiveContentChanged(object? sender, EventArgs e)
    {
        if (_dock.ActiveContent is not FolderView view) return;
        SetActive(view);
        // AvalonDock は選択（表示）より前にフォーカスを戻そうとして失敗するので、表示後に一覧へ入れる
        FocusListLater(view);
    }

    private void SetActive(FolderView view)
    {
        if (ReferenceEquals(_active, view)) return;
        _active = view;
        _lastBackgroundInsert = null;
        ActiveFolderViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>フォルダの表示用（タブのメニュー・お気に入り）。</summary>
    internal static string? FolderOf(FolderView view) => view.ViewModel.Mode == ItemSourceKind.Folder ? view.ViewModel.CurrentPath : null;

    internal static bool IsUsableFolder(string? path) => !string.IsNullOrEmpty(path) && Directory.Exists(path);
}
