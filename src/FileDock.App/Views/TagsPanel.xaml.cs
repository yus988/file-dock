using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Workspace;
using FileDock.Core.Tags;

namespace FileDock.App.Views;

/// <summary>タグパネルの 1 行。</summary>
public sealed class TagRowItem(TagInfo tag) : ObservableBase
{
    private int _count;
    private bool _isDropTarget;
    private bool _isOpen;

    public TagInfo Tag { get; } = tag;
    public long Id => Tag.Id;
    public string Name => Tag.Name;
    public Brush Brush => Tag.Color == TagColor.None ? Brushes.White : Tag.Brush;
    public Brush? Stroke => Tag.Color == TagColor.None ? Brushes.Gray : null;
    public string ToolTip => $"{Tag.Name}（{_count:N0} 件）。クリックで一覧、ファイルをドロップで付与";

    public int Count
    {
        get => _count;
        set
        {
            if (Set(ref _count, value))
            {
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(ToolTip));
            }
        }
    }

    public string CountText => _count.ToString("N0");

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => Set(ref _isDropTarget, value);
    }

    /// <summary>このタグのタブがアクティブ。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => Set(ref _isOpen, value);
    }
}

/// <summary>
/// タグパネル（DESIGN 4.7）。色の点・名前・件数。クリックでタグのタブを開く（既にあればアクティブ化）。
/// 右クリックで 名前の変更 / 色の変更 / 削除 / 上へ / 下へ。ファイルをドロップするとそのタグを付ける。
/// </summary>
public partial class TagsPanel : UserControl
{
    private readonly AppServices _services;
    private readonly ITabManager _tabs;
    private readonly ObservableCollection<TagRowItem> _rows = [];
    private bool _countsQueued;
    private bool _countsDirty;

    public TagsPanel(AppServices services, ITabManager tabs)
    {
        _services = services;
        _tabs = tabs;
        InitializeComponent();
        TagList.ItemsSource = _rows;
        AttachItemDrag();
        _services.Tags.Changed += OnTagsChanged;
        _tabs.ActiveFolderViewChanged += (_, _) => UpdateOpenState();
        RebuildRows();
    }

    private ITagStore Store => _services.TagStore;

    private void OnTagsChanged(object? sender, TagCatalogChangedEventArgs e)
    {
        if (e.DefinitionsChanged) RebuildRows();
        else QueueCounts();
    }

    private void RebuildRows()
    {
        // 他プロセスの書き込み（ReloadAll）では定義が変わっていないことが多い。同じなら行を作り直さず件数だけ読み直す
        if (_rows.Select(r => r.Tag).SequenceEqual(_services.Tags.Tags))
        {
            QueueCounts();
            return;
        }
        var counts = _rows.ToDictionary(r => r.Id, r => r.Count);
        _rows.Clear();
        foreach (var t in _services.Tags.Tags)
            _rows.Add(new TagRowItem(t) { Count = counts.GetValueOrDefault(t.Id) });
        UpdateOpenState();
        QueueCounts();
    }

    /// <summary>件数を読み直す（連続した変更は 1 回にまとめる）。</summary>
    private void QueueCounts()
    {
        if (_countsQueued)
        {
            _countsDirty = true;
            return;
        }
        _countsQueued = true;
        _ = LoadCountsAsync();
    }

    private async Task LoadCountsAsync()
    {
        try
        {
            do
            {
                _countsDirty = false;
                var counts = await Task.Run(() => Store.GetTagCounts());
                foreach (var r in _rows) r.Count = counts.GetValueOrDefault(r.Id);
            }
            while (_countsDirty);
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの件数の取得に失敗", ex);
        }
        finally
        {
            _countsQueued = false;
        }
    }

    private void UpdateOpenState()
    {
        var activeTag = (_tabs.ActiveFolderView?.ViewModel.Source as TagItemSource)?.TagId;
        foreach (var r in _rows) r.IsOpen = r.Id == activeTag;
    }

    private Window? Owner => Window.GetWindow(this) ?? Application.Current?.MainWindow;

    // ---- クリック ----

    private static TagRowItem? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as TagRowItem;

    private void OnRowLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        var view = _tabs.OpenTagTab(row.Id);
        view.FocusList();
        e.Handled = true;
    }

    private void OnRowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || RowOf(sender) is not { } row) return;
        _tabs.OpenTagTab(row.Id, activate: false);
        e.Handled = true;
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (Owner is { } owner) NewTagDialog.Prompt(owner, Store);
    }

    private void OnRowRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        e.Handled = true;
        var index = _rows.IndexOf(row);
        var menu = new ContextMenu();
        MenuItem Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }

        Add("開く", () => _tabs.OpenTagTab(row.Id));
        Add("新しいタブで開く（背面）", () => _tabs.OpenTagTab(row.Id, activate: false));
        menu.Items.Add(new Separator());
        Add("名前の変更...", () => Edit(row, focusColor: false));
        Add("色の変更...", () => Edit(row, focusColor: true));
        Add("上へ", () => Move(row, -1), index > 0);
        Add("下へ", () => Move(row, +1), index >= 0 && index < _rows.Count - 1);
        menu.Items.Add(new Separator());
        Add("削除...", () => Delete(row));
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    private void Edit(TagRowItem row, bool focusColor)
    {
        if (Owner is not { } owner || Store.FindTag(row.Id) is not { } tag) return;
        NewTagDialog.Edit(owner, Store, tag, focusColor);
    }

    private void Move(TagRowItem row, int delta)
    {
        var ids = _rows.Select(r => r.Id).ToList();
        var i = ids.IndexOf(row.Id);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= ids.Count) return;
        (ids[i], ids[j]) = (ids[j], ids[i]);
        try
        {
            Store.ReorderTags(ids);
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの並べ替えに失敗", ex);
        }
    }

    private void Delete(TagRowItem row)
    {
        if (Owner is not { } owner) return;
        var message = row.Count > 0
            ? $"タグ「{row.Name}」を削除しますか？\n{row.Count:N0} 件の項目からこのタグが外れます（ファイル自体は削除されません）。"
            : $"タグ「{row.Name}」を削除しますか？";
        if (MessageBox.Show(owner, message, "タグの削除", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;
        try
        {
            Store.DeleteTag(row.Id);
        }
        catch (Exception ex)
        {
            AppLog.Error("タグの削除に失敗", ex);
            MessageBox.Show(owner, $"削除できませんでした。\n\n{ex.Message}", "FileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---- ドロップでタグを付ける（P1） ----

    private static string[]? DroppedPaths(DragEventArgs e)
        => e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

    private static DragDropEffects TagEffect(DragEventArgs e)
        => (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link
            : (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnRowDragOver(object sender, DragEventArgs e)
    {
        var row = RowOf(sender);
        var ok = row is not null && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? TagEffect(e) : DragDropEffects.None;
        if (row is not null) row.IsDropTarget = ok && e.Effects != DragDropEffects.None;
        e.Handled = true;
    }

    private void OnRowDragLeave(object sender, DragEventArgs e)
    {
        if (RowOf(sender) is { } row) row.IsDropTarget = false;
    }

    private void OnRowDrop(object sender, DragEventArgs e)
    {
        var row = RowOf(sender);
        if (row is not null) row.IsDropTarget = false;
        var paths = DroppedPaths(e);
        if (row is null || paths is not { Length: > 0 })
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        // 実際のファイル操作はしないので、ドラッグ元には Link（無ければ Copy）を返して元ファイルを消させない
        e.Effects = TagEffect(e);
        e.Handled = true;
        var tagId = row.Id;
        var name = row.Name;
        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                Store.AddTag(paths, tagId);
                _tabs.ActiveFolderView?.ShowToast(paths.Length == 1
                    ? $"タグ「{name}」を付けました"
                    : $"{paths.Length:N0} 件にタグ「{name}」を付けました");
            }
            catch (Exception ex)
            {
                AppLog.Error("ドロップでのタグ付与に失敗", ex);
                _tabs.ActiveFolderView?.ShowToast("タグを付けられませんでした", isError: true);
            }
        });
    }
}
