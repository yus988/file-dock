using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Workspace;
using FileDock.Core.FileSystem;
using FileDock.Core.Paths;

namespace FileDock.App.Views;

/// <summary>
/// ブラウズビュー（タブ 1 つの中身）。状態は FolderViewModel、入力（キー・マウス・メニュー・D&amp;D・名前変更）はここで扱う。
/// 部分クラス: FolderView.Operations.cs（ファイル操作・パスコピー・タグ）、FolderView.ContextMenu.cs、FolderView.DragDrop.cs。
/// </summary>
public partial class FolderView : UserControl, IDisposable
{
    private static readonly TimeSpan TypeAheadReset = TimeSpan.FromSeconds(1);

    private readonly AppServices _services;
    private readonly ITabManager _tabs;
    private readonly Dictionary<GridViewColumn, (SortColumn Column, string Text)> _columnInfo = new();
    private readonly DispatcherTimer _loadingTimer;
    private Storyboard? _toastStoryboard;
    private bool _disposed;

    // Reset 前後の選択・スクロール位置の退避
    private List<FileItemViewModel>? _savedSelection;
    private bool _savedAllSelected;
    private FileItemViewModel? _savedTopItem;

    // 先頭文字ジャンプ
    private string _typeAhead = string.Empty;
    private DateTime _typeAheadAt;

    /// <param name="tabId">ワークスペース復元時は保存した Id。null なら新しく作る。</param>
    public FolderView(AppServices services, ITabManager tabs, string? tabId = null)
    {
        _services = services;
        _tabs = tabs;
        TabId = string.IsNullOrEmpty(tabId) ? Guid.NewGuid().ToString("N") : tabId;
        ViewModel = new FolderViewModel(services);
        DataContext = ViewModel;
        InitializeComponent();

        CrumbList.ItemsSource = ViewModel.Breadcrumbs;
        _columnInfo[NameColumn] = (SortColumn.Name, "名前");
        _columnInfo[DateColumn] = (SortColumn.Date, "更新日時");
        _columnInfo[TypeColumn] = (SortColumn.Type, "種類");
        _columnInfo[SizeColumn] = (SortColumn.Size, "サイズ");
        _columnInfo[TagsColumn] = (SortColumn.Tags, "タグ");
        InitializeListColumns();
        UpdateColumnHeaders();

        _loadingTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
        _loadingTimer.Tick += (_, _) =>
        {
            _loadingTimer.Stop();
            UpdateMessage();
        };

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.ToastRequested += (_, e) => ShowToast(e.Message, e.IsError);
        ViewModel.SelectionRequested += OnSelectionRequested;
        ViewModel.VisibleItemsResetting += OnVisibleItemsResetting;
        ViewModel.VisibleItemsReset += OnVisibleItemsReset;
        ViewModel.Navigated += OnNavigated;
        ViewModel.Breadcrumbs.CollectionChanged += (_, _) =>
            Dispatcher.InvokeAsync(() => CrumbScroller.ScrollToRightEnd(), DispatcherPriority.Loaded);
        ((INotifyCollectionChanged)ViewModel.Items).CollectionChanged += (_, _) =>
        {
            UpdateMessage();
            UpdatePruneButton();
        };

        _services.SettingsChanged += OnSettingsChanged;
        List.FontSize = _services.Settings.ListFontSize;

        List.SelectionChanged += OnListSelectionChanged;
        List.MouseDoubleClick += OnListMouseDoubleClick;
        List.PreviewTextInput += OnListTextInput;
        List.ContextMenuOpening += OnListContextMenuOpening;
        List.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnColumnHeaderClick));
        List.AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnListMouseDown), handledEventsToo: true);
        InitializeDragDrop();
        InitializeTagChips();
        InitializeViewModes();
        InitializeAutoScroll();
        InitializeGestures();
        InitializeClickRename();
        InteractiveResize.Ended += OnInteractiveResizeEnded;

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += OnPreviewMouseDownView;
        // 非表示のタブの中身は UI オートメーションの木に出さない（FileListAutomation.cs）。表示が変わったら子を数え直させる
        IsVisibleChanged += (_, _) => UIElementAutomationPeer.FromElement(this)?.ResetChildrenCache();
        UpdateNavigationButtons();
        UpdateWatchIndicator();
    }

    /// <summary>タブの Id（DockItem.Id）。workspace.json でタブと結びつける。</summary>
    public string TabId { get; }

    public FolderViewModel ViewModel { get; }

    public ITabManager Tabs => _tabs;

    private Window? OwnerWindow => Window.GetWindow(this) ?? Application.Current?.MainWindow;

    // ---- 公開操作（メニュー・パネル・タブから呼ぶ） ----

    public Task NavigateTo(string path, string? selectItem = null) => ViewModel.NavigateTo(path, selectItem);

    /// <summary>一覧にキーボードフォーカスを移す（選択項目、無ければ一覧自体）。</summary>
    public void FocusList()
    {
        var item = List.SelectedItem as FileItemViewModel ?? ViewModel.Items.FirstOrDefault();
        if (item is not null && FocusItem(item)) return;
        List.Focus();
    }

    /// <summary>
    /// タブの切替・移動用: スクロール位置を変えずに一覧へフォーカスを移す（DESIGN 4.1）。
    /// 選択項目が見えていればその項目、見えていなければ一覧自体にフォーカスし、フォーカスで動いたスクロールは戻す。
    /// </summary>
    public void FocusListKeepScroll()
    {
        if (ListScrollViewer is not { } sv)
        {
            FocusList();
            return;
        }
        var horizontal = sv.HorizontalOffset;
        var vertical = sv.VerticalOffset;
        var item = List.SelectedItem as FileItemViewModel ?? ViewModel.Items.FirstOrDefault();
        if (item is not null && List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem container && IsInViewport(container, sv))
            container.Focus();
        else
            Keyboard.Focus(List);
        Dispatcher.InvokeAsync(() =>
        {
            if (!sv.VerticalOffset.Equals(vertical)) sv.ScrollToVerticalOffset(vertical);
            if (!sv.HorizontalOffset.Equals(horizontal)) sv.ScrollToHorizontalOffset(horizontal);
        }, DispatcherPriority.Loaded);
    }

    private static bool IsInViewport(FrameworkElement element, ScrollViewer sv)
    {
        if (!element.IsVisible || !sv.IsAncestorOf(element)) return false;
        var bounds = element.TransformToAncestor(sv).TransformBounds(new Rect(element.RenderSize));
        return bounds.Top >= 0 && bounds.Bottom <= sv.ActualHeight;
    }

    public void BeginAddressEdit(string? text = null)
    {
        AddressBox.Text = text ?? ViewModel.CurrentPath ?? string.Empty;
        AddressBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        CrumbScroller.Visibility = Visibility.Hidden;
        AddressBox.Visibility = Visibility.Visible;
        Dispatcher.InvokeAsync(() =>
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    /// <summary>絞り込みの文字列を設定する（パネル・キャプチャから）。</summary>
    public void SetFilterText(string text)
    {
        FilterBox.Text = text;
        ViewModel.FilterText = text;
    }

    public void FocusFilter()
    {
        ExpandFilterBox(focus: false);
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    // ---- VM の変化 ----

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FolderViewModel.CanGoBack):
            case nameof(FolderViewModel.CanGoForward):
            case nameof(FolderViewModel.CanGoUp):
                UpdateNavigationButtons();
                break;
            case nameof(FolderViewModel.Mode):
                UpdateModeColumns();
                UpdateNavigationButtons();
                UpdatePruneButton();
                break;
            case nameof(FolderViewModel.SortColumn):
            case nameof(FolderViewModel.SortDescending):
                UpdateColumnHeaders();
                break;
            case nameof(FolderViewModel.IsLoading):
                if (ViewModel.IsLoading) _loadingTimer.Start();
                else _loadingTimer.Stop();
                UpdateMessage();
                break;
            case nameof(FolderViewModel.ErrorMessage):
                UpdateMessage();
                break;
            case nameof(FolderViewModel.WatchStatusText):
                UpdateWatchIndicator();
                break;
        }
    }

    private void OnNavigated(object? sender, EventArgs e)
    {
        _typeAhead = string.Empty;
        ResetListScroll();
        EndAddressEdit();
        AddressBorder.SetResourceReference(Border.BorderBrushProperty, "ChromeBorderBrush");

        // 別の場所へ移ったら絞り込み（文字列・タグ）を外す。同じ場所の読み直し（F5 など）では保つ
        var location = (object?)ViewModel.CurrentPath ?? ViewModel.Source;
        var moved = _lastLocation is not null && !SameLocation(_lastLocation, location);
        _lastLocation = location;
        if (moved && (ViewModel.FilterText.Length > 0 || ViewModel.TagFilter.Count > 0))
        {
            SetFilterText(string.Empty);
            SetTagFilter([]);
        }
    }

    private object? _lastLocation;

    /// <summary>
    /// 読み込みを始めたら（一覧を空にした直後）、スクロール位置を先頭へ戻す。
    /// 前の一覧の位置のまま新しい項目を入れて ScrollIntoView すると、VirtualizingStackPanel が行の生成と破棄を
    /// 繰り返して UI スレッドを数十秒止める（スクロールした一覧から別のフォルダへ移ったとき。マウスを動かすまで一覧が出ない）。
    /// ScrollViewer.ScrollToHome は次のレイアウトまで待たされるので、パネル（IScrollInfo）の位置をその場で変える。
    /// </summary>
    private void ResetListScroll()
    {
        if (FindDescendant<VirtualizingPanel>(List) is not IScrollInfo info) return;
        info.SetVerticalOffset(0);
        info.SetHorizontalOffset(0);
    }

    private static bool SameLocation(object a, object? b) => (a, b) switch
    {
        (string p, string q) => PathUtil.PathEquals(p, q),
        (TagItemSource s, TagItemSource t) => s.TagId == t.TagId,
        _ => ReferenceEquals(a, b),
    };

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = ViewModel.CanGoBack;
        ForwardButton.IsEnabled = ViewModel.CanGoForward;
        UpButton.IsEnabled = ViewModel.CanGoUp;
        var folderMode = ViewModel.Mode == ItemSourceKind.Folder;
        CopyPathButton.IsEnabled = folderMode;
        CollectionLabel.Visibility = folderMode ? Visibility.Collapsed : Visibility.Visible;
        AddressBorder.Cursor = folderMode ? Cursors.IBeam : Cursors.Arrow;
    }

    // 場所の列はタグのタブでだけ出す（FolderView.Columns.cs）
    private void UpdateModeColumns() => ApplyListColumns();

    private void UpdateColumnHeaders()
    {
        // 見出しはデータ（ColumnHeaderContent）にしてテンプレートで描く（文字の上を押しても列のドラッグが始まるように）
        foreach (var (col, info) in _columnInfo)
        {
            var glyph = ColumnHeaderContent.GlyphFor(info.Column, ViewModel.SortColumn, ViewModel.SortDescending);
            if (col.Header is ColumnHeaderContent current && current.Text == info.Text && current.SortGlyph == glyph) continue;
            col.Header = new ColumnHeaderContent(info.Text, glyph, info.Column, 0);
        }
        UpdateSortBar();
    }

    private void UpdateMessage()
    {
        string? text = null;
        var glyph = string.Empty;
        if (ViewModel.ErrorMessage is { } err)
        {
            text = err;
            glyph = "";
        }
        else if (ViewModel.IsLoading)
        {
            if (!_loadingTimer.IsEnabled)
            {
                text = "読み込み中…";
                glyph = "";
            }
        }
        else if (ViewModel.Items.Count == 0)
        {
            text = ViewModel.FilterText.Length > 0 || ViewModel.TagFilter.Count > 0
                ? "条件に一致する項目はありません。"
                : ViewModel.Mode == ItemSourceKind.Folder ? "このフォルダーは空です。" : "項目はありません。";
        }

        if (text is null)
        {
            MessagePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            MessageText.Text = text;
            MessageGlyph.Text = glyph;
            MessageGlyph.Visibility = glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            MessagePanel.Visibility = Visibility.Visible;
        }
        List.Visibility = ViewModel.ErrorMessage is null ? Visibility.Visible : Visibility.Hidden;
    }

    private void UpdateWatchIndicator()
    {
        WatchDot.Fill = ViewModel.WatchStatusText switch
        {
            "自動更新" => new SolidColorBrush(Color.FromRgb(0x32, 0xB0, 0x4B)),
            "ポーリング" => new SolidColorBrush(Color.FromRgb(0xE0, 0x9A, 0x10)),
            "" => Brushes.Transparent,
            _ => new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0)),
        };
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        List.FontSize = _services.Settings.ListFontSize;
    }

    // ---- 選択 ----

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel.SetSelection(List.SelectedItems.Cast<FileItemViewModel>().ToList());
    }

    private IReadOnlyList<FileItemViewModel> SelectedItems => List.SelectedItems.Cast<FileItemViewModel>().ToList();

    private void OnSelectionRequested(object? sender, SelectionRequestEventArgs e)
    {
        if (e.Items.Count == 0)
        {
            if (List.Items.Count > 0) List.ScrollIntoView(List.Items[0]);
            if (e.Focus && ShouldTakeFocus) List.Focus();
            return;
        }
        SelectOnly(e.Items);
        var first = e.Items[0];
        List.ScrollIntoView(first);
        if (e.BeginRename)
        {
            Dispatcher.InvokeAsync(() => BeginRename(first), DispatcherPriority.Background);
        }
        else if (e.Focus && ShouldTakeFocus)
        {
            // 待つ間に別のペインへ移っていたら取らない
            Dispatcher.InvokeAsync(() =>
            {
                if (ShouldTakeFocus) FocusItem(first);
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>読み込み後にフォーカスを取ってよいか（アクティブなタブで、別の入力欄を編集中でないとき）。</summary>
    private bool ShouldTakeFocus =>
        IsVisible && ReferenceEquals(_tabs.ActiveFolderView, this) && Keyboard.FocusedElement is not TextBox;

    private void SelectOnly(IReadOnlyList<FileItemViewModel> items)
    {
        if (items.Count > 1)
        {
            // 一覧にある項目だけを 1 回でまとめて選ぶ（1 件ずつ足すと、選択の変化の通知が件数ぶん出る）
            var present = new HashSet<object>(List.Items.Cast<object>());
            var wanted = items.Where(present.Contains).ToList();
            // 並べ替えの Reset では選択が残る。同じなら触らない（選び直しは選択数の 2 乗の時間がかかる）
            if (wanted.Count == List.SelectedItems.Count && List.SelectedItems.Cast<object>().ToHashSet().SetEquals(wanted)) return;
            if (List.SelectedItems.Count > 0) List.UnselectAll();
            List.SelectRange(wanted);
            return;
        }
        List.SelectedItems.Clear();
        foreach (var i in items)
        {
            if (List.Items.Contains(i)) List.SelectedItems.Add(i);
        }
    }

    private bool FocusItem(FileItemViewModel item)
    {
        if (List.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem container)
        {
            List.ScrollIntoView(item);
            List.UpdateLayout();
            container = (ListViewItem)List.ItemContainerGenerator.ContainerFromItem(item);
            if (container is null) return false;
        }
        return container.Focus();
    }

    private ScrollViewer? ListScrollViewer => FindDescendant<ScrollViewer>(List);

    private void OnVisibleItemsResetting(object? sender, EventArgs e)
    {
        _savedSelection = SelectedItems.ToList();
        _savedAllSelected = _savedSelection.Count > 0 && _savedSelection.Count == List.Items.Count;
        _savedTopItem = IconModeTopItem();
        if (IsIconMode) return;
        if (ListScrollViewer is { } sv && List.Items.Count > 0)
        {
            var index = (int)Math.Clamp(sv.VerticalOffset, 0, List.Items.Count - 1);
            _savedTopItem = List.Items[index] as FileItemViewModel;
        }
    }

    private void OnVisibleItemsReset(object? sender, VisibleItemsResetEventArgs e)
    {
        var selection = _savedSelection;
        _savedSelection = null;
        if (selection is null || List.Items.Count == 0) return;
        if (_savedAllSelected && selection.Count >= List.Items.Count)
        {
            List.SelectAll();
        }
        else if (selection.Count > 0)
        {
            SelectOnly(selection);
        }

        // ユーザーの並べ替え: 選択は保つが、選択へはスクロールせず先頭を出す（DESIGN 4.3）
        var top = e.ScrollToTop ? List.Items[0] as FileItemViewModel : _savedTopItem;
        _savedTopItem = null;
        Dispatcher.InvokeAsync(() =>
        {
            if (RestoreIconModeTop(top)) return;
            if (ListScrollViewer is not { } sv) return;
            var index = top is null ? -1 : List.Items.IndexOf(top);
            if (index >= 0) sv.ScrollToVerticalOffset(index);
            else if (List.SelectedItem is { } s) List.ScrollIntoView(s);
        }, DispatcherPriority.Loaded);
    }

    // ---- キーボード ----

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = RealKey(e);
        // 名前の変更中なのに入力欄の外にフォーカスがある（メニュー・ウィンドウの切り替えの後など）: キーを一覧の操作
        // （Backspace で上の階層へ など）にせず、入力欄へフォーカスを戻す
        if (_renamingItem is { IsRenaming: true } && e.OriginalSource is not TextBox && RefocusRenameBox())
        {
            e.Handled = true;
            return;
        }
        var mods = Keyboard.Modifiers;
        var ctrl = mods == ModifierKeys.Control;
        var ctrlShift = mods == (ModifierKeys.Control | ModifierKeys.Shift);
        var alt = mods == ModifierKeys.Alt;
        var inText = e.OriginalSource is TextBox;

        // どこにフォーカスがあっても効くキー
        switch (key)
        {
            case Key.Left when alt:
                ViewModel.GoBack();
                e.Handled = true;
                return;
            case Key.Right when alt:
                ViewModel.GoForward();
                e.Handled = true;
                return;
            case Key.Up when alt:
                ViewModel.GoUp();
                e.Handled = true;
                return;
            case Key.L when ctrl:
            case Key.D when alt:
            case Key.F4 when mods == ModifierKeys.None:
                if (ViewModel.Mode == ItemSourceKind.Folder) BeginAddressEdit();
                e.Handled = true;
                return;
            case Key.F when ctrl:
            case Key.F3 when mods == ModifierKeys.None:
                FocusFilter();
                e.Handled = true;
                return;
            case Key.F5 when mods == ModifierKeys.None:
                ViewModel.Refresh();
                e.Handled = true;
                return;
            case Key.C when ctrlShift:
                CopySelectionOrFolderPath();
                e.Handled = true;
                return;
            case Key.G when ctrlShift:
                GoToClipboardPath();
                e.Handled = true;
                return;
            case Key.H when ctrl:
                _services.ToggleHiddenFiles();
                ShowToast(_services.Settings.ShowHiddenFiles ? "隠しファイルを表示します" : "隠しファイルを表示しません");
                e.Handled = true;
                return;
            case Key.T when ctrl:
                OpenNewTabFromHere();
                e.Handled = true;
                return;
            case Key.W when ctrl:
                _tabs.RequestCloseTab(this);
                e.Handled = true;
                return;
            case Key.Tab when ctrl || ctrlShift:
                // 通常はウィンドウ（MainWindow の PreviewKeyDown。フローティングにも配線）が先に処理する
                _tabs.SelectAdjacentTab(this, forward: ctrl);
                e.Handled = true;
                return;
            case Key.T when ctrlShift:
                _tabs.ReopenClosedTab();
                e.Handled = true;
                return;
            case Key.N when ctrlShift:
                if (!inText)
                {
                    CreateNewFolder();
                    e.Handled = true;
                }
                return;
        }

        if (inText) return;

        // 一覧のキー
        switch (key)
        {
            case Key.Back when mods == ModifierKeys.None:
                ViewModel.GoUp();
                e.Handled = true;
                break;
            case Key.Space when mods == ModifierKeys.None && _services.Settings.QuickLookOnSpace
                                && !IsTypeAheadActive(_typeAhead, _typeAheadAt, DateTime.UtcNow):
                // クイックルック（DESIGN 4.15）。押し続けた繰り返しは捨てる（閉じた直後に一覧の選択を動かさない）
                if (e.IsRepeat)
                {
                    e.Handled = true;
                }
                else if (QuickLookTarget is not null)
                {
                    QuickLookHub.RequestOpen(this);
                    e.Handled = true;
                }
                break;
            case Key.Enter when alt:
                // プロパティ（エクスプローラーと同じ。未選択なら今のフォルダー）
                ShowPropertiesForSelection();
                e.Handled = true;
                break;
            case Key.Enter when mods == ModifierKeys.None || ctrl:
                OpenSelection(newTab: ctrl);
                e.Handled = true;
                break;
            case Key.Delete when mods == ModifierKeys.None || mods == ModifierKeys.Shift:
                DeleteSelection(permanent: mods == ModifierKeys.Shift);
                e.Handled = true;
                break;
            case Key.D when ctrl:
                // エクスプローラーと同じく、ごみ箱へ
                DeleteSelection(permanent: false);
                e.Handled = true;
                break;
            case Key.F2 when mods == ModifierKeys.None:
                if (List.SelectedItem is FileItemViewModel item) BeginRename(item);
                e.Handled = true;
                break;
            case Key.C when ctrl:
                CopyFilesToClipboard(cut: false);
                e.Handled = true;
                break;
            case Key.X when ctrl:
                CopyFilesToClipboard(cut: true);
                e.Handled = true;
                break;
            case Key.V when ctrl:
                PasteFiles(ViewModel.CurrentPath);
                e.Handled = true;
                break;
            case Key.A when ctrl:
                List.SelectAll();
                e.Handled = true;
                break;
            case Key.Z when ctrl:
                _ = UndoAsync(redo: false);
                e.Handled = true;
                break;
            case Key.Y when ctrl:
                _ = UndoAsync(redo: true);
                e.Handled = true;
                break;
            case >= Key.D0 and <= Key.D9 when ctrl:
                HandleTagKey(key - Key.D0);
                e.Handled = true;
                break;
            case >= Key.NumPad0 and <= Key.NumPad9 when ctrl:
                HandleTagKey(key - Key.NumPad0);
                e.Handled = true;
                break;
            case Key.Apps:
            case Key.F10 when mods == ModifierKeys.Shift:
                ShowContextMenuForKeyboard();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// 押されたキー。Alt との組み合わせは SystemKey、日本語入力（IME）がオンのときは ImeProcessedKey に本当のキーが入る
    /// （IME がオンのままだと Ctrl+Shift+N などが ImeProcessed になって効かない）。
    /// </summary>
    internal static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        _ => e.Key,
    };

    /// <summary>元に戻す / やり直す（アプリ全体の最後の操作。エクスプローラーと同じ）。</summary>
    private async Task UndoAsync(bool redo)
    {
        if (OwnerWindow is not { } w) return;
        var undo = _services.Undo;
        if (!(redo ? undo.CanRedo : undo.CanUndo))
        {
            ShowToast(redo ? "やり直す操作がありません" : "元に戻す操作がありません");
            return;
        }
        var (label, error) = redo ? await undo.RedoAsync(w) : await undo.UndoAsync(w);
        if (label is not null) ShowToast(redo ? $"やり直しました（{label}）" : $"元に戻しました（{label}）");
        if (error is not null) ShowToast(error, isError: true);
    }

    private void ShowPropertiesForSelection()
    {
        if (OwnerWindow is not { } w) return;
        var paths = SelectedItems.Where(i => !i.IsMissing).Select(i => i.FullPath).ToList();
        if (paths.Count == 0 && ViewModel.CurrentPath is { } folder) paths.Add(folder);
        if (paths.Count > 0) _services.Launcher.ShowProperties(w, paths);
    }

    private void OnListTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.OriginalSource is TextBox || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        // 日本語入力がオンのままだと Space がキーではなく空白の文字（全角を含む）として届くことがある。頭文字の入力中でなければクイックルック
        if (e.Text is " " or "\u3000" && _services.Settings.QuickLookOnSpace && !IsTypeAheadActive(_typeAhead, _typeAheadAt, DateTime.UtcNow))
        {
            if (QuickLookTarget is not null) QuickLookHub.RequestOpen(this);
            e.Handled = true;
            return;
        }

        var now = DateTime.UtcNow;
        var sameCharRepeat = false;
        if (now - _typeAheadAt > TypeAheadReset) _typeAhead = string.Empty;
        _typeAheadAt = now;
        if (_typeAhead.Length == 1 && string.Equals(_typeAhead, e.Text, StringComparison.OrdinalIgnoreCase)) sameCharRepeat = true;
        else _typeAhead += e.Text;

        var items = ViewModel.Items;
        if (items.Count == 0) return;
        var start = List.SelectedIndex;
        // 同じ文字の連打は次の一致へ、文字列の続きは今の項目から探す
        var offset = sameCharRepeat || _typeAhead.Length == 1 ? 1 : 0;
        if (start < 0)
        {
            start = 0;
            offset = 0;
        }
        for (var n = 0; n < items.Count; n++)
        {
            var i = (start + offset + n) % items.Count;
            if (items[i].DisplayName.StartsWith(_typeAhead, StringComparison.CurrentCultureIgnoreCase))
            {
                SelectOnly([items[i]]);
                List.ScrollIntoView(items[i]);
                FocusItem(items[i]);
                break;
            }
        }
        e.Handled = true;
    }

    // ---- マウス ----

    private void OnPreviewMouseDownView(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1)
        {
            ViewModel.GoBack();
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2)
        {
            ViewModel.GoForward();
            e.Handled = true;
        }
    }

    private void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 名前の上の中ボタンは新しいタブで開く。それ以外は自動スクロール（FolderView.AutoScroll.cs）
        if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not DependencyObject d || !IsNameHit(d)) return;
        if (ItemFromSource(d) is { } item)
        {
            var folder = ResolveFolderTarget(item);
            if (folder is not null) _tabs.OpenFolderTab(folder, activate: false);
            e.Handled = true;
        }
    }

    private void OnListMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (ItemFromSource(e.OriginalSource) is not { } item) return;
        // 詳細表示では名前の列のダブルクリックだけで開く（ほかの列は空き部分として上の階層へ）
        if (e.OriginalSource is DependencyObject d && !IsNameHit(d)) return;
        Open(item, newTab: Keyboard.Modifiers == ModifierKeys.Control);
        e.Handled = true;
    }

    private FileItemViewModel? ItemFromSource(object? source)
    {
        if (source is not DependencyObject d) return null;
        if (FindAncestor<GridViewColumnHeader>(d) is not null || FindAncestor<ScrollBar>(d) is not null) return null;
        return ItemsControl.ContainerFromElement(List, d) is ListViewItem c ? c.DataContext as FileItemViewModel : null;
    }

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader { Column: { } col, Role: not GridViewColumnHeaderRole.Padding }
            && _columnInfo.TryGetValue(col, out var info))
        {
            ViewModel.SortBy(info.Column);
        }
    }

    // ---- 開く ----

    /// <summary>フォルダ、またはフォルダへのショートカットなら移動先のフォルダ。それ以外は null。</summary>
    private string? ResolveFolderTarget(FileItemViewModel item)
    {
        if (item.IsMissing) return null;
        if (item.IsDirectory) return item.FullPath;
        if (string.Equals(Path.GetExtension(item.Name), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = _services.Launcher.TryResolveShortcut(item.FullPath, out var isDirectory);
            if (target is null) return null;
            // ネットワーク上の参照先は、止まっているサーバーで UI を固めないよう、リンクに記録された属性で決める
            // （無くなっていれば、開いたタブの読み込みエラーとして知らせる）
            if (PathUtil.IsNetworkPath(target)) return isDirectory == true ? target : null;
            if (Directory.Exists(target)) return target;
        }
        return null;
    }

    private void Open(FileItemViewModel item, bool newTab)
    {
        if (item.IsMissing)
        {
            ShowToast("項目が見つかりません", isError: true);
            return;
        }
        var folder = ResolveFolderTarget(item);
        if (folder is not null)
        {
            // 新しいタブの明示（Ctrl）は常に新しいタブ。タグのタブからは同じフォルダのタブがあればそれを使う（DESIGN 4.10）
            if (newTab) _tabs.OpenFolderTab(folder, activate: ViewModel.Mode != ItemSourceKind.Folder);
            else if (ViewModel.Mode != ItemSourceKind.Folder) _tabs.OpenOrReuseFolderTab(folder);
            else _ = ViewModel.NavigateTo(folder);
            return;
        }
        if (OwnerWindow is not { } w) return;
        if (FolderViewLaunch.ShouldUse(ViewModel.Mode, item.FullPath) && ViewModel.CurrentPath is { } current)
        {
            // 画像・動画・音声はエクスプローラーの一覧から開いたときと同じ形で開く（フォト等で一覧の並びの前後へ移れるように）
            var view = FolderViewLaunch.CreateInfo(current, ViewModel.Items.Select(i => i.FullPath).ToArray(), item.FullPath,
                ViewModel.SortColumn, ViewModel.SortDescending);
            if (_services.Launcher.TryOpenFromFolderView(w, item.FullPath, view, out var failure)) return;
            AppLog.Info($"一覧から開いた形で開けなかったため ShellExecuteEx で開く（{failure}）: {item.FullPath}");
        }
        _services.Launcher.Open(w, item.FullPath);
    }

    private void OpenSelection(bool newTab)
    {
        var sel = SelectedItems;
        if (sel.Count == 0) return;
        if (sel.Count == 1)
        {
            Open(sel[0], newTab);
            return;
        }
        foreach (var item in sel.Take(32))
        {
            var folder = ResolveFolderTarget(item);
            // 複数のフォルダを一度に開く: Ctrl+Enter は新しいタブ、Enter は同じフォルダのタブがあればそれを使う（DESIGN 4.10）
            if (folder is not null && newTab) _tabs.OpenFolderTab(folder, activate: false);
            else if (folder is not null) _tabs.OpenOrReuseFolderTab(folder, activate: false);
            else if (!item.IsMissing && OwnerWindow is { } w) _services.Launcher.Open(w, item.FullPath);
        }
    }

    // ---- ツールバー ----

    private void OnBackClick(object sender, RoutedEventArgs e) => ViewModel.GoBack();
    private void OnForwardClick(object sender, RoutedEventArgs e) => ViewModel.GoForward();
    private void OnUpClick(object sender, RoutedEventArgs e) => ViewModel.GoUp();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => ViewModel.Refresh();

    private void OnCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentPath is { } p) CopyPaths([p]);
    }

    private void OnGoToClipboardClick(object sender, RoutedEventArgs e) => GoToClipboardPath();

    // ---- アドレスバー ----

    private void OnAddressAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (AddressBox.IsVisible || ViewModel.Mode != ItemSourceKind.Folder) return;
        BeginAddressEdit();
        e.Handled = true;
    }

    private void EndAddressEdit()
    {
        if (!AddressBox.IsVisible) return;
        AddressBox.Visibility = Visibility.Collapsed;
        CrumbScroller.Visibility = Visibility.Visible;
        AddressBorder.SetResourceReference(Border.BorderBrushProperty, "ChromeBorderBrush");
        Dispatcher.InvokeAsync(() => CrumbScroller.ScrollToRightEnd(), DispatcherPriority.Loaded);
    }

    private void OnAddressBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitAddress();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndAddressEdit();
            FocusList();
            e.Handled = true;
        }
    }

    private void OnAddressBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 編集をやめた（入力は捨てる）
        EndAddressEdit();
    }

    private void OnAddressBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (AddressBox.IsVisible) AddressBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
    }

    private void CommitAddress()
    {
        var text = AddressBox.Text;
        if (!PathInput.TryParse(text, out var target, _services.ResolveShellPath))
        {
            AddressBorder.BorderBrush = Brushes.IndianRed;
            ShowToast("パスを解釈できませんでした", isError: true);
            return;
        }
        var requested = PathInput.Normalize(text, _services.ResolveShellPath);
        EndAddressEdit();
        NavigateToTarget(target, requested);
        FocusList();
    }

    /// <summary>PathInput の結果へ移動する。存在しないパスで祖先へ移動したときは知らせる。</summary>
    private void NavigateToTarget(PathTarget target, string? requested)
    {
        if (requested is not null && target.ItemToSelect is null && !PathUtil.PathEquals(requested, target.FolderPath))
            ShowToast($"見つからないため、{PathUtil.GetDisplayName(target.FolderPath)} を開きました", isError: true);

        if (ViewModel.Mode == ItemSourceKind.Folder) _ = ViewModel.NavigateTo(target.FolderPath, target.ItemToSelect);
        else _tabs.OpenOrReuseFolderTab(target.FolderPath, activate: true, target.ItemToSelect);
    }

    private void OnCrumbClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path }) _ = ViewModel.NavigateTo(path);
    }

    private void OnCrumbRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path }) CopyPaths([path]);
        e.Handled = true;
    }

    // ---- 絞り込み ----

    private void OnFilterBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FilterBox.Text = string.Empty;
            ViewModel.FilterText = string.Empty;
            FocusList();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Down)
        {
            FocusList();
            e.Handled = true;
        }
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        FilterPlaceholder.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
    }

    // ---- トースト ----

    /// <summary>一覧の下中央に約 2 秒出す（既存の要素を動かさない）。</summary>
    public void ShowToast(string message, bool isError = false)
    {
        ToastText.Text = message;
        ToastGlyph.Text = isError ? "" : "";
        ToastGlyph.Foreground = isError
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80))
            : new SolidColorBrush(Color.FromRgb(0x7F, 0xD1, 0x8B));

        _toastStoryboard?.Stop(Toast);
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(isError ? 2800 : 2000))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(isError ? 3100 : 2300))));
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        _toastStoryboard = new Storyboard();
        _toastStoryboard.Children.Add(fade);
        _toastStoryboard.Begin(Toast, isControllable: true);
    }

    // ---- ユーティリティ ----

    internal static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    internal static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FolderViewAutomationPeer(this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        InteractiveResize.Ended -= OnInteractiveResizeEnded;
        _services.SettingsChanged -= OnSettingsChanged;
        _services.SettingsChanged -= OnSettingsChangedViewMode;
        DisposeListColumns();
        _services.Tags.Changed -= OnTagChipsTagsChanged;
        _loadingTimer.Stop();
        ViewModel.Dispose();
    }
}
