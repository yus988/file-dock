using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MiruDock.App.Docking;
using MiruDock.App.Services;
using MiruDock.App.Views;
using MiruDock.App.Workspace;
using MiruDock.Core.Settings;

namespace MiruDock.App;

/// <summary>
/// メインウィンドウ = 自前のタイトルバー（メニュー入り）+ 自前のドッキング（DESIGN 4.1）。
/// タブの操作は Tabs（ITabManager）を通す。パネル（クイックアクセス・タグ）は固定 Id のアイテムで置く。
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly DockManager _dock;
    private readonly TabManager _tabs;
    private readonly QuickAccessPanel _quickAccess;
    private readonly TagsPanel _tagsPanel;
    private readonly DockItem _quickAccessItem;
    private readonly DockItem _tagsItem;

    // 非表示にしたパネルの元の場所（グループと位置。グループが消えていれば左端の列へ）
    private readonly Dictionary<DockItem, (DockGroup Group, int Index)> _panelHomes = new();

    // メインウィンドウが表示される前に復元したフローティングウィンドウ（所有者を付けるため表示後に開く）
    private readonly List<(DockLayout Layout, Rect Bounds)> _pendingFloating = [];

    public MainWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();
        TitleBar.Attach(this, RootBorder);

        _dock = new DockManager(this);
        _dock.SetTabStripOptions(services.Settings.WrapTabs, services.Settings.MaxTabRows, services.Settings.TabWidth);
        services.SettingsChanged += OnSettingsChangedForTabStrip;
        ApplyPaneFrameColor();
        Closed += (_, _) => services.SettingsChanged -= OnSettingsChangedForTabStrip;
        DockArea.Child = _dock.MainHost;
        _tabs = new TabManager(_dock, services);
        _quickAccess = new QuickAccessPanel(services, _tabs);
        _tagsPanel = new TagsPanel(services, _tabs);
        var panelIconBrush = ThemeManager.FindBrush(this, PanelIconBrushKey);
        _quickAccessItem = DefaultLayout.CreatePanelItem(DefaultLayout.QuickAccessId, _quickAccess, panelIconBrush);
        _tagsItem = DefaultLayout.CreatePanelItem(DefaultLayout.TagsId, _tagsPanel, panelIconBrush);
        InitializePreview(panelIconBrush);
        InitializeQuickLook();
        // パネルのタブのアイコンは画像なのでリソース参照で追従しない。テーマが変わったら作り直す
        services.Theme.Changed += OnThemeChanged;
        Closed += (_, _) => services.Theme.Changed -= OnThemeChanged;

        _dock.ContextMenuProvider = BuildTabMenu;
        _dock.NewTabRequested = group =>
        {
            // そのグループのアクティブなフォルダーを新しいタブで（Ctrl+T と同じ）
            var current = (group.ActiveItem?.Content as FolderView)?.ViewModel.CurrentPath;
            _dock.SetActiveGroup(group, fromFocus: false);
            _tabs.OpenFolderTab(current ?? DefaultFolder);
        };
        _dock.PasteOnStripRequested = group => _tabs.OpenClipboardPathInNewTab(group);
        _dock.CloseRequested += OnCloseRequested;
        _dock.ItemActivated += (_, _) => UpdateTitle();
        _tabs.TitlesRefreshed += (_, _) => UpdateTitle();
        _tabs.ActiveFolderViewChanged += (_, _) => UpdateTitle();
        TitleBar.CopyPathRequested += (_, _) =>
        {
            var active = _dock.ActiveItem is { IsDocument: true } item && item.Content is FolderView v ? v : _tabs.ActiveFolderView;
            if (active?.ViewModel.CurrentPath is { } path) active.CopyPaths([path]);
        };
        ApplyDefaultLayout();

        PreviewKeyDown += OnWindowPreviewKeyDown;
        KeyDown += OnWindowKeyDown;
        // フローティングウィンドウでもパネル・空のグループにフォーカスがあるときのタブ操作を同じにする
        _dock.FloatingWindowOpened += (_, w) =>
        {
            w.PreviewKeyDown += OnWindowPreviewKeyDown;
            w.KeyDown += OnWindowKeyDown;
        };
        Activated += OnWindowActivated;
        InstallViewModeMenu();
        InitializeUpdateNotice();
        Loaded += (_, _) => OpenPendingFloating();
        ContentRendered += async (_, _) =>
        {
            // 起動が落ち着いてから、右クリックのシェルのメニューを裏で組み立てておく（DESIGN 4.6.3）
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(TimeSpan.FromSeconds(2));
            _tabs.ActiveFolderView?.WarmUpContextMenu();
        };
        // タブ・フローティングウィンドウの破棄より前に、終了中であることを知らせる（フローティングを閉じてもタブを閉じない）
        Closing += (_, _) => _dock.IsShuttingDown = true;
        Closed += (_, _) => _tabs.DisposeAll();
        // 他のアプリの「エクスプローラーで表示」をタブで受ける（DESIGN 4.11。「フォルダを開くときに MiruDock を使う」がオンの間だけ）
        ShellWindows = new ShellWindowsBridge(this, _tabs, _dock);
        if (!services.IsCaptureMode) ShellWindows.SetEnabled(ShellWindowsBridge.ReadFolderOpenerSetting());
        Closed += (_, _) => ShellWindows.Dispose();
    }

    private const string PanelIconBrushKey = "PanelIconBrush";

    public ITabManager Tabs => _tabs;

    /// <summary>フォルダのタブをシェルのウィンドウ一覧に載せる窓口（DESIGN 4.11）。</summary>
    public ShellWindowsBridge ShellWindows { get; }

    internal TabManager TabManager => _tabs;

    internal DockManager DockManager => _dock;

    public AppServices Services => _services;

    private string DefaultFolder =>
        _tabs.ActiveFolderView?.ViewModel.CurrentPath
        ?? (string.IsNullOrWhiteSpace(_services.Settings.StartupFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : _services.Settings.StartupFolder!);

    private void UpdateTitle()
    {
        var active = _dock.ActiveItem is { IsDocument: true } item && item.Content is FolderView v ? v : _tabs.ActiveFolderView;
        var text = active is null ? string.Empty : _tabs.GetItem(active)?.ToolTip ?? active.ViewModel.CurrentPath ?? string.Empty;
        TitleBar.Title = text;
        var name = active is null ? null : _tabs.GetItem(active)?.Title;
        Title = string.IsNullOrEmpty(name) ? "MiruDock" : $"{name} - MiruDock";
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        var brush = ThemeManager.FindBrush(this, PanelIconBrushKey);
        foreach (var item in new[] { _quickAccessItem, _tagsItem, _previewItem }) item.Icon = DefaultLayout.PanelIcon(item.Id, brush);
    }

    private void OnSettingsChangedForTabStrip(object? sender, EventArgs e)
    {
        _dock.SetTabStripOptions(_services.Settings.WrapTabs, _services.Settings.MaxTabRows, _services.Settings.TabWidth);
        ApplyPaneFrameColor();
    }

    /// <summary>アクティブなペインの枠の色をアプリのリソースに入れる（ライト・ダークのどちらでも見える中くらいの明るさ）。</summary>
    private void ApplyPaneFrameColor()
    {
        var color = _services.Settings.ActivePaneFrameColor switch
        {
            PaneFrameColor.Purple => Color.FromRgb(0x9B, 0x6B, 0xF2),
            PaneFrameColor.Orange => Color.FromRgb(0xE8, 0x8A, 0x2E),
            PaneFrameColor.Yellow => Color.FromRgb(0xD4, 0xB0, 0x1E),
            PaneFrameColor.Red => Color.FromRgb(0xE0, 0x4F, 0x5F),
            PaneFrameColor.Blue => Color.FromRgb(0x0A, 0x84, 0xFF),
            _ => (Color?)null,
        };
        var resources = Application.Current.Resources;
        if (color is { } c)
        {
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            resources[DockGroupControl.ActivePaneFrameBrushKey] = brush;
        }
        else
        {
            resources.Remove(DockGroupControl.ActivePaneFrameBrushKey);
        }
        _dock.RefreshStates();
    }

    // ---- レイアウト ----

    /// <summary>既定レイアウトにする。開いているタブ（フローティングを含む）はフォルダのグループへ移す（閉じない）。</summary>
    public void ApplyDefaultLayout()
    {
        var active = _tabs.ActiveFolderView;
        var documents = _tabs.DocumentItems;
        _dock.CloseAllFloating();
        foreach (var item in _dock.MainLayout.Items.ToList()) DockOperations.Remove(_dock.MainLayout, item);
        // 復元の途中で失敗すると、パネルが捨てた木のグループに入ったまま残る
        DetachOrphanPanels();
        _panelHomes.Clear();

        var (layout, group) = DefaultLayout.Build(_quickAccessItem, _tagsItem);
        DefaultLayout.AddPreview(layout, _previewItem);
        foreach (var item in documents)
        {
            if (item.Group is not null) continue;
            DockOperations.AddTab(group, item, activate: item.Content is FolderView v && ReferenceEquals(v, active));
        }
        _dock.ReplaceMainLayout(layout);
        if (active is not null) _tabs.ActivateTab(active);
    }

    /// <summary>
    /// 前回のメインウィンドウの位置・大きさ・最大化を戻す（表示前に呼ぶ）。タイトルバーがどのモニターにも載らなければ
    /// 位置は戻さない（大きさと最大化だけ）。
    /// </summary>
    private void ApplyPlacement(MainWindowData? placement)
    {
        if (placement is null || IsLoaded || !(placement.Width >= 240) || !(placement.Height >= 160)) return;
        var rect = new Rect(placement.Left, placement.Top, placement.Width, placement.Height);
        var toDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
        if (MonitorBounds.IsTitleBarVisible(rect, toDevice))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = rect.Left;
            Top = rect.Top;
            Width = rect.Width;
            Height = rect.Height;
        }
        else if (MonitorBounds.NearestWorkArea(rect, toDevice) is { } work)
        {
            var size = MonitorBounds.ClampInto(rect, work);
            Width = size.Width;
            Height = size.Height;
        }
        if (placement.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>どのウィンドウの木にも無いグループに入ったままのパネルを外す。</summary>
    private void DetachOrphanPanels()
    {
        foreach (var panel in new[] { _quickAccessItem, _tagsItem, _previewItem })
        {
            if (panel.Group is { } g && _dock.LayoutOf(g) is null) DockOperations.Detach(panel);
        }
    }

    /// <summary>
    /// 前回のワークスペース（workspace.json）を復元する。タブを 1 つも開けなければ false
    /// （呼び出し側が既定のフォルダを開く）。どこで失敗しても起動は続ける（既定レイアウト）。
    /// </summary>
    public bool RestoreSession()
    {
        try
        {
            var data = WorkspaceStore.Load(_services.SettingsStore.DataDirectory);
            if (data is null) return false;
            if (!_services.IsCaptureMode) ApplyPlacement(data.MainWindow);
            var states = new Dictionary<string, DockItemData>(StringComparer.Ordinal);
            foreach (var s in data.Items) states.TryAdd(s.Id, s);

            // 今の木（既定レイアウト）からパネルを外す（新しい木に入れ直す）
            foreach (var item in _dock.MainLayout.Items.ToList()) DockOperations.Remove(_dock.MainLayout, item);

            DockItem? Resolve(string id)
            {
                if (!states.TryGetValue(id, out var state)) return null;
                if (state.Kind == DockItemData.PanelKind)
                {
                    var panel = id == DefaultLayout.QuickAccessId ? _quickAccessItem : id == DefaultLayout.TagsId ? _tagsItem : id == DefaultLayout.PreviewId ? _previewItem : null;
                    return panel is { Group: null } ? panel : null;
                }
                return _tabs.CreateRestoredItem(state);
            }

            var main = DockLayoutSerializer.FromData(data.Main, Resolve) ?? new DockGroup();
            var floating = new List<(DockLayout, Rect)>();
            foreach (var f in data.Floating)
            {
                if (DockLayoutSerializer.FromData(f.Root, Resolve) is not { } root) continue;
                floating.Add((new DockLayout(root), new Rect(f.Left, f.Top, Math.Max(240, f.Width), Math.Max(160, f.Height))));
            }
            _tabs.DiscardUnplaced();
            _dock.ReplaceMainLayout(new DockLayout(main));
            _pendingFloating.AddRange(floating);
            if (IsLoaded) OpenPendingFloating();

            var active = _dock.AllItems.FirstOrDefault(i => i.Id == data.ActiveItemId)
                         ?? _tabs.DocumentItems.FirstOrDefault(i => i.Group is not null);
            if (active?.Content is FolderView view) _tabs.ActivateTab(view);
            else if (active is not null) _dock.Activate(active, focus: false);
            return _tabs.AllFolderViews.Count > 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("ワークスペースの復元に失敗（既定レイアウトで起動します）", ex);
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

    private void OpenPendingFloating()
    {
        foreach (var (layout, bounds) in _pendingFloating.ToList())
        {
            _pendingFloating.Remove((layout, bounds));
            try
            {
                // キャプチャモードではメインと同じく画面外に出す
                var rect = _services.IsCaptureMode ? new Rect(Left + 40, Top + 40, bounds.Width, bounds.Height) : KeepOnScreen(bounds);
                _dock.OpenFloating(layout, rect);
            }
            catch (Exception ex)
            {
                AppLog.Error("フローティングウィンドウの復元に失敗", ex);
            }
        }
        _dock.NotifyChanged();
    }

    /// <summary>
    /// 画面の構成が変わってタイトルバーがどのモニターにも載らない位置なら、メインウィンドウのモニターの作業領域へ寄せる
    /// （フローティングウィンドウはタスクバーに出ないので、見えない所に開くと戻せない）。
    /// </summary>
    private Rect KeepOnScreen(Rect r)
    {
        var toDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
        if (MonitorBounds.IsTitleBarVisible(r, toDevice)) return r;
        var moved = new Rect(Left + 80, Top + 80, r.Width, r.Height);
        return MonitorBounds.NearestWorkArea(new Rect(Left, Top, ActualWidth, ActualHeight), toDevice) is { } work
            ? MonitorBounds.ClampInto(moved, work)
            : moved;
    }

    public void SaveSession()
    {
        try
        {
            WorkspaceStore.Save(_services.SettingsStore.DataDirectory, _dock, _tabs, this);
        }
        catch (Exception ex)
        {
            AppLog.Error("ワークスペースの保存に失敗", ex);
        }
    }

    // ---- パネル ----

    private DockItem PanelItem(string id) => id == DefaultLayout.PreviewId ? _previewItem : id == DefaultLayout.TagsId ? _tagsItem : _quickAccessItem;

    private bool IsPanelVisible(string id) => PanelItem(id).Group is { } g && _dock.LayoutOf(g) is not null;

    private void TogglePanel(string id)
    {
        var item = PanelItem(id);
        if (IsPanelVisible(id)) HidePanel(item);
        else ShowPanel(item);
    }

    private void HidePanel(DockItem item)
    {
        // 木から外れていれば（閉じたフローティングウィンドウにあった）何もしない。次は左端の列に出る
        if (item.Group is not { } group || _dock.LayoutOf(group) is null) return;
        _panelHomes[item] = (group, group.Items.ToList().IndexOf(item));
        _dock.RemoveItem(item);
    }

    /// <summary>最後にあった場所、無ければ左端の列（もう一方のパネルの上下）、それも無ければルートの左端に出す。</summary>
    private void ShowPanel(DockItem item)
    {
        DetachOrphanPanels();
        if (_panelHomes.Remove(item, out var home) && _dock.LayoutOf(home.Group) is not null && home.Group.Items.Count > 0)
        {
            _dock.AddItem(home.Group, item, Math.Min(home.Index, home.Group.Items.Count));
            return;
        }
        if (ReferenceEquals(item, _previewItem))
        {
            ShowPreviewAtDefaultPlace();
            return;
        }
        var other = ReferenceEquals(item, _tagsItem) ? _quickAccessItem : _tagsItem;
        if (other.Group is { } g && _dock.LayoutOf(g) is { } layout)
        {
            DockOperations.SplitGroup(layout, g, item, ReferenceEquals(item, _tagsItem) ? DockSide.Bottom : DockSide.Top);
            _dock.NotifyChanged();
            _dock.Activate(item, focus: false);
            return;
        }
        _dock.AddItemAtRoot(_dock.MainLayout, item, DockSide.Left, DefaultLayout.SideColumnRatio);
    }

    private void OnCloseRequested(object? sender, DockItem item)
    {
        if (item.Content is FolderView view) _tabs.CloseTab(view);
        else if (item.Kind == DockItemKind.Panel) HidePanel(item);
    }

    private ContextMenu? BuildTabMenu(DockItem item)
    {
        if (item.IsDocument) return _tabs.BuildContextMenu(item);
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            return mi;
        }
        var canSplit = item.Group is { Items.Count: > 1 };
        menu.Items.Add(Item("閉じる", () => HidePanel(item)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("右に分割", () => _dock.SplitItem(item, DockSide.Right), canSplit));
        menu.Items.Add(Item("下に分割", () => _dock.SplitItem(item, DockSide.Bottom), canSplit));
        menu.Items.Add(Item("新しいウィンドウに切り離す", () => _dock.Float(item)));
        return menu;
    }

    // ---- 外部（単一インスタンス）からの要求 ----

    /// <summary>
    /// 2 つ目の起動から渡されたパスを新しいタブで開き（同じフォルダのタブがあればそれを使う。DESIGN 4.10）、
    /// そのタブのウィンドウ（フローティングを含む）を前面に出す。
    /// </summary>
    public void OpenFromOtherInstance(IReadOnlyList<(string Folder, string? Select)> targets)
    {
        FolderView? last = null;
        foreach (var (folder, select) in targets) last = _tabs.OpenOrReuseFolderTab(folder, activate: true, select);
        var window = last is not null && _tabs.GetItem(last) is { } item ? _dock.WindowOf(item) : null;
        if (window is not null && !ReferenceEquals(window, this))
        {
            // フローティングのタブ: メインを先に出してから、その上にフローティングを出す
            BringToFront(this);
            BringToFront(window);
        }
        else
        {
            BringToFront();
        }
        last?.FocusList();
    }

    public void BringToFront() => BringToFront(this);

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        // 別プロセスからの前面化は拒否されることがあるので、一瞬だけ最前面にする
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    // ---- キー ----

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            // パネルを含めて、アクティブなグループのアクティブなタブから数える（DESIGN 4.9）
            if (_tabs.KeyboardOriginItem is { } origin)
                _tabs.SelectAdjacentTab(origin, forward: (Keyboard.Modifiers & ModifierKeys.Shift) == 0);
            e.Handled = true;
        }
        else if (FolderView.RealKey(e) == Key.T && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            _tabs.ReopenClosedTab();
            e.Handled = true;
        }
        else if (FolderView.RealKey(e) == Key.V && Keyboard.Modifiers == ModifierKeys.Control && DockGroupControl.StripUnderMouse() is { } stripGroup)
        {
            // タブ帯の上での Ctrl+V: クリップボードのパスを新しいタブで開く（DESIGN 4.5）
            _dock.PasteOnStripRequested?.Invoke(stripGroup.Group);
            e.Handled = true;
        }
        else if (FolderView.RealKey(e) == Key.V && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            _tabs.OpenClipboardPathInNewTab(null);
            e.Handled = true;
        }
        else if (FolderView.RealKey(e) == Key.E && Keyboard.Modifiers == ModifierKeys.Control)
        {
            // タブの検索（DESIGN 4.1）。押したウィンドウ（フローティングを含む）に出す
            ToggleTabSearch(sender as Window ?? this);
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        // FolderView 外（パネル・空のグループ）にフォーカスがあるときのタブ操作
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        var key = FolderView.RealKey(e);
        if (key == Key.T)
        {
            _tabs.OpenFolderTab(DefaultFolder);
            e.Handled = true;
        }
        else if (key == Key.W && _tabs.ActiveFolderView is { } v)
        {
            _tabs.RequestCloseTab(v);
            e.Handled = true;
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        // 監視エラー中・開けなかったタブは、戻ってきたときに読み直す
        foreach (var v in _tabs.AllFolderViews) v.ViewModel.RefreshIfUnhealthy();
    }

    // ---- メニュー ----

    private void OnNewTabClick(object sender, RoutedEventArgs e) => _tabs.OpenFolderTab(DefaultFolder);

    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        if (_tabs.ActiveFolderView is { } v) _tabs.RequestCloseTab(v);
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
            MessageBox.Show(this, $"レイアウトをリセットできませんでした。\n\n{ex.Message}", "MiruDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
