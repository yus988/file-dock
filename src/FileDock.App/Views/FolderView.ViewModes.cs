using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Settings;

namespace FileDock.App.Views;

/// <summary>
/// 表示モード（詳細 / タイル / アイコン、DESIGN 4.3.1）、空き部分のダブルクリック、狭い幅の絞り込みボックス（DESIGN 4.3）。
/// 一覧は同じ ListView のまま、詳細は GridView、それ以外は VirtualizingWrapPanel + セルのテンプレートに切り替える
/// （選択・右クリック・D&amp;D・名前変更・型ナビゲーションの処理をそのまま使うため）。
/// </summary>
public partial class FolderView
{
    private static FolderViewTemplates? _templates;
    private static FolderViewTemplates Templates => _templates ??= new FolderViewTemplates();

    private ViewMode _viewMode = ViewMode.Details;
    private ViewMode _tagViewMode = ViewMode.Details;
    private ItemsPanelTemplate? _detailsPanel;
    private Style? _detailsContainerStyle;
    private VirtualizingWrapPanel? _wrapPanel;
    private int _wheelAccumulator;
    // アイコン表示のキー操作: 範囲選択の起点と、最後にキーで移った項目（フォーカスが取れないときの現在位置）
    private FileItemViewModel? _iconAnchor;
    private FileItemViewModel? _iconCurrent;
    // セルの大きさを決めたときの一覧のフォントサイズ
    private double _cellFontSize;

    // 絞り込みボックス
    private FilterBoxStage _filterStage = FilterBoxStage.Wide;
    private bool _filterExpanded;

    /// <summary>今の表示モード。</summary>
    public ViewMode ViewMode => _viewMode;

    /// <summary>タグのタブの表示モード（workspace.json に保存する）。フォルダのタブでは null（フォルダごとに記憶する）。</summary>
    public ViewMode? TabViewModeForSave => ViewModel.Source is TagItemSource ? _tagViewMode : null;

    private bool IsIconMode => _viewMode != ViewMode.Details;

    private void InitializeViewModes()
    {
        _tagViewMode = _services.Settings.DefaultViewMode;
        _detailsPanel = List.ItemsPanel;
        _detailsContainerStyle = List.ItemContainerStyle;

        ViewModel.Navigated += OnNavigatedViewMode;
        ViewModel.PropertyChanged += OnViewModelPropertyChangedViewMode;
        ViewModel.VisibleItemsReset += (_, _) => UpdateFilterIndicator();
        List.MouseDoubleClick += OnListBackgroundDoubleClick;
        // 詳細表示では名前の列だけを項目として扱う（日時・種類などの列のクリックは空き部分と同じ。DESIGN 4.3）
        List.PreviewMouseLeftButtonDown += OnListPreviewOutsideNameDown;
        // 右ボタンも同じ（行を選ばない。メニューは背景のもの）
        List.PreviewMouseRightButtonDown += OnListPreviewOutsideNameRightDown;
        // クリックした項目を範囲選択の起点にする（Shift なしのクリック）
        List.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 && ItemFromSource(e.OriginalSource) is { } clicked)
                _iconAnchor = _iconCurrent = clicked;
        }), handledEventsToo: true);
        List.PreviewMouseWheel += OnListPreviewMouseWheelViewMode;
        PreviewKeyDown += OnPreviewKeyDownViewMode;
        _services.SettingsChanged += OnSettingsChangedViewMode;

        FilterBox.GotKeyboardFocus += (_, _) => UpdateFilterIndicator();
        // 文字が入っている間は広げたまま（パネル・キャプチャからの設定も含む）
        FilterBox.TextChanged += (_, _) =>
        {
            if (FilterBox.Text.Length > 0) ExpandFilterBox(focus: false);
            else if (!FilterBox.IsKeyboardFocusWithin && _filterExpanded)
            {
                _filterExpanded = false;
                ApplyFilterStage();
            }
            UpdateFilterIndicator();
        };
        FilterBox.LostKeyboardFocus += OnFilterBoxLostFocusViewMode;
        FilterButton.Click += (_, _) => ExpandFilterBox(focus: true);
        ViewModeButton.Click += OnViewModeButtonClick;
        UpdateViewModeButton();
    }

    // ---- 表示モードの決定と記憶 ----

    private void OnNavigatedViewMode(object? sender, EventArgs e) => ApplyViewMode(ResolveViewMode());

    /// <summary>フォルダは記憶したモード（無ければ既定）、タグのタブはタブごとのモード。</summary>
    private ViewMode ResolveViewMode()
    {
        if (ViewModel.Source is TagItemSource) return _tagViewMode;
        if (ViewModel.CurrentPath is { } path && FolderViewModes.For(_services).Get(path) is { } remembered) return remembered;
        return _services.Settings.DefaultViewMode;
    }

    /// <summary>表示モードを変えて記憶する（フォルダならフォルダごと、タグのタブならタブごと）。</summary>
    public void SetViewMode(ViewMode mode)
    {
        if (ViewModel.Source is TagItemSource)
        {
            _tagViewMode = mode;
        }
        else if (ViewModel.CurrentPath is { } path)
        {
            var store = FolderViewModes.For(_services);
            store.Set(path, mode);
            if (store.LastSaveError is { } ex) AppLog.Error("folderviews.json の保存に失敗", ex);
        }
        ApplyViewMode(mode);
    }

    /// <summary>workspace.json から復元したタグのタブの表示モード。</summary>
    public void RestoreTabViewMode(ViewMode? mode)
    {
        _tagViewMode = mode is { } m && Enum.IsDefined(m) ? m : _services.Settings.DefaultViewMode;
        if (ViewModel.Source is TagItemSource) ApplyViewMode(_tagViewMode);
    }

    private void OnSettingsChangedViewMode(object? sender, EventArgs e)
    {
        // 既定のモードの変更は、記憶の無いフォルダにすぐ反映する。フォントサイズはセルの大きさに効く
        var mode = ResolveViewMode();
        if (mode != _viewMode) ApplyViewMode(mode);
        else if (IsIconMode && !_cellFontSize.Equals(List.FontSize)) ApplyViewMode(mode, force: true);
    }

    private void OnViewModelPropertyChangedViewMode(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FolderViewModel.FilterText)) UpdateFilterIndicator();
    }

    // ---- 切替 ----

    private void ApplyViewMode(ViewMode mode, bool force = false)
    {
        if (!Enum.IsDefined(mode)) mode = ViewMode.Details;
        if (mode == _viewMode && !force) return;

        // 切替後も同じ項目が見えるように（フォーカス項目 → 選択項目 → 先頭に見えている項目）
        var keep = Keyboard.FocusedElement is ListViewItem { DataContext: FileItemViewModel f } && List.IsKeyboardFocusWithin ? f
            : List.SelectedItem as FileItemViewModel ?? FirstVisibleItem();
        var hadFocus = List.IsKeyboardFocusWithin && Keyboard.FocusedElement is not TextBox;

        _viewMode = mode;
        _wrapPanel = null;
        if (mode == ViewMode.Details)
        {
            List.ItemTemplate = null;
            List.ItemContainerStyle = _detailsContainerStyle;
            List.ItemsPanel = _detailsPanel;
            List.View = Columns;
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Auto);
        }
        else
        {
            _cellFontSize = List.FontSize;
            var (w, h) = ViewModes.CellSize(mode, List.FontSize);
            ThumbnailPresenter.SetImageSize(List, ViewModes.ImageSize(mode));
            List.View = null;
            List.ItemContainerStyle = (Style)Templates["IconCellStyle"];
            List.ItemTemplate = (DataTemplate)Templates[mode == ViewMode.Tiles ? "TileItemTemplate" : "IconItemTemplate"];
            var factory = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
            factory.SetValue(VirtualizingWrapPanel.ItemWidthProperty, w);
            factory.SetValue(VirtualizingWrapPanel.ItemHeightProperty, h);
            List.ItemsPanel = new ItemsPanelTemplate(factory);
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        }
        UpdateViewModeButton();
        // アイコン・タイル表示では一覧の上に並べ替えの見出しを出す（上の区切り線は見出しが持つ）
        SortBar.Visibility = IsIconMode ? Visibility.Visible : Visibility.Collapsed;
        List.BorderThickness = new Thickness(0, IsIconMode ? 0 : 1, 0, 0);
        UpdateSortBar();

        Dispatcher.InvokeAsync(() =>
        {
            if (keep is null || !List.Items.Contains(keep)) return;
            List.ScrollIntoView(keep);
            if (hadFocus) FocusItem(keep);
        }, DispatcherPriority.Loaded);
    }

    private FileItemViewModel? FirstVisibleItem()
    {
        if (List.Items.Count == 0) return null;
        if (IsIconMode)
        {
            var index = WrapPanel?.FirstVisibleIndex ?? -1;
            return index >= 0 ? List.Items[index] as FileItemViewModel : null;
        }
        if (ListScrollViewer is not { } sv) return null;
        return List.Items[(int)Math.Clamp(sv.VerticalOffset, 0, List.Items.Count - 1)] as FileItemViewModel;
    }

    private VirtualizingWrapPanel? WrapPanel
    {
        get
        {
            if (!IsIconMode) return null;
            if (_wrapPanel is { } p && List.IsAncestorOf(p)) return p;
            return _wrapPanel = FindDescendant<VirtualizingWrapPanel>(List);
        }
    }

    // ---- 自動更新の前後のスクロール位置（アイコン表示はピクセル単位なので項目で覚える） ----

    /// <summary>アイコン表示で上端に見えている項目。詳細表示では null（従来どおり行番号で扱う）。</summary>
    private FileItemViewModel? IconModeTopItem() => IsIconMode ? FirstVisibleItem() : null;

    /// <summary>アイコン表示なら top の行を上端に戻して true。</summary>
    private bool RestoreIconModeTop(FileItemViewModel? top)
    {
        if (!IsIconMode) return false;
        var panel = WrapPanel;
        var index = top is null ? -1 : List.Items.IndexOf(top);
        if (panel is not null && index >= 0) panel.ScrollToIndexTop(index);
        else if (List.SelectedItem is { } s) List.ScrollIntoView(s);
        return true;
    }

    // ---- 入力: キー・ホイール・ダブルクリック ----

    private void OnPreviewKeyDownViewMode(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (e.OriginalSource is TextBox { DataContext: FileItemViewModel { IsRenaming: true } }) return;

        // Ctrl+Shift+1 特大 / 2 大 / 3 中 / 6 詳細 / 7 タイル（エクスプローラーと同じ）
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key is >= Key.D0 and <= Key.D9
            && ViewModes.FromDigit(key - Key.D0) is { } mode)
        {
            SetViewMode(mode);
            e.Handled = true;
            return;
        }

        if (!IsIconMode || e.OriginalSource is TextBox || !List.IsKeyboardFocusWithin) return;
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
        if ((mods & ~(ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        e.Handled = true;
        NavigateIcons(key, (mods & ModifierKeys.Shift) != 0, (mods & ModifierKeys.Control) != 0);
    }

    /// <summary>アイコン表示の矢印キー等: 移動・Shift で範囲選択・Ctrl でフォーカスだけ移動（Ctrl+Space で追加選択）。</summary>
    private void NavigateIcons(Key key, bool shift, bool ctrl)
    {
        var count = List.Items.Count;
        if (count == 0) return;
        var current = Keyboard.FocusedElement is ListViewItem { DataContext: FileItemViewModel focused } && List.IsKeyboardFocusWithin
            ? List.Items.IndexOf(focused)
            : _iconCurrent is not null && List.Items.Contains(_iconCurrent) ? List.Items.IndexOf(_iconCurrent)
            : List.SelectedIndex;
        var panel = WrapPanel;
        var target = WrapLayout.Navigate(key, current, count, panel?.ColumnCount ?? 1, panel?.VisibleRowCount ?? 1);
        if (target < 0 || List.Items[target] is not FileItemViewModel item) return;

        if (shift)
        {
            // 起点: 自分で覚えた起点（まだ選択中なら。クリックとキー操作の両方で更新する）→ 今の位置
            var anchor = _iconAnchor is not null && List.SelectedItems.Contains(_iconAnchor) ? _iconAnchor : null;
            var anchorIndex = anchor is null ? -1 : List.Items.IndexOf(anchor);
            if (anchorIndex < 0) anchorIndex = current >= 0 ? current : target;
            _iconAnchor = List.Items[anchorIndex] as FileItemViewModel;
            var (lo, hi) = anchorIndex <= target ? (anchorIndex, target) : (target, anchorIndex);
            var range = new List<object>(hi - lo + 1);
            for (var i = lo; i <= hi; i++) range.Add(List.Items[i]);
            if (!ctrl) List.SelectRange(range);
            else foreach (var r in range) if (!List.SelectedItems.Contains(r)) List.SelectedItems.Add(r);
        }
        else if (!ctrl)
        {
            SelectOnly([item]);
            _iconAnchor = item;
        }
        _iconCurrent = item;
        List.ScrollIntoView(item);
        FocusItem(item);
        // ListBox の起点（マウスの Shift+クリック・Shift+Space が使う）は要素ができてから合わせる。
        // 要素の無い項目には設定できないので、画面外への移動（Home/End/PageDown）でも先にスクロールさせる
        if (!shift && !ctrl) SetListBoxAnchor(item);
    }

    /// <summary>確認用（キャプチャモード）: アイコン表示のキー操作をフォーカスなしで行う。</summary>
    internal void SimulateIconKey(Key key, bool shift = false, bool ctrl = false)
    {
        if (IsIconMode) NavigateIcons(key, shift, ctrl);
    }

    /// <summary>確認用: 上端に見えている項目の番号（アイコン表示）。</summary>
    internal int FirstVisibleIndexForTest => FirstVisibleItem() is { } i ? List.Items.IndexOf(i) : -1;

    /// <summary>ListBox の起点も合わせる（選択中の項目でないと設定できない）。</summary>
    private void SetListBoxAnchor(FileItemViewModel item, bool retry = true)
    {
        if (!List.SelectedItems.Contains(item)) return;
        try
        {
            List.SetSelectionAnchor(item);
        }
        catch (InvalidOperationException)
        {
            // 要素がまだ無い（配置待ち）なら配置後にもう一度。それでも駄目なら自前の起点だけ使う
            if (retry) Dispatcher.InvokeAsync(() => SetListBoxAnchor(item, retry: false), DispatcherPriority.Loaded);
        }
    }

    private void OnListPreviewMouseWheelViewMode(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        // 高精度タッチパッドの細かい通知は 1 ノッチぶん溜めてから切り替える
        _wheelAccumulator += e.Delta;
        if (Math.Abs(_wheelAccumulator) < Mouse.MouseWheelDeltaForOneLine) return;
        var direction = Math.Sign(_wheelAccumulator);
        _wheelAccumulator = 0;
        var next = ViewModes.Step(_viewMode, direction);
        if (next != _viewMode) SetViewMode(next);
    }

    /// <summary>一覧の空き部分のダブルクリックで上の階層へ（Tablacus と同じ。DESIGN 4.3）。タグのタブでは何もしない。</summary>
    private void OnListBackgroundDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None) return;
        if (!IsBackgroundHit(e.OriginalSource as DependencyObject)) return;
        if (TryGoUpFromBackground()) e.Handled = true;
    }

    private bool TryGoUpFromBackground()
    {
        if (!_services.Settings.DoubleClickBackgroundGoesUp || ViewModel.Mode != ItemSourceKind.Folder || !ViewModel.CanGoUp) return false;
        ViewModel.GoUp();
        return true;
    }

    /// <summary>詳細表示で、行の名前以外の列を押したら選択しない（選択を外すだけ。ダブルクリックは空き部分として上の階層へ）。</summary>
    private void OnListPreviewOutsideNameDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsOutsideNameInRow(e.OriginalSource as DependencyObject)) return;
        // 2 回目の押し下げで上の階層へ（ここで押し下げを止めるので、一覧の MouseDoubleClick に頼らずここで行う）
        if (e.ClickCount == 2 && Keyboard.Modifiers == ModifierKeys.None && TryGoUpFromBackground())
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && List.SelectedItems.Count > 0) List.SelectedItems.Clear();
        List.Focus();
        e.Handled = true;
    }

    private void OnListPreviewOutsideNameRightDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsOutsideNameInRow(e.OriginalSource as DependencyObject)) return;
        if (Keyboard.Modifiers == ModifierKeys.None && List.SelectedItems.Count > 0) List.SelectedItems.Clear();
        List.Focus();
        e.Handled = true;
    }

    /// <summary>詳細表示で、行の上だが名前の列のセルではないところか。</summary>
    private bool IsOutsideNameInRow(DependencyObject? source)
        => source is not null && !IsIconMode && FindAncestor<TextBoxBase>(source) is null
           && FindAncestor<ButtonBase>(source) is null && ItemFromSource(source) is not null && !IsNameHit(source);

    /// <summary>項目・見出し・スクロールバー・入力欄のどれでもない一覧の部分か（詳細表示の名前以外の列も空き部分とみなす）。</summary>
    private bool IsBackgroundHit(DependencyObject? source)
    {
        if (source is null) return false;
        if (IsOutsideNameInRow(source)) return true;
        if (FindAncestor<ListViewItem>(source) is not null) return false;
        if (FindAncestor<GridViewColumnHeader>(source) is not null || FindAncestor<GridViewHeaderRowPresenter>(source) is not null) return false;
        if (FindAncestor<ScrollBar>(source) is not null || FindAncestor<TextBoxBase>(source) is not null) return false;
        return ReferenceEquals(FindAncestor<ListView>(source), List);
    }

    // ---- ツールバーの表示モードボタン ----

    private void UpdateViewModeButton()
    {
        ViewModeButton.Content = _viewMode switch
        {
            ViewMode.Details => "",
            ViewMode.Tiles => "",
            _ => "",
        };
        ViewModeButton.ToolTip = $"表示モード: {ViewModes.Label(_viewMode)}（Ctrl+マウスホイールで切替）";
    }

    private void OnViewModeButtonClick(object sender, RoutedEventArgs e)
    {
        var menu = BuildViewModeMenu();
        menu.PlacementTarget = ViewModeButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>表示モードと並べ替えのメニュー（並べ替えは列の見出し・アイコン表示の並べ替えの見出しのほか、ここからも選べる）。</summary>
    internal ContextMenu BuildViewModeMenu()
    {
        var menu = new ContextMenu { FontFamily = FontFamily };
        foreach (var item in BuildViewModeMenuItems(includeSort: true)) menu.Items.Add(item);
        return menu;
    }

    /// <summary>表示モード（と並べ替え）の項目。メインメニューの「表示 > 表示モード」でも使う。</summary>
    internal IReadOnlyList<Control> BuildViewModeMenuItems(bool includeSort)
    {
        var items = new List<Control>();
        foreach (var mode in ViewModes.MenuOrder)
        {
            var mi = new MenuItem
            {
                Header = ViewModes.Label(mode),
                InputGestureText = ViewModes.Gesture(mode),
                IsCheckable = true,
                IsChecked = mode == _viewMode,
            };
            var m = mode;
            mi.Click += (_, _) => SetViewMode(m);
            items.Add(mi);
        }
        if (!includeSort) return items;

        items.Add(new Separator());
        var sort = new MenuItem { Header = "並べ替え(_O)" };
        var columns = SortMenuColumns();
        foreach (var (column, label) in columns)
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = ViewModel.SortColumn == column };
            var c = column;
            mi.Click += (_, _) => ViewModel.SetSort(c, ViewModel.SortDescending, userRequest: true);
            sort.Items.Add(mi);
        }
        sort.Items.Add(new Separator());
        var asc = new MenuItem { Header = "昇順", IsCheckable = true, IsChecked = !ViewModel.SortDescending };
        asc.Click += (_, _) => ViewModel.SetSort(ViewModel.SortColumn, false, userRequest: true);
        var desc = new MenuItem { Header = "降順", IsCheckable = true, IsChecked = ViewModel.SortDescending };
        desc.Click += (_, _) => ViewModel.SetSort(ViewModel.SortColumn, true, userRequest: true);
        sort.Items.Add(asc);
        sort.Items.Add(desc);
        items.Add(sort);
        return items;
    }

    // ---- 名前変更の入力欄（アイコン・タイルのテンプレートから） ----

    internal void HandleRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => OnRenameBoxVisibleChanged(sender, e);
    internal void HandleRenameBoxPreviewKeyDown(object sender, KeyEventArgs e) => OnRenameBoxPreviewKeyDown(sender, e);
    internal void HandleRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e) => OnRenameBoxLostFocus(sender, e);

    // ---- 絞り込みボックスの段階（DESIGN 4.3） ----

    private const string FilterPlaceholderLong = "絞り込み (Ctrl+F)";
    private const string FilterPlaceholderShort = "絞り込み";

    /// <summary>ツールバーの幅から、タグのチップと絞り込みボックスの段階を決める。</summary>
    private void UpdateResponsiveToolbar(double toolbarWidth)
    {
        // ツールバーの左右の余白（4 + 6）を足してペイン幅に戻す
        var paneWidth = toolbarWidth + 10;
        _toolbarNarrow = paneWidth < FilterBoxLayout.ChipsBelowPaneWidth;
        TagChips.Visibility = !_toolbarNarrow && _tagChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _filterStage = FilterBoxLayout.Stage(paneWidth);
        if (_filterStage != FilterBoxStage.Button) _filterExpanded = false;
        else if (FilterBox.IsKeyboardFocusWithin || FilterBox.Text.Length > 0) _filterExpanded = true;
        ApplyFilterStage();
    }

    private void ApplyFilterStage()
    {
        var asButton = _filterStage == FilterBoxStage.Button && !_filterExpanded;
        FilterButton.Visibility = asButton ? Visibility.Visible : Visibility.Collapsed;
        FilterBorder.Visibility = asButton ? Visibility.Collapsed : Visibility.Visible;
        FilterBorder.Width = FilterBoxLayout.BoxWidth(_filterStage);
        // プレースホルダーは途中で切らない: 収まる最も長い文言（左の余白 27 と右の余白 6 を除いた幅で測る）
        var available = FilterBorder.Width - 2 - 27 - 6;
        FilterPlaceholder.Text = FilterBoxLayout.Placeholder(available, MeasureFilterText, FilterPlaceholderLong, FilterPlaceholderShort);
        UpdateFilterIndicator();
    }

    private double MeasureFilterText(string text)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FilterPlaceholder.FontFamily, FilterPlaceholder.FontStyle, FilterPlaceholder.FontWeight, FilterPlaceholder.FontStretch),
            FilterPlaceholder.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace;
    }

    /// <summary>ボタンの段階で入力欄を一時的に広げる（ボタンのクリック・Ctrl+F）。</summary>
    private void ExpandFilterBox(bool focus)
    {
        if (_filterStage == FilterBoxStage.Button && !_filterExpanded)
        {
            _filterExpanded = true;
            ApplyFilterStage();
            UpdateLayout();
        }
        if (focus)
        {
            FilterBox.Focus();
            FilterBox.SelectAll();
        }
    }

    private void OnFilterBoxLostFocusViewMode(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 空のままフォーカスが外れたらボタンに戻す
        if (_filterStage == FilterBoxStage.Button && _filterExpanded && FilterBox.Text.Length == 0)
        {
            _filterExpanded = false;
            ApplyFilterStage();
        }
        else
        {
            UpdateFilterIndicator();
        }
    }

    /// <summary>絞り込み中はボタン・枠をアクセント色にする。</summary>
    private void UpdateFilterIndicator()
    {
        var active = ViewModel.FilterText.Length > 0 || FilterBox.Text.Length > 0 || ViewModel.TagFilter.Count > 0;
        // 色はテーマのリソース参照で付ける（テーマの切替に追従させるため、ブラシの実体を代入しない）
        if (active)
        {
            FilterButton.SetResourceReference(ForegroundProperty, "AccentBrush");
            FilterButton.SetResourceReference(BackgroundProperty, "SelectedBrush");
        }
        else
        {
            FilterButton.ClearValue(ForegroundProperty);
            FilterButton.Background = Brushes.Transparent;
        }
        FilterButton.ToolTip = active ? $"絞り込み中: {ViewModel.FilterText} (Ctrl+F)" : "絞り込み (Ctrl+F)";
        FilterBorder.SetResourceReference(Border.BorderBrushProperty, active || FilterBox.IsKeyboardFocusWithin ? "AccentBrush" : "ChromeBorderBrush");
    }
}
