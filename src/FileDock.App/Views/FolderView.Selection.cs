using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>選択の公開 API（プレビュー パネル・キャプチャ用）。</summary>
public partial class FolderView
{
    /// <summary>選択が変わった（FolderViewModel.SelectionChanged と同じ）。</summary>
    public event EventHandler? SelectionChanged
    {
        add => ViewModel.SelectionChanged += value;
        remove => ViewModel.SelectionChanged -= value;
    }

    /// <summary>選んでいる 1 件（未選択・複数選択なら null）。</summary>
    public FileItemViewModel? CurrentItem => ViewModel.SelectedItems.Count == 1 ? ViewModel.SelectedItems[0] : null;

    /// <summary>名前（大文字小文字無視）で選択し直す。見つからない名前は飛ばす。</summary>
    internal void SelectByNames(IEnumerable<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var items = ViewModel.Items.Where(i => set.Contains(i.Name)).ToList();
        SelectOnly(items);
        if (items.Count > 0) List.ScrollIntoView(items[0]);
    }
}
