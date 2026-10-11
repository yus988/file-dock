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

    /// <summary>クイックルック（DESIGN 4.15）で出す項目: 選んでいる 1 件、複数選択なら先頭。未選択なら null。</summary>
    internal FileItemViewModel? QuickLookTarget => CurrentItem ?? List.SelectedItem as FileItemViewModel;

    /// <summary>先頭文字の入力でのジャンプが続いているか（その間の Space は名前の続きとして扱い、クイックルックを開かない）。</summary>
    internal static bool IsTypeAheadActive(string typeAhead, DateTime typedAt, DateTime now)
        => typeAhead.Length > 0 && now - typedAt <= TypeAheadReset;

    /// <summary>名前（大文字小文字無視）で選択し直す。見つからない名前は飛ばす。</summary>
    internal void SelectByNames(IEnumerable<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var items = ViewModel.Items.Where(i => set.Contains(i.Name)).ToList();
        SelectOnly(items);
        if (items.Count > 0) List.ScrollIntoView(items[0]);
    }

    /// <summary>
    /// プレビュー パネルの矢印キー（DESIGN 4.14）: 一覧の前（delta &lt; 0）・後（delta &gt; 0）の項目を 1 件だけ選ぶ。
    /// キーボードのフォーカスはパネルに残す（続けて押せるように）。端では止まる。
    /// </summary>
    internal void SelectAdjacent(int delta)
    {
        var current = CurrentItem is { } c ? List.Items.IndexOf(c) : List.SelectedIndex;
        var target = AdjacentIndex(current, delta, List.Items.Count);
        if (target < 0 || List.Items[target] is not FileItemViewModel item) return;
        SelectOnly([item]);
        _iconAnchor = item;
        _iconCurrent = item;
        List.ScrollIntoView(item);
        SetListBoxAnchor(item);
    }

    /// <summary>current から delta 進めた位置（範囲内に収める）。未選択なら先頭（delta &gt; 0）か末尾。項目が無ければ -1。</summary>
    internal static int AdjacentIndex(int current, int delta, int count)
    {
        if (count == 0) return -1;
        if (current < 0) return delta >= 0 ? 0 : count - 1;
        return Math.Clamp(current + delta, 0, count - 1);
    }
}
