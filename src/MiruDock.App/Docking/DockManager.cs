using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiruDock.App.Services;

namespace MiruDock.App.Docking;

public sealed class DockItemActivatedEventArgs(DockItem item, bool focus) : EventArgs
{
    public DockItem Item { get; } = item;

    /// <summary>中身へキーボードフォーカスを移してほしい（タブのクリックなど）。</summary>
    public bool Focus { get; } = focus;
}

/// <summary>
/// ドッキング全体（メインウィンドウ + フローティングウィンドウ）の窓口（DESIGN 4.1）。
/// モデルの操作は DockOperations に任せ、ここでは各ウィンドウの DockHost への反映・アクティブなグループ・フローティングウィンドウの管理をする。
/// UI スレッドから呼ぶ。
/// </summary>
internal sealed partial class DockManager
{
    private readonly Window _mainWindow;
    private readonly List<FloatingDockWindow> _floating = [];
    private DockGroup? _activeGroup;

    public DockManager(Window mainWindow)
    {
        _mainWindow = mainWindow;
        Drag = new DockDragManager(this);
        MainHost = new DockHost(this, new DockLayout());
    }

    public DockDragManager Drag { get; }

    public DockHost MainHost { get; }

    public DockLayout MainLayout => MainHost.Layout;

    public IReadOnlyList<FloatingDockWindow> FloatingWindows => _floating;

    /// <summary>ヒットテスト用: 各ウィンドウとその DockHost。</summary>
    public IEnumerable<(Window Window, DockHost Host)> Hosts =>
        new[] { (_mainWindow, MainHost) }.Concat(_floating.Select(f => ((Window)f, f.Host)));

    public IEnumerable<DockLayout> Layouts => Hosts.Select(h => h.Host.Layout);

    public IEnumerable<DockItem> AllItems => Layouts.SelectMany(l => l.Items);

    /// <summary>終了処理中（フローティングウィンドウが閉じても中のタブを閉じない）。</summary>
    public bool IsShuttingDown { get; set; }

    /// <summary>
    /// 右ボタンを押している間にホイールでタブを切り替えた（DESIGN 4.9）。その右ボタンを離したときのメニューを出さないための印。
    /// グループをまたいで押す・離すことがあるので、グループごとでなくここで持つ。
    /// </summary>
    public bool TabWheelSwitchedWhileRightDown { get; set; }

    /// <summary>タブ帯に収まらないとき折り返す（false なら 1 行で横スクロール。DESIGN 4.1）。</summary>
    public bool WrapTabs { get; private set; } = true;

    /// <summary>折り返すときの最大行数。</summary>
    public int MaxTabRows { get; private set; } = 3;

    /// <summary>タブの幅の目安（すべてのタブが同じ幅。DESIGN 4.1）。</summary>
    public double TabWidth { get; private set; } = TabStripLayout.DefaultTabWidth;

    /// <summary>タブの並べ方を変えて、すべてのグループ（フローティングを含む）へ反映する。</summary>
    public void SetTabStripOptions(bool wrap, int maxRows, double tabWidth)
    {
        maxRows = Math.Clamp(maxRows, 1, TabStripLayout.MaxRowsLimit);
        tabWidth = Math.Clamp(tabWidth, TabStripLayout.MinTabWidth, 400);
        if (WrapTabs == wrap && MaxTabRows == maxRows && TabWidth.Equals(tabWidth)) return;
        TabWidth = tabWidth;
        WrapTabs = wrap;
        MaxTabRows = maxRows;
        foreach (var (_, host) in Hosts)
        {
            foreach (var control in host.GroupControls) control.ApplyTabStripOptions();
        }
    }

    /// <summary>タブの右クリックメニュー。</summary>
    public Func<DockItem, ContextMenu?>? ContextMenuProvider { get; set; }

    /// <summary>タブ帯の「＋」（フォルダ・タグのタブのグループ）。null なら「＋」を出さない。</summary>
    public Action<DockGroup>? NewTabRequested { get; set; }

    /// <summary>タブ帯の上での Ctrl+V（クリップボードのパスを新しいタブで開く）。</summary>
    public Action<DockGroup>? PasteOnStripRequested { get; set; }

    /// <summary>アクティブなグループ（木から外れていれば null）。</summary>
    public DockGroup? ActiveGroup => _activeGroup is not null && LayoutOf(_activeGroup) is not null ? _activeGroup : null;

    public DockItem? ActiveItem => ActiveGroup?.ActiveItem;

    /// <summary>タブがアクティブになった（クリック・キー操作・プログラムから）。</summary>
    public event EventHandler<DockItemActivatedEventArgs>? ItemActivated;

    /// <summary>木の構造が変わった（どのウィンドウでも）。</summary>
    public event EventHandler? LayoutChanged;

    /// <summary>フローティングウィンドウを開いた（キー操作の配線用）。</summary>
    public event EventHandler<FloatingDockWindow>? FloatingWindowOpened;

    /// <summary>閉じるボタン・中クリック・ダブルクリック（フォルダ・タグのタブ）・フローティングウィンドウを閉じたとき。処理（破棄・非表示）は受け手が決める。</summary>
    public event EventHandler<DockItem>? CloseRequested;

    /// <summary>ロック中のタブを閉じようとした（閉じるボタン・中クリック・ダブルクリック）。受け手が知らせる。</summary>
    public event EventHandler<DockItem>? CloseBlocked;

    public DockLayout? LayoutOf(DockNode node) => Layouts.FirstOrDefault(l => l.Contains(node));

    public DockLayout? LayoutOf(DockItem item) => item.Group is { } g ? LayoutOf(g) : null;

    public DockHost? HostOf(DockLayout layout) => Hosts.FirstOrDefault(h => ReferenceEquals(h.Host.Layout, layout)).Host;

    public Window? WindowOf(DockItem item)
    {
        var layout = LayoutOf(item);
        return layout is null ? null : Hosts.FirstOrDefault(h => ReferenceEquals(h.Host.Layout, layout)).Window;
    }

    public void RequestClose(DockItem item)
    {
        if (item.IsLocked) CloseBlocked?.Invoke(this, item);
        else CloseRequested?.Invoke(this, item);
    }

    // ---- 反映 ----

    /// <summary>モデルを変えた後に呼ぶ。空になったフローティングウィンドウは閉じる。</summary>
    public void NotifyChanged()
    {
        foreach (var f in _floating.Where(f => f.Host.Layout.IsEmpty).ToList()) CloseFloatingSilently(f);
        foreach (var (_, host) in Hosts) host.Rebuild();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        UpdateFloatingTitles();
    }

    public void ReplaceMainLayout(DockLayout layout)
    {
        MainHost.Layout = layout;
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- タブの追加・削除・アクティブ化 ----

    public void AddItem(DockGroup group, DockItem item, int index = -1, bool activate = true)
    {
        DockOperations.AddTab(group, item, index, activate);
        NotifyChanged();
        if (activate) Activate(item, focus: false);
    }

    /// <summary>新しいグループとしてルートの端に足す。</summary>
    public DockGroup AddItemAtRoot(DockLayout layout, DockItem item, DockSide side, double ratio, bool activate = true)
    {
        var group = DockOperations.SplitRoot(layout, item, side, ratio);
        NotifyChanged();
        if (activate) Activate(item, focus: false);
        return group;
    }

    /// <summary>タブを木から外す（中身は破棄しない）。</summary>
    public void RemoveItem(DockItem item)
    {
        if (LayoutOf(item) is not { } layout) return;
        DockOperations.Remove(layout, item);
        NotifyChanged();
    }

    public void Activate(DockItem item, bool focus)
    {
        if (item.Group is not { } group) return;
        group.ActiveItem = item;
        _activeGroup = group;
        foreach (var (_, host) in Hosts) host.UpdateStates();
        ItemActivated?.Invoke(this, new DockItemActivatedEventArgs(item, focus));
        UpdateFloatingTitles();
    }

    /// <summary>フォーカス・クリックでアクティブなグループが変わった。</summary>
    public void SetActiveGroup(DockGroup group, bool fromFocus)
    {
        if (ReferenceEquals(_activeGroup, group)) return;
        _activeGroup = group;
        foreach (var (_, host) in Hosts) host.UpdateStates();
        if (group.ActiveItem is { } item) ItemActivated?.Invoke(this, new DockItemActivatedEventArgs(item, focus: false));
    }

    /// <summary>タブ・グループの表示（アクティブの印・枠）を描き直す（色などの設定が変わったとき）。</summary>
    public void RefreshStates()
    {
        foreach (var (_, host) in Hosts) host.UpdateStates();
    }

    // ---- 移動 ----

    /// <summary>ドロップ（ドラッグ・キャプチャから）。何も変わらなければ false。</summary>
    public bool Drop(DockItem item, DockDropTarget target, DockLayout? targetLayout, Point screenPoint)
    {
        if (LayoutOf(item) is not { } source) return false;
        try
        {
            if (target.Zone == DockZone.Float)
            {
                FloatAt(item, screenPoint);
                return true;
            }
            if (targetLayout is null || !Layouts.Contains(targetLayout)) return false;
            if (!DockOperations.Move(source, item, targetLayout, target)) return false;
            NotifyChanged();
            Activate(item, focus: true);
            // 別のウィンドウへ移したら、そのウィンドウを前面へ
            if (!ReferenceEquals(source, targetLayout) && WindowOf(item) is { IsActive: false, ShowActivated: true } w)
            {
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate();
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("タブの移動に失敗", ex);
            NotifyChanged();
            return false;
        }
    }

    /// <summary>タブを今のグループの横（右・下など）の新しいグループへ移す。同じグループにタブが 1 つしか無ければ false。</summary>
    public bool SplitItem(DockItem item, DockSide side)
    {
        if (item.Group is not { Items.Count: > 1 } group || LayoutOf(group) is not { } layout) return false;
        var zone = side switch
        {
            DockSide.Left => DockZone.Left,
            DockSide.Right => DockZone.Right,
            DockSide.Top => DockZone.Top,
            _ => DockZone.Bottom,
        };
        if (!DockOperations.Move(layout, item, layout, new DockDropTarget(zone, group))) return false;
        NotifyChanged();
        Activate(item, focus: true);
        return true;
    }

    /// <summary>スクリーン座標（物理ピクセル）の位置にフローティングウィンドウを作る。元がフローティングで 1 タブだけなら窓ごと動かす。</summary>
    public void FloatAt(DockItem item, Point screenPoint)
    {
        if (LayoutOf(item) is not { } source) return;
        var dip = ToDip(screenPoint);
        var floatingSource = _floating.FirstOrDefault(f => ReferenceEquals(f.Host.Layout, source));
        if (floatingSource is not null && source.Items.Count() == 1)
        {
            var moved = KeepReachable(new Rect(dip.X - 60, dip.Y - 12, floatingSource.ActualWidth, floatingSource.ActualHeight));
            floatingSource.Left = moved.Left;
            floatingSource.Top = moved.Top;
            // パネル項目のドラッグ（タグのタブ）ではまだアクティブでないことがある。タブのドラッグでは何も変わらない
            Activate(item, focus: true);
            if (floatingSource is { IsActive: false, ShowActivated: true })
            {
                if (floatingSource.WindowState == WindowState.Minimized) floatingSource.WindowState = WindowState.Normal;
                floatingSource.Activate();
            }
            return;
        }
        var size = SizeOf(item);
        Float(item, KeepReachable(new Rect(dip.X - 60, dip.Y - 12, size.Width, size.Height)));
    }

    /// <summary>タブだけのフローティングウィンドウを作る（bounds は DIP。null ならメインウィンドウの少し内側）。</summary>
    public FloatingDockWindow? Float(DockItem item, Rect? bounds = null)
    {
        if (LayoutOf(item) is not { } source) return null;
        var size = SizeOf(item);
        var rect = bounds ?? new Rect(_mainWindow.Left + 80, _mainWindow.Top + 80, size.Width, size.Height);
        var layout = DockOperations.Float(source, item);
        var window = OpenFloating(layout, rect);
        NotifyChanged();
        Activate(item, focus: true);
        return window;
    }

    /// <summary>レイアウトを持つフローティングウィンドウを開く（復元にも使う）。</summary>
    public FloatingDockWindow OpenFloating(DockLayout layout, Rect bounds)
    {
        var window = new FloatingDockWindow(this, layout)
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = Math.Max(240, bounds.Width),
            Height = Math.Max(160, bounds.Height),
            ShowActivated = _mainWindow.ShowActivated,
        };
        if (_mainWindow.IsLoaded) window.Owner = _mainWindow;
        _floating.Add(window);
        window.Closing += (_, _) => OnFloatingClosing(window);
        window.Closed += (_, _) => _floating.Remove(window);
        FloatingWindowOpened?.Invoke(this, window);
        window.Show();
        window.UpdateTitle();
        return window;
    }

    private Size SizeOf(DockItem item)
    {
        var group = item.Group is { } g ? HostOf(LayoutOf(g)!)?.ControlOf(g) : null;
        var w = group?.ActualWidth ?? 0;
        var h = group?.ActualHeight ?? 0;
        return new Size(w >= 240 ? w : 700, (h >= 160 ? h : 500) + WindowTitleBar.BarHeight);
    }

    private Point ToDip(Point screen)
    {
        var source = PresentationSource.FromVisual(_mainWindow);
        return source?.CompositionTarget?.TransformFromDevice.Transform(screen) ?? screen;
    }

    private void OnFloatingClosing(FloatingDockWindow window)
    {
        if (window.ClosingSilently || IsShuttingDown) return;
        // ユーザーが閉じた: 木から外してから、フォルダ・タグのタブは閉じ、パネルは非表示にする（受け手が判断）
        window.ClosingSilently = true;
        _floating.Remove(window);
        var items = window.Host.Layout.Items.ToList();
        foreach (var item in items) DockOperations.Remove(window.Host.Layout, item);
        foreach (var item in items) CloseRequested?.Invoke(this, item);
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CloseFloatingSilently(FloatingDockWindow window)
    {
        window.ClosingSilently = true;
        _floating.Remove(window);
        window.Close();
    }

    /// <summary>フローティングウィンドウを全部閉じ、中のタブを返す（レイアウトのリセット用。中身は破棄しない）。</summary>
    public List<DockItem> CloseAllFloating()
    {
        var items = new List<DockItem>();
        foreach (var f in _floating.ToList())
        {
            foreach (var item in f.Host.Layout.Items.ToList())
            {
                DockOperations.Remove(f.Host.Layout, item);
                items.Add(item);
            }
            CloseFloatingSilently(f);
        }
        return items;
    }

    public void UpdateFloatingTitles()
    {
        foreach (var f in _floating) f.UpdateTitle();
    }
}

/// <summary>フローティングウィンドウ（DESIGN 4.1）: メインと同じ見た目のタイトルバー（メニューなし）+ ドッキング領域。</summary>
internal sealed class FloatingDockWindow : Window
{
    private readonly WindowTitleBar _titleBar;

    public FloatingDockWindow(DockManager manager, DockLayout layout)
    {
        Manager = manager;
        Host = new DockHost(manager, layout);
        Title = "MiruDock";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 12;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "DockBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        _titleBar = new WindowTitleBar();
        var panel = new DockPanel();
        DockPanel.SetDock(_titleBar, Dock.Top);
        panel.Children.Add(_titleBar);
        panel.Children.Add(Host);
        var root = new Border { Child = panel };
        Content = root;
        _titleBar.Attach(this, root, allowMinimize: false);
        // システムメニュー・Win+↓ でも最小化しない（タスクバー・Alt+Tab に出ないので戻せなくなる）
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        };
        try
        {
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/MiruDock.ico"));
        }
        catch (Exception)
        {
            // アイコンが読めなくても開く
        }
    }

    public DockManager Manager { get; }

    public DockHost Host { get; }

    /// <summary>空になって閉じる・リセットで閉じる（中のタブを閉じない）。</summary>
    public bool ClosingSilently { get; set; }

    public void UpdateTitle()
    {
        var item = Host.Layout.Groups.FirstOrDefault(g => ReferenceEquals(g, Manager.ActiveGroup))?.ActiveItem
                   ?? Host.Layout.Groups.FirstOrDefault()?.ActiveItem;
        var text = item?.ToolTip ?? item?.Title ?? string.Empty;
        _titleBar.Title = text;
        Title = string.IsNullOrEmpty(text) ? "MiruDock" : $"{item?.Title} - MiruDock";
    }
}
