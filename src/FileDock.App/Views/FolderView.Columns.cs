using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
    // 設定から列を並べている間は、並び・幅の変化を保存しない
    private bool _applyingColumns;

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
        _services.SettingsChanged += OnSettingsChangedColumns;
        ViewModel.PropertyChanged += OnViewModelPropertyChangedColumns;
        List.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler(OnListHeaderRightButtonUp), handledEventsToo: true);
        ApplyListColumns();
    }

    private static DataTemplate TextCellTemplate(string path)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x5A)));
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
                if (!col.Width.Equals(c.Width)) col.Width = c.Width;
            }
        }
        finally
        {
            _applyingColumns = false;
        }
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
            // 自動調整（NaN）は実際の幅で保存する
            widths[key] = double.IsNaN(col.Width) ? col.ActualWidth : col.Width;
        }
        var current = CurrentColumnLayout;
        var updated = ListColumnLayout.WithWidths(ListColumnLayout.ApplyShownOrder(current, shownOrder), widths);
        if (ListColumnLayout.SameAs(current, updated)) return;
        _services.UpdateSettings(s => s.ListColumns = updated);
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
        => string.Join(", ", CurrentColumnLayout.Select(c => $"{c.Key}{(c.Visible ? "" : "(非表示)")}:{c.Width:0}"));
}
