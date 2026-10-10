using System.Windows.Controls;
using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>一覧の ▶（MediaPlayButton、DESIGN 4.14）から使う選択。</summary>
public partial class FolderView
{
    /// <summary>その項目だけを選び、キーボードの位置もそこへ移す（▶ はフォーカスを取らないボタンなので、行の選択はここで行う）。</summary>
    internal void SelectForPlayback(FileItemViewModel item)
    {
        SelectOnly([item]);
        if (List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem container) container.Focus();
    }
}
