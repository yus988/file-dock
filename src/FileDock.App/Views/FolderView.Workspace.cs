using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Tags;

namespace FileDock.App.Views;

/// <summary>絞り込み行のタグのチップ 1 つ。</summary>
public sealed class TagChipItem(TagInfo tag, bool isActive) : ObservableBase
{
    private bool _isActive = isActive;

    public long Id => Tag.Id;
    public TagInfo Tag { get; } = tag;
    public string Name => Tag.Name;
    public Brush Brush => Tag.Color == TagColor.None ? Brushes.White : Tag.Brush;
    public Brush? Stroke => Tag.Color == TagColor.None ? Brushes.Gray : null;

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }
}

public partial class FolderView
{
    private readonly ObservableCollection<TagChipItem> _tagChips = [];

    // ---- タグのチップ（DESIGN 4.3 の絞り込み、P1） ----

    private void InitializeTagChips()
    {
        TagChips.ItemsSource = _tagChips;
        _services.Tags.Changed += OnTagChipsTagsChanged;
        RebuildTagChips();
    }

    private void OnTagChipsTagsChanged(object? sender, TagCatalogChangedEventArgs e)
    {
        if (e.DefinitionsChanged) RebuildTagChips();
    }

    private void RebuildTagChips()
    {
        var active = ViewModel.TagFilter.ToHashSet();
        _tagChips.Clear();
        foreach (var t in _services.Tags.Tags) _tagChips.Add(new TagChipItem(t, active.Contains(t.Id)));
        // 削除されたタグは絞り込みから外す
        var remaining = active.Where(id => _services.Tags.Find(id) is not null).ToList();
        if (remaining.Count != active.Count) ViewModel.SetTagFilter(remaining);
        TagChips.Visibility = !_toolbarNarrow && _tagChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyTagChips()
    {
        ViewModel.SetTagFilter(_tagChips.Where(c => c.IsActive).Select(c => c.Id));
        UpdateMessage();
    }

    private void OnTagChipClick(object sender, RoutedEventArgs e)
    {
        // IsChecked は TwoWay で反映済み
        ApplyTagChips();
    }

    private void OnTagChipRightClick(object sender, MouseButtonEventArgs e)
    {
        foreach (var c in _tagChips) c.IsActive = false;
        ApplyTagChips();
        e.Handled = true;
    }

    /// <summary>タグで絞り込む（パネル・キャプチャから）。空なら解除。</summary>
    public void SetTagFilter(IReadOnlyCollection<long> tagIds)
    {
        foreach (var c in _tagChips) c.IsActive = tagIds.Contains(c.Id);
        ApplyTagChips();
    }

    // ---- 狭いタブ（分割時）のツールバー ----

    /// <summary>幅が狭いときは、アドレスバーの幅を確保するためにチップを隠し、絞り込み欄を縮める。</summary>
    private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        _toolbarNarrow = width < 820;
        TagChips.Visibility = !_toolbarNarrow && _tagChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterBorder.Width = width < 560 ? 110 : width < 820 ? 150 : 190;
    }

    private bool _toolbarNarrow;

    // ---- タグのタブ: 見つからない項目の整理 ----

    private void UpdatePruneButton()
    {
        // 欠落の有無は再読み込みのたびに変わるので、タグのタブでは常に出す（押すと件数を知らせる）
        var isTagTab = ViewModel.Source is TagItemSource;
        PruneButton.Visibility = isTagTab ? Visibility.Visible : Visibility.Collapsed;
        PruneButton.IsEnabled = isTagTab;
    }

    private async void OnPruneClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Source is not TagItemSource { TagId: var tagId } || OwnerWindow is not { } w) return;
        PruneButton.IsEnabled = false;
        try
        {
            // このタブのタグだけを対象にし、消す前に件数を確かめる（外したドライブ・つながらない NAS の項目は対象外）
            var store = _services.TagStore;
            var count = await Task.Run(() => store.CountMissing(tagId));
            if (count == 0)
            {
                ShowToast("整理する項目はありませんでした（外したドライブ・つながらない場所の項目は残します）");
                return;
            }
            var name = store.FindTag(tagId)?.Name ?? "タグ";
            if (MessageBox.Show(w, $"見つからない項目 {count:N0} 件から、タグ「{name}」を外します。元に戻せません。\n\n外したドライブやつながらないネットワーク上の項目は対象外です。",
                    "見つからない項目を整理", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
            var removed = await Task.Run(() => store.PruneMissing(tagId));
            ShowToast(removed > 0 ? $"見つからない項目 {removed:N0} 件のタグを整理しました" : "整理する項目はありませんでした");
        }
        catch (Exception ex)
        {
            AppLog.Error("見つからない項目の整理に失敗", ex);
            ShowToast("整理できませんでした", isError: true);
        }
        finally
        {
            UpdatePruneButton();
        }
    }
}
