using System.Windows.Controls;

namespace FileDock.App.Views;

/// <summary>
/// 一覧の ListView。アイコン表示のキー操作（FolderView.ViewModes.cs）で、範囲選択の起点（ListBox の AnchorItem）を
/// マウスのクリックと共有するために公開する。
/// </summary>
public sealed class FileListView : ListView
{
    public object? SelectionAnchor
    {
        get => AnchorItem;
        set => AnchorItem = value;
    }

    /// <summary>選択をまとめて置き換える（1 件ずつ足すより速い。Shift+矢印の範囲選択用）。</summary>
    public void SelectRange(System.Collections.IEnumerable items) => SetSelectedItems(items);
}
