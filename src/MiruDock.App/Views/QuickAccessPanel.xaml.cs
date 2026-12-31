using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MiruDock.App.Services;
using MiruDock.App.ViewModels;
using MiruDock.App.Workspace;
using MiruDock.Core.Settings;
using MiruDock.Core.Text;
using MiruDock.Shell;

namespace MiruDock.App.Views;

/// <summary>パネルの 1 行（クイックアクセス・お気に入り・ドライブ）。toolTip が無ければツールチップはパス。</summary>
public sealed class LocationItem(string name, string path, string? detail, FavoriteFolder? favorite, string? toolTip = null) : ObservableBase
{
    private ImageSource? _icon;

    public string Name { get; } = name;
    public string Path { get; } = path;
    public string? Detail { get; } = detail;
    public FavoriteFolder? Favorite { get; } = favorite;
    public string ToolTipText { get; } = toolTip ?? path;

    public ImageSource? Icon
    {
        get => _icon;
        set => Set(ref _icon, value);
    }
}

/// <summary>
/// クイックアクセス パネル（DESIGN 4.8）。クイックアクセス / お気に入り / ドライブの 3 区分。
/// クリックで現在のタブを移動、中クリック・Ctrl+クリックで新しいタブ。
/// ドライブは WM_DEVICECHANGE と 5 秒ごとの確認で、変わったときだけ更新する。
/// </summary>
public partial class QuickAccessPanel : UserControl
{
    private const int WmDeviceChange = 0x0219;

    private readonly AppServices _services;
    private readonly ITabManager _tabs;
    private readonly ObservableCollection<LocationItem> _quick = [];
    private readonly ObservableCollection<LocationItem> _favorites = [];
    private readonly ObservableCollection<LocationItem> _drives = [];
    private readonly DispatcherTimer _driveTimer;
    private string _driveSignature = string.Empty;
    private bool _driveCheckRunning;
    private HwndSource? _hwndSource;

    public QuickAccessPanel(AppServices services, ITabManager tabs)
    {
        _services = services;
        _tabs = tabs;
        InitializeComponent();
        InitializeSections();
        AttachItemDrag();
        QuickList.ItemsSource = _quick;
        FavoriteList.ItemsSource = _favorites;
        DriveList.ItemsSource = _drives;

        _driveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _driveTimer.Tick += (_, _) => _ = RefreshDrivesAsync();

        _services.SettingsChanged += (_, _) => RefreshFavorites();
        RefreshFavorites();
        _ = LoadQuickAccessAsync();
        _ = RefreshDrivesAsync();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _driveTimer.Start();
        // パネルはフローティングで別ウィンドウに移ることがあるので、その都度ウィンドウのメッセージを購読し直す
        var source = PresentationSource.FromVisual(this) as HwndSource;
        if (!ReferenceEquals(source, _hwndSource))
        {
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = source;
            _hwndSource?.AddHook(WndProc);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // ドッキングの組み替え（グループの移動・別ウィンドウへの移動）では一度外れてすぐ戻るので、
        // 外れたままのときだけ止める（Loaded と Unloaded の順序に頼らない）
        Dispatcher.InvokeAsync(() =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource current)
            {
                if (!ReferenceEquals(current, _hwndSource)) OnLoaded(this, e);
                return;
            }
            _driveTimer.Stop();
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
        }, DispatcherPriority.Background);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange)
        {
            // 抜き差しの直後はドライブがまだ準備できていないことがあるので少し待つ
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(800);
                await RefreshDrivesAsync();
            });
        }
        return IntPtr.Zero;
    }

    // ---- 読み込み ----

    /// <summary>エクスプローラーのピン留め（取れなければ既知フォルダ）。変わったときだけ描き直す。</summary>
    private async Task LoadQuickAccessAsync()
    {
        if (_quickLoading || QuickSection.Visibility != Visibility.Visible) return;
        _quickLoading = true;
        try
        {
            var entries = await _services.KnownLocations.GetExplorerPinnedAsync();
            var signature = string.Join("\n", entries.Select(e => $"{e.Kind}|{e.Path}|{e.DisplayName}"));
            if (signature == _quickSignature) return;
            _quickSignature = signature;
            _quick.Clear();
            foreach (var e in entries) _quick.Add(WithIcon(new LocationItem(e.DisplayName, e.Path, null, null)));
            var fallback = entries.Count > 0 && entries.All(e => e.Kind != LocationKind.Pinned);
            QuickHeader.ToolTip = fallback
                ? "エクスプローラーのピン留めを取得できなかったため、既知のフォルダーを表示しています"
                : "エクスプローラーでピン留めしたフォルダー（アプリに戻るたびに読み直します）";
            QuickHint.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AppLog.Error("クイックアクセスの取得に失敗", ex);
        }
        finally
        {
            _quickLoading = false;
        }
    }

    private void RefreshFavorites()
    {
        var favorites = _services.Settings.Favorites;
        if (_favorites.Count == favorites.Count && _favorites.Select(f => f.Favorite).SequenceEqual(favorites)) return;
        _favorites.Clear();
        foreach (var f in favorites) _favorites.Add(WithIcon(new LocationItem(f.Name, f.Path, null, f)));
        FavoriteHint.Visibility = favorites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshDrivesAsync()
    {
        if (_driveCheckRunning) return;
        _driveCheckRunning = true;
        try
        {
            // ネットワークドライブの確認はブロックしうるので UI スレッド外で
            var drives = await Task.Run(() => _services.KnownLocations.GetDrives());
            var signature = string.Join("\n", drives.Select(d => $"{d.Path}|{d.DisplayName}|{d.Space}"));
            if (signature == _driveSignature) return;
            _driveSignature = signature;
            _drives.Clear();
            foreach (var d in drives) _drives.Add(WithIcon(DriveItem(d)));
        }
        catch (Exception ex)
        {
            AppLog.Error("ドライブの取得に失敗", ex);
        }
        finally
        {
            _driveCheckRunning = false;
        }
    }

    /// <summary>ドライブの行: 「C: ローカル ディスク」+ 右端に「788/931 GB」（使用量/全体）。ツールチップに詳しい内容（DESIGN 4.8）。</summary>
    internal static LocationItem DriveItem(LocationEntry d)
    {
        var name = DriveLabel.Build(d.Path, d.DisplayName);
        if (d.Space is not { } space) return new LocationItem(name, d.Path, null, null);
        var tip = $"{name}\n使用 {SizeFormatter.FormatShort(space.UsedBytes)} / 全体 {SizeFormatter.FormatShort(space.TotalBytes)}（空き {SizeFormatter.FormatShort(space.FreeBytes)}）";
        if (space.FileSystem is { } fs) tip += $"\nファイル システム: {fs}";
        tip += $"\n{d.Path}";
        return new LocationItem(name, d.Path, SizeFormatter.FormatUsedOfTotal(space.UsedBytes, space.TotalBytes), null, tip);
    }

    private LocationItem WithIcon(LocationItem item)
    {
        var cached = _services.Icons.TryGetCached(item.Path, true, IconSize.Small);
        if (cached is not null)
        {
            item.Icon = cached;
            return item;
        }
        _ = LoadIconAsync(item);
        return item;
    }

    private async Task LoadIconAsync(LocationItem item)
    {
        try
        {
            item.Icon = await _services.Icons.GetIconAsync(item.Path, true, IconSize.Small);
        }
        catch (Exception ex)
        {
            AppLog.Error($"アイコンの取得に失敗: {item.Path}", ex);
        }
    }

    // ---- 操作 ----

    private static LocationItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as LocationItem;

    private void OnRowLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var newTab = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        Open(item.Path, newTab, activate: true);
        e.Handled = true;
    }

    private void OnRowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || ItemOf(sender) is not { } item) return;
        Open(item.Path, newTab: true, activate: false);
        e.Handled = true;
    }

    /// <summary>
    /// 現在のタブで開く（タグのタブ・タブが無いときは新しいタブ。同じフォルダのタブがあればそれを使う。DESIGN 4.10）。
    /// newTab（中クリック・Ctrl+クリック・メニュー）は常に新しいタブ。
    /// </summary>
    private void Open(string path, bool newTab, bool activate)
    {
        if (newTab)
        {
            _tabs.OpenFolderTab(path, activate);
            return;
        }
        var active = _tabs.ActiveFolderView;
        if (active is null || active.ViewModel.Mode != ItemSourceKind.Folder)
        {
            _tabs.OpenOrReuseFolderTab(path, activate);
            return;
        }
        _ = active.NavigateTo(path);
        _tabs.ActivateTab(active);
        active.FocusList();
    }

    private void OnRowRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        e.Handled = true;
        var menu = BuildRowMenu(item);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    /// <summary>行の右クリックのメニュー（お気に入り・ドライブで共通。DESIGN 4.8）。</summary>
    internal ContextMenu BuildRowMenu(LocationItem item)
    {
        var menu = new ContextMenu();
        MenuItem Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }

        Add("開く", () => Open(item.Path, newTab: false, activate: true));
        Add("新しいタブで開く", () => Open(item.Path, newTab: true, activate: true));
        menu.Items.Add(new Separator());
        Add("パスをコピー", () => CopyPath(item.Path));
        if (item.Favorite is { } fav)
        {
            var index = _services.Settings.Favorites.IndexOf(fav);
            menu.Items.Add(new Separator());
            Add("名前の変更...", () => RenameFavorite(fav));
            Add("上へ", () => Favorites.Move(_services, fav, -1), index > 0);
            Add("下へ", () => Favorites.Move(_services, fav, +1), index >= 0 && index < _services.Settings.Favorites.Count - 1);
            Add("お気に入りから削除", () => Favorites.Remove(_services, fav));
        }
        else
        {
            Add("お気に入りに追加", () => Favorites.Add(_services, item.Path, _tabs.ActiveFolderView));
        }
        menu.Items.Add(new Separator());
        Add("エクスプローラーで開く", () => _services.Launcher.RevealInExplorer(item.Path));
        Add("ターミナルで開く", () => _services.Launcher.OpenTerminal(item.Path));
        menu.Items.Add(new Separator());
        Add("プロパティ", () => ShowProperties(item.Path));
        return menu;
    }

    /// <summary>エクスプローラーと同じプロパティの窓（一覧の右クリックと同じ処理）。</summary>
    private void ShowProperties(string path)
    {
        if (Window.GetWindow(this) is { } owner) _services.Launcher.ShowProperties(owner, [path]);
    }

    private void CopyPath(string path)
    {
        if (_tabs.ActiveFolderView is { } view)
        {
            view.CopyPaths([path]);
            return;
        }
        _services.Clipboard.SetText(path);
    }

    private void RenameFavorite(FavoriteFolder favorite)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var name = TextPromptDialog.Prompt(owner, "お気に入りの名前の変更", "名前", favorite.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        Favorites.Rename(_services, favorite, name.Trim());
    }
}
