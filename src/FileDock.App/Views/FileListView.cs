using System.Windows.Controls;

namespace FileDock.App.Views;

/// <summary>
/// 一覧の ListView。アイコン表示のキー操作（FolderView.ViewModes.cs）で、範囲選択の起点（ListBox の AnchorItem）を
/// マウスのクリックと共有するために公開する。
/// </summary>
public sealed class FileListView : ListView
{
    /// <summary>範囲選択の起点を設定する。要素（コンテナ）のある選択中の項目でないと InvalidOperationException。
    /// （AnchorItem の getter は項目ではなく ItemsControl.ItemInfo を返すので、読み出しは公開しない）</summary>
    public void SetSelectionAnchor(object item) => AnchorItem = item;

    /// <summary>選択をまとめて置き換える（1 件ずつ足すより速い。Shift+矢印の範囲選択用）。</summary>
    public void SelectRange(System.Collections.IEnumerable items) => SetSelectedItems(items);

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new FileListViewAutomationPeer(this);
}
