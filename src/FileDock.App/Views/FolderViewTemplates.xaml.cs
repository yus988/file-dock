using System.Windows;
using System.Windows.Input;

namespace FileDock.App.Views;

/// <summary>アイコン・タイル表示のテンプレート。名前変更の入力欄のイベントは持ち主の FolderView へ渡す。</summary>
public partial class FolderViewTemplates : ResourceDictionary
{
    public FolderViewTemplates()
    {
        InitializeComponent();
    }

    private static FolderView? Owner(object sender) => FolderView.FindAncestor<FolderView>(sender as DependencyObject);

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        => Owner(sender)?.HandleRenameBoxVisibleChanged(sender, e);

    private void OnRenameBoxPreviewKeyDown(object sender, KeyEventArgs e)
        => Owner(sender)?.HandleRenameBoxPreviewKeyDown(sender, e);

    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        => Owner(sender)?.HandleRenameBoxLostFocus(sender, e);
}
