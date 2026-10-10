using System.Windows.Controls;

namespace FileDock.App;

/// <summary>「表示 > 表示モード」（DESIGN 4.3.1）。アクティブなフォルダ・タグのタブに効く。</summary>
public partial class MainWindow
{
    private MenuItem? _viewModeMenuItem;

    /// <summary>「表示」メニューの末尾に「表示モード」を足す（開くたびにアクティブなタブのモードで作り直す）。</summary>
    private void InstallViewModeMenu()
    {
        _viewModeMenuItem = new MenuItem { Header = "表示モード(_M)" };
        // 空のままだと子メニューの矢印が出ないので、仮の項目を置いておく
        _viewModeMenuItem.Items.Add(new MenuItem { Header = "詳細", IsEnabled = false });
        // 子メニューの Popup も層付きウィンドウにしない（DESIGN 4.12。最上位の項目と同じ扱い）
        _viewModeMenuItem.Loaded += (_, _) =>
        {
            _viewModeMenuItem.ApplyTemplate();
            if (_viewModeMenuItem.Template?.FindName("PART_Popup", _viewModeMenuItem) is System.Windows.Controls.Primitives.Popup { IsOpen: false } popup)
                popup.AllowsTransparency = false;
        };
        ViewMenu.Items.Add(new Separator());
        ViewMenu.Items.Add(_viewModeMenuItem);
        ViewMenu.SubmenuOpened += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, ViewMenu)) return;
            RebuildViewModeMenu();
        };
    }

    private void RebuildViewModeMenu()
    {
        if (_viewModeMenuItem is null) return;
        _viewModeMenuItem.Items.Clear();
        if (_tabs.ActiveFolderView is not { } view)
        {
            _viewModeMenuItem.Items.Add(new MenuItem { Header = "（フォルダーのタブがありません）", IsEnabled = false });
            _viewModeMenuItem.IsEnabled = false;
            return;
        }
        _viewModeMenuItem.IsEnabled = true;
        foreach (var item in view.BuildViewModeMenuItems(includeSort: false)) _viewModeMenuItem.Items.Add(item);
    }
}
