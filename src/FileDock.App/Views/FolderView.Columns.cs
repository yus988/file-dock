using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Settings;

namespace FileDock.App.Views;

/// <summary>
/// 詳細表示の列の追加・切替・並べ替え・幅（DESIGN 4.3「列の追加・切替」）。
/// 列の構成は AppSettings.ListColumns（全タブ共通）。見出しのドラッグ・幅の変更はここで設定に保存し、
/// SettingsChanged で全タブ（このタブも）が同じ構成に合わせる。名前セルのテンプレートには触れず、列の集まりだけを入れ替える。
/// </summary>
public partial class FolderView
{
    private static readonly TimeSpan ColumnSaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly Dictionary<string, GridViewColumn> _columnsByKey = new(StringComparer.Ordinal);
    private DispatcherTimer? _columnSaveTimer;
    // 設定から列を並べている間（と名前の列を幅に合わせて縮めている間）は、並び・幅の変化を保存しない
    private bool _applyingColumns;
    // 名前の列の、ユーザーが決めた幅（設定に保存する値）。表示の幅はペインに収まるように縮めることがある（NameColumnFit）
    private double _savedNameWidth = ListColumnLayout.Find(ListColumnLayout.Name)?.DefaultWidth ?? 340;
    // ユーザーが名前の列をペインからはみ出す幅まで広げたときのペインの幅（一覧の外枠）。ペインの幅が同じ間は縮めない（NaN なら縮める）
    private double _nameOverflowPaneWidth = double.NaN;
    // ウィンドウの枠のドラッグ中にペインの幅が変わった（終わってから名前の列を合わせる）
    private bool _fitNameColumnPending;

    private void InitializeListColumns()
    {
        _columnsByKey[ListColumnLayout.Name] = NameColumn;
        _columnsByKey[ListColumnLayout.Modified] = DateColumn;
        _columnsByKey[ListColumnLayout.Type] = TypeColumn;
        _columnsByKey[ListColumnLayout.Size] = SizeColumn;
        _columnsByKey[ListColumnLayout.Tags] = TagsColumn;
        _columnsByKey[ListColumnLayout.Created] = new GridViewColumn { CellTemplate = TextCellTemplate(nameof(FileItemViewModel.CreatedText)) };
        _columnsByKey[ListColumnLayout.Extension] = new GridViewColumn { CellTemplate = TextCellTemplate(nameof(FileItemViewModel.ExtensionText)) };
        _columnsByKey[ListColumnLayout.Location] = new GridViewColumn { CellTemplate = (DataTemplate)FindResource("LocationCellTemplate") };

        foreach (var def in ListColumnLayout.Definitions)
        {
            var col = _columnsByKey[def.Key];
            col.Width = def.DefaultWidth;
            _columnInfo[col] = (def.Sort, def.Label);
            ((INotifyPropertyChanged)col).PropertyChanged += OnGridColumnPropertyChanged;
        }

        _columnSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = ColumnSaveDelay };
        _columnSaveTimer.Tick += (_, _) =>
        {
            _columnSaveTimer.Stop();
            SaveColumnsFromView();
        };

        Columns.Columns.CollectionChanged += OnGridColumnsCollectionChanged;
        // ペインの幅が変わったら名前の列を合わせ直す（ウィンドウの枠のドラッグ中は、終わってから 1 回だけ。OnInteractiveResizeEnded）
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ViewportWidthChange == 0) return;
            if (InteractiveResize.IsActive) _fitNameColumnPending = true;
            else FitNameColumn();
        }));
        _services.SettingsChanged += OnSettingsChangedColumns;
        ViewModel.PropertyChanged += OnViewModelPropertyChangedColumns;
        List.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler(OnListHeaderRightButtonUp), handledEventsToo: true);
        List.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnListPreviewHeaderMouseDown), handledEventsToo: true);
        ApplyListColumns();
    }

    private static DataTemplate TextCellTemplate(string path)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        var template = new DataTemplate { VisualTree = text };
        template.Seal();
        return template;
    }

    private List<ListColumnSetting> CurrentColumnLayout => ListColumnLayout.Normalize(_services.Settings.ListColumns);

    private bool ShowLocationColumn => ViewModel.Source?.ShowLocationColumn ?? false;

    /// <summary>設定の列構成を一覧に反映する（並び・表示・幅）。同じなら何もしない。</summary>
    private void ApplyListColumns()
    {
        // 幅の変更の保存待ち（0.5 秒）が残っていれば先に保存する（移動・設定の変更で保存前の幅に戻さないように）
        FlushPendingColumnSave();
        var layout = CurrentColumnLayout;
        var shown = ListColumnLayout.Shown(layout, ShowLocationColumn);
        var desired = shown.Select(c => _columnsByKey[c.Key]).ToList();
        var columns = Columns.Columns;
        _applyingColumns = true;
        try
        {
            for (var i = columns.Count - 1; i >= 0; i--)
                if (!desired.Contains(columns[i])) columns.RemoveAt(i);
            for (var i = 0; i < desired.Count; i++)
            {
                var index = columns.IndexOf(desired[i]);
                if (index < 0) columns.Insert(i, desired[i]);
                else if (index != i) columns.Move(index, i);
            }
            foreach (var c in shown)
            {
                var col = _columnsByKey[c.Key];
                if (c.Key == ListColumnLayout.Name)
                {
                    _savedNameWidth = c.Width;
                    continue;
                }
                if (!col.Width.Equals(c.Width)) col.Width = c.Width;
            }
        }
        finally
        {
            _applyingColumns = false;
        }
        FitNameColumn();
        UpdateColumnHeaders();
        EnsureSortColumnShown(layout);
    }

    /// <summary>非表示にした列で並べていたら名前の並べ替えに戻す。</summary>
    private void EnsureSortColumnShown(IReadOnlyList<ListColumnSetting> layout)
    {
        if (ListColumnLayout.IsSortHidden(layout, ViewModel.SortColumn)) ViewModel.SetSort(SortColumn.Name, false);
    }

    private void OnSettingsChangedColumns(object? sender, EventArgs e) => ApplyListColumns();

    private void OnViewModelPropertyChangedColumns(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FolderViewModel.SortColumn)) EnsureSortColumnShown(CurrentColumnLayout);
    }

    // ---- 見出しのドラッグ・幅の変更を保存 ----

    private void OnGridColumnsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_applyingColumns || e.Action != NotifyCollectionChangedAction.Move) return;
        // 見出しのドラッグで並べ替えた。GridView の処理が終わってから保存する
        Dispatcher.InvokeAsync(SaveColumnsFromView, DispatcherPriority.Background);
    }

    private void OnGridColumnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_applyingColumns || e.PropertyName != nameof(GridViewColumn.Width) || _columnSaveTimer is null) return;
        if (sender is GridViewColumn col)
        {
            if (!Columns.Columns.Contains(col)) return;
            if (double.IsNaN(col.Width))
            {
                // 区切りのダブルクリック（自動調整）は Width = NaN になる。並べ終わった実際の幅を数値で持たせる（それが保存される）
                Dispatcher.InvokeAsync(() =>
                {
                    if (double.IsNaN(col.Width) && col.ActualWidth > 0) col.Width = Math.Round(col.ActualWidth);
                }, DispatcherPriority.Loaded);
            }
            else if (col.Width < ListColumnLayout.MinWidth)
            {
                // つまみで最小幅より狭くしない（離した後に保存で広がって見えないように、ドラッグ中から止める）
                col.Width = ListColumnLayout.MinWidth;
                return; // 入れ直しで再び呼ばれ、そちらで保存を待つ
            }
            else
            {
                // ユーザーが名前の列の幅を変えたら、それを保存する幅にする。ペインからはみ出すまで広げたら、長い名前を見るために
                // その幅のまま出す（横のスクロールバーで見る。ペインの幅が変わったら、また縮める）
                if (ReferenceEquals(col, NameColumn))
                {
                    _savedNameWidth = col.Width;
                    _nameOverflowPaneWidth = ListScrollViewer is { ViewportWidth: > 0 } sv
                        && NameColumnFit.Overflows(col.Width, sv.ViewportWidth, OtherColumnsWidth())
                        ? sv.ActualWidth : double.NaN;
                }
                // 名前の列はペインに収まる幅までにする（ほかの列を広げたら名前の列が縮む）
                FitNameColumn();
            }
        }
        // つまみのドラッグ中は何度も変わるので、止まってから保存する
        _columnSaveTimer.Stop();
        _columnSaveTimer.Start();
    }

    /// <summary>一覧に出ている列の並びと幅を設定に保存する（変わっていれば）。</summary>
    private void SaveColumnsFromView()
    {
        if (_disposed) return;
        _columnSaveTimer?.Stop();
        SaveColumnsFromViewCore();
    }

    private void SaveColumnsFromViewCore()
    {
        var keyOf = _columnsByKey.ToDictionary(p => p.Value, p => p.Key);
        var shownOrder = new List<string>();
        var widths = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var col in Columns.Columns)
        {
            if (!keyOf.TryGetValue(col, out var key)) continue;
            shownOrder.Add(key);
            // 自動調整（NaN）は実際の幅で保存する。名前の列は縮めて表示していても、ユーザーが決めた幅を保存する
            widths[key] = key == ListColumnLayout.Name ? _savedNameWidth : double.IsNaN(col.Width) ? col.ActualWidth : col.Width;
        }
        var current = CurrentColumnLayout;
        var updated = ListColumnLayout.WithWidths(ListColumnLayout.ApplyShownOrder(current, shownOrder), widths);
        if (ListColumnLayout.SameAs(current, updated)) return;
        _services.UpdateSettings(s => s.ListColumns = updated);
    }

    // ---- 名前の列を幅に合わせる ----

    /// <summary>
    /// 狭いペインでもほかの列が見えるように、名前の列から縮める（NameColumnFit）。保存する幅（_savedNameWidth）は変えない。
    /// 最小幅でも収まらなければ、従来どおり横のスクロールバーで見る。
    /// </summary>
    private void FitNameColumn()
    {
        if (_disposed || !Columns.Columns.Contains(NameColumn)) return;
        // 一覧がまだ並んでいない（幅が分からない）ときは保存した幅のまま。並んだら ScrollChanged で合わせ直す
        var width = _savedNameWidth;
        if (ListScrollViewer is { ViewportWidth: > 0 } sv)
        {
            // ユーザーがはみ出させた幅は、ペインの幅が変わるまで保つ（縦のスクロールバーの出入りでは外枠の幅は変わらない）
            if (!double.IsNaN(_nameOverflowPaneWidth) && !sv.ActualWidth.Equals(_nameOverflowPaneWidth)) _nameOverflowPaneWidth = double.NaN;
            if (double.IsNaN(_nameOverflowPaneWidth)) width = NameColumnFit.Width(_savedNameWidth, sv.ViewportWidth, OtherColumnsWidth());
        }
        if (NameColumn.Width.Equals(width)) return;
        var applying = _applyingColumns;
        _applyingColumns = true;
        try
        {
            NameColumn.Width = width;
        }
        finally
        {
            _applyingColumns = applying;
        }
    }

    /// <summary>名前の列のほかに出ている列の幅の合計。</summary>
    private double OtherColumnsWidth()
    {
        var others = 0.0;
        foreach (var col in Columns.Columns)
        {
            if (ReferenceEquals(col, NameColumn)) continue;
            others += double.IsNaN(col.Width) ? col.ActualWidth : col.Width;
        }
        return others;
    }

    /// <summary>名前のセルの文字が省略されているときだけ、ツールチップで全体を出す。</summary>
    private void OnNameToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not TextBlock text || !IsTrimmed(text)) e.Handled = true;
    }

    private static bool IsTrimmed(TextBlock text)
    {
        var ft = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace > text.ActualWidth + 0.5;
    }

    // ---- アイコン・タイル表示の並べ替えの見出し（DESIGN 4.3.1） ----

    private void UpdateSortBar()
    {
        if (!IsIconMode)
        {
            // 詳細表示では作らない（並べ替えのたびに作り直さない）
            if (SortBarItems.ItemsSource is not null) SortBarItems.ItemsSource = null;
            return;
        }
        SortBarItems.ItemsSource = ColumnHeaderContent.ForSortBar(CurrentColumnLayout, ShowLocationColumn, ViewModel.SortColumn, ViewModel.SortDescending);
    }

    /// <summary>見出しのクリックと同じ: その列で並べ替え、同じ列ならもう一度で逆順。</summary>
    private void OnSortBarClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ColumnHeaderContent header }) ViewModel.SortBy(header.Column);
    }

    private void OnSortBarRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = BuildColumnMenu();
        menu.PlacementTarget = SortBar;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    // ---- 見出しのドラッグの行き先の表示 ----

    /// <summary>
    /// GridView の並べ替えの行き先（GridViewHeaderRowPresenter が内部に持つ Separator。標準は幅 2 の紺の線で、暗い配色ではほぼ見えない）を、
    /// テーマの色の帯（HeaderDropIndicatorTemplate）に差し替える。見出しを押したときに行う（見出しの行は表示モードの切替で作り直される）。
    /// </summary>
    private void OnListPreviewHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindAncestor<GridViewHeaderRowPresenter>(d) is { } presenter) StyleHeaderDropIndicator(presenter);
    }

    internal static void StyleHeaderDropIndicator(GridViewHeaderRowPresenter presenter)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(presenter); i++)
        {
            if (VisualTreeHelper.GetChild(presenter, i) is not Separator indicator || indicator.Tag is "FileDock.DropIndicator") continue;
            indicator.Template = (ControlTemplate)Application.Current.FindResource("HeaderDropIndicatorTemplate");
            // 帯は境目を中心に左右へはみ出して描く（Canvas）。要素自体の幅は 0 にして、位置の計算（境目の左端）をそのまま使う
            indicator.Width = 0;
            indicator.Tag = "FileDock.DropIndicator";
        }
    }

    // ---- 見出しの右クリック: 列の一覧 ----

    private void OnListHeaderRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject d) return;
        if (FindAncestor<GridViewColumnHeader>(d) is null && FindAncestor<GridViewHeaderRowPresenter>(d) is null) return;
        var menu = BuildColumnMenu();
        menu.PlacementTarget = List;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>列の一覧（チェックで表示切替。名前は常に表示）と「既定に戻す」。</summary>
    internal ContextMenu BuildColumnMenu()
    {
        var menu = new ContextMenu { FontFamily = FontFamily };
        var layout = CurrentColumnLayout;
        foreach (var def in ListColumnLayout.Definitions)
        {
            if (def.Key == ListColumnLayout.Location && !ShowLocationColumn) continue;
            var visible = layout.First(c => c.Key == def.Key).Visible;
            var mi = new MenuItem
            {
                Header = def.Label,
                IsCheckable = true,
                IsChecked = visible,
                IsEnabled = def.Key != ListColumnLayout.Name,
                // 続けて複数の列を切り替えられるように閉じない
                StaysOpenOnClick = true,
            };
            var key = def.Key;
            mi.Click += (_, _) =>
            {
                _services.UpdateSettings(s => s.ListColumns = ListColumnLayout.Toggle(ListColumnLayout.Normalize(s.ListColumns), key));
                mi.IsChecked = CurrentColumnLayout.First(c => c.Key == key).Visible;
            };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "既定に戻す" };
        reset.Click += (_, _) => _services.UpdateSettings(s => s.ListColumns = null);
        menu.Items.Add(reset);
        return menu;
    }

    /// <summary>表示モードのメニューの「並べ替え」に出す列（名前と、一覧に出ている列。並びは一覧の順）。</summary>
    private List<(SortColumn Column, string Label)> SortMenuColumns()
    {
        var result = new List<(SortColumn Column, string Label)>();
        foreach (var c in ListColumnLayout.Shown(CurrentColumnLayout, ShowLocationColumn))
            if (ListColumnLayout.Find(c.Key) is { } def) result.Add((def.Sort, def.Label));
        // 名前は先頭に（見出しで動かしていても、メニューでは探しやすい位置に置く）
        var name = result.FindIndex(r => r.Column == SortColumn.Name);
        if (name > 0)
        {
            var item = result[name];
            result.RemoveAt(name);
            result.Insert(0, item);
        }
        return result;
    }

    private void DisposeListColumns()
    {
        // 幅の変更の保存待ちが残っていたら閉じる前に保存する
        FlushPendingColumnSave();
        _services.SettingsChanged -= OnSettingsChangedColumns;
    }

    /// <summary>幅の変更の保存待ちがあれば、今すぐ保存する。</summary>
    private void FlushPendingColumnSave()
    {
        if (_applyingColumns || _columnSaveTimer is not { IsEnabled: true }) return;
        _columnSaveTimer.Stop();
        SaveColumnsFromViewCore();
    }

    // ---- キャプチャ用（DESIGN 6） ----

    /// <summary>見出しのドラッグと同じ並べ替え（一覧に出ている列の from 番目を to 番目へ）。</summary>
    internal void MoveColumnForCapture(int from, int to)
    {
        var columns = Columns.Columns;
        if (from < 0 || to < 0 || from >= columns.Count || to >= columns.Count) return;
        columns.Move(from, to);
    }

    /// <summary>幅の変更（つまみのドラッグと同じ。保存は 500 ms 後）。</summary>
    internal void SetColumnWidthForCapture(string key, double width)
    {
        if (_columnsByKey.TryGetValue(key, out var col)) col.Width = width;
    }

    internal string ColumnLayoutForCapture
        => string.Join(", ", CurrentColumnLayout.Select(c => $"{c.Key}{(c.Visible ? "" : "(非表示)")}:{c.Width:0}"))
           + $" / 表示中の名前の列 {NameColumn.Width:0}"
           + (ListScrollViewer is { } sv ? $" / 横 {sv.ExtentWidth:0.#} / 表示 {sv.ViewportWidth:0.#}" : string.Empty);
}

/// <summary>
/// 名前の列の表示幅（DESIGN 4.3）: ほかの列が見えるように名前の列から縮める。
/// 表示幅 = min(保存した幅, max(最小幅, 表示できる幅 − 行の枠 − ほかの列の幅の合計))。保存した幅より広げない。
/// </summary>
internal static class NameColumnFit
{
    /// <summary>縮めるときの最小幅。これでも収まらなければ横のスクロールバーで見る。</summary>
    public const double MinWidth = 160;

    /// <summary>列の幅の合計の外側に要る幅（行の枠 FileRowStyle の BorderThickness 1 + 1 と、一覧の中身の左右の余白。実測で 4）。</summary>
    public const double RowChrome = 4;

    public static double Width(double savedWidth, double viewportWidth, double otherColumnsWidth)
        => Math.Min(savedWidth, Fitting(viewportWidth, otherColumnsWidth));

    /// <summary>その幅では一覧に収まらない（縮める対象になる）か。ユーザーがここまで広げたら縮めずに出す。</summary>
    public static bool Overflows(double width, double viewportWidth, double otherColumnsWidth)
        => width > Fitting(viewportWidth, otherColumnsWidth);

    private static double Fitting(double viewportWidth, double otherColumnsWidth)
        => Math.Max(MinWidth, Math.Floor(viewportWidth - RowChrome - otherColumnsWidth));
}
