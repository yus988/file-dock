using System.Windows;
using System.Windows.Input;
using AvalonDock.Layout;
using FileDock.App.Services;
using FileDock.App.Views;
using FileDock.App.Workspace;

namespace FileDock.App;

/// <summary>
/// メインウィンドウ = メニューバー + AvalonDock の DockingManager。
/// タブの操作は Tabs（ITabManager）を通す。パネル（クイックアクセス・タグ）は DefaultLayout の固定 ContentId で置く。
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly TabManager _tabs;
    private readonly QuickAccessPanel _quickAccess;
    private readonly TagsPanel _tagsPanel;

    public MainWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();
        _tabs = new TabManager(Dock, services);
        _quickAccess = new QuickAccessPanel(services, _tabs);
        _tagsPanel = new TagsPanel(services, _tabs);
        ApplyDefaultLayout();

        PreviewKeyDown += OnWindowPreviewKeyDown;
        KeyDown += OnWindowKeyDown;
        Activated += OnWindowActivated;
        Closed += (_, _) => _tabs.DisposeAll();
    }

    public ITabManager Tabs => _tabs;

    internal TabManager TabManager => _tabs;

    public AppServices Services => _services;

    /// <summary>AvalonDock 本体（パネル追加・レイアウト保存の拡張点）。</summary>
    public AvalonDock.DockingManager DockingManager => Dock;

    private string DefaultFolder =>
        _tabs.ActiveFolderView?.ViewModel.CurrentPath
        ?? (string.IsNullOrWhiteSpace(_services.Settings.StartupFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : _services.Settings.StartupFolder!);

    // ---- レイアウト ----

    /// <summary>既定レイアウトにする。開いているタブは新しい文書領域へ移す（閉じない）。</summary>
    public void ApplyDefaultLayout()
    {
        DetachPanels();
        var (root, documents) = DefaultLayout.Build(_quickAccess, _tagsPanel);
        _tabs.MoveAllInto(documents);
        Dock.Layout = root;
        _tabs.AdoptFromLayout([]);
    }

    /// <summary>今のレイアウトのパネルから中身を外す（同じ要素を新しいレイアウトにも置くため）。</summary>
    private void DetachPanels()
    {
        foreach (var a in AllAnchorables())
        {
            if (ReferenceEquals(a.Content, _quickAccess) || ReferenceEquals(a.Content, _tagsPanel)) a.Content = null;
        }
    }

    private IEnumerable<LayoutAnchorable> AllAnchorables()
    {
        var layout = Dock.Layout;
        if (layout is null) return [];
        return layout.Descendents().OfType<LayoutAnchorable>()
            .Concat(layout.Hidden)
            .Concat(layout.FloatingWindows.SelectMany(f => f.Descendents().OfType<LayoutAnchorable>()))
            .Distinct()
            .ToList();
    }

    private LayoutAnchorable? FindPanel(string id) => AllAnchorables().FirstOrDefault(a => a.ContentId == id);

    private object? PanelContent(string id) => id switch
    {
        DefaultLayout.QuickAccessId => _quickAccess,
        DefaultLayout.TagsId => _tagsPanel,
        _ => null,
    };

    /// <summary>
    /// 前回のセッション（layout.xml + session.json）を復元する。タブを 1 つも開けなければ false
    /// （呼び出し側が既定のフォルダを開く）。どこで失敗しても起動は続ける。
    /// </summary>
    public bool RestoreSession()
    {
        try
        {
            var dir = _services.SettingsStore.DataDirectory;
            var session = SessionStore.LoadSession(dir);
            if (session is null) return false;

            if (SessionStore.TryRestoreLayout(dir, Dock, _tabs, session, PanelContent))
            {
                EnsurePanels();
                // 保存時にあったのにレイアウトから欠けたタブは、既定の文書領域に開く
                var present = _tabs.AllFolderViews.Select(v => v.TabId).ToHashSet();
                SessionStore.NavigateRestoredTabs(_tabs, session, _services);
                foreach (var t in session.Tabs.Where(t => !present.Contains(t.Id))) _tabs.OpenState(t.ToState(), activate: false, t.Id);
            }
            else
            {
                ApplyDefaultLayout();
                foreach (var t in session.Tabs) _tabs.OpenState(t.ToState(), activate: false, t.Id);
            }

            var active = _tabs.AllFolderViews.FirstOrDefault(v => v.TabId == session.ActiveTabId) ?? _tabs.AllFolderViews.FirstOrDefault();
            if (active is not null) _tabs.ActivateTab(active);
            return _tabs.AllFolderViews.Count > 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("セッションの復元に失敗（既定レイアウトで起動します）", ex);
            try
            {
                foreach (var v in _tabs.AllFolderViews.ToList()) _tabs.CloseTab(v);
                ApplyDefaultLayout();
            }
            catch (Exception inner)
            {
                AppLog.Error("既定レイアウトへの切り替えに失敗", inner);
            }
            return false;
        }
    }

    /// <summary>復元したレイアウトにパネルが無ければ（古い layout.xml など）、左側へ足す。</summary>
    private void EnsurePanels()
    {
        foreach (var id in new[] { DefaultLayout.QuickAccessId, DefaultLayout.TagsId })
        {
            if (FindPanel(id) is not null) continue;
            var anchorable = DefaultLayout.CreateAnchorable(id, DefaultLayout.TitleOf(id), PanelContent(id)!);
            anchorable.AddToLayout(Dock, AnchorableShowStrategy.Left);
        }
    }

    public void SaveSession()
    {
        try
        {
            SessionStore.Save(_services.SettingsStore.DataDirectory, Dock, _tabs);
        }
        catch (Exception ex)
        {
            AppLog.Error("セッションの保存に失敗", ex);
        }
    }

    private void TogglePanel(string id)
    {
        var panel = FindPanel(id);
        if (panel is null)
        {
            EnsurePanels();
            return;
        }
        if (panel.IsHidden || !panel.IsVisible) panel.Show();
        else panel.Hide();
    }

    private bool IsPanelVisible(string id) => FindPanel(id) is { IsHidden: false, IsVisible: true };

    // ---- 外部（単一インスタンス）からの要求 ----

    /// <summary>2 つ目の起動から渡されたパスを新しいタブで開き、ウィンドウを前面に出す。</summary>
    public void OpenFromOtherInstance(IReadOnlyList<(string Folder, string? Select)> targets)
    {
        FolderView? last = null;
        foreach (var (folder, select) in targets) last = _tabs.OpenFolderTab(folder, activate: true, select);
        BringToFront();
        last?.FocusList();
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        // 別プロセスからの前面化は拒否されることがあるので、一瞬だけ最前面にする
        Topmost = true;
        Topmost = false;
        Focus();
    }

    // ---- キー ----

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // AvalonDock の Ctrl+Tab（ナビゲーター）より先に、同じグループ内のタブ切替として扱う
        if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            if (_tabs.ActiveFolderView is { } v)
                _tabs.SelectAdjacentTab(v, forward: (Keyboard.Modifiers & ModifierKeys.Shift) == 0);
            e.Handled = true;
        }
        else if (e.Key == Key.T && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            _tabs.ReopenClosedTab();
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        // FolderView 外（パネル・空の文書領域）にフォーカスがあるときのタブ操作
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.T)
        {
            _tabs.OpenFolderTab(DefaultFolder);
            e.Handled = true;
        }
        else if (e.Key == Key.W && _tabs.ActiveFolderView is { } v)
        {
            _tabs.CloseTab(v);
            e.Handled = true;
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        // 監視エラー中・開けなかったタブは、戻ってきたときに読み直す
        foreach (var v in _tabs.AllFolderViews) v.ViewModel.RefreshIfUnhealthy();
    }

    private void OnTabHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        if (sender is FrameworkElement { DataContext: LayoutDocument { Content: FolderView view } })
        {
            _tabs.CloseTab(view);
            e.Handled = true;
        }
    }

    // ---- メニュー ----

    private void OnNewTabClick(object sender, RoutedEventArgs e) => _tabs.OpenFolderTab(DefaultFolder);

    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        if (_tabs.ActiveFolderView is { } v) _tabs.CloseTab(v);
    }

    private void OnReopenTabClick(object sender, RoutedEventArgs e) => _tabs.ReopenClosedTab();

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsWindow.ShowFor(this, _services);

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    private void OnViewMenuOpened(object sender, RoutedEventArgs e)
    {
        HiddenFilesMenuItem.IsChecked = _services.Settings.ShowHiddenFiles;
        ExtensionsMenuItem.IsChecked = _services.Settings.ShowFileExtensions;
        QuickAccessMenuItem.IsChecked = IsPanelVisible(DefaultLayout.QuickAccessId);
        TagsMenuItem.IsChecked = IsPanelVisible(DefaultLayout.TagsId);
    }

    private void OnToggleHiddenClick(object sender, RoutedEventArgs e) => _services.ToggleHiddenFiles();

    private void OnToggleExtensionsClick(object sender, RoutedEventArgs e) => _services.ToggleFileExtensions();

    private void OnToggleQuickAccessClick(object sender, RoutedEventArgs e) => TogglePanel(DefaultLayout.QuickAccessId);

    private void OnToggleTagsClick(object sender, RoutedEventArgs e) => TogglePanel(DefaultLayout.TagsId);

    private void OnResetLayoutClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ApplyDefaultLayout();
        }
        catch (Exception ex)
        {
            AppLog.Error("レイアウトのリセットに失敗", ex);
            MessageBox.Show(this, $"レイアウトをリセットできませんでした。\n\n{ex.Message}", "FileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
