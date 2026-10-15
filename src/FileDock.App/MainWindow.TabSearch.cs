using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using FileDock.App.Docking;
using FileDock.App.Views;

namespace FileDock.App;

/// <summary>
/// タブの検索（Ctrl+E、DESIGN 4.1）の配線: 押したウィンドウ（メイン・フローティング）の中身に重ねて出し、
/// 選んだタブをアクティブにしてそのウィンドウを前面に出す。
/// </summary>
public partial class MainWindow
{
    private TabSearchView? _tabSearch;
    private QuickLookAdorner? _tabSearchAdorner;
    private IInputElement? _tabSearchReturnFocus;

    /// <summary>開いているタブの検索（閉じていれば null。キャプチャ・確認用）。</summary>
    internal TabSearchView? TabSearch => _tabSearchAdorner is null ? null : _tabSearch;

    /// <summary>window の中身にタブの検索を出す。同じウィンドウで開いていれば閉じる。</summary>
    internal void ToggleTabSearch(Window window)
    {
        if (window.Content is not UIElement root || AdornerLayer.GetAdornerLayer(root) is not { } layer) return;
        if (_tabSearchAdorner is { } open)
        {
            var sameWindow = ReferenceEquals(open.AdornedElement, root);
            CloseTabSearch(restoreFocus: sameWindow);
            if (sameWindow) return;
        }
        if (_tabSearch is null)
        {
            _tabSearch = new TabSearchView();
            _tabSearch.Chosen += (_, item) => OnTabSearchChosen(item);
            _tabSearch.Dismissed += (_, _) => CloseTabSearch(restoreFocus: true);
        }
        var entries = _tabs.DocumentItems
            .Where(i => i.Group is not null)
            .Select(i => new TabSearchView.Entry(i, i.Title, i.ToolTip, i.Icon))
            .ToList();
        _tabSearchReturnFocus = Keyboard.FocusedElement;
        _tabSearchAdorner = new QuickLookAdorner(root, _tabSearch);
        layer.Add(_tabSearchAdorner);
        _tabSearch.Open(entries);
    }

    private void OnTabSearchChosen(DockItem item)
    {
        CloseTabSearch(restoreFocus: false);
        if (item.Content is FolderView view) _tabs.ActivateTab(view);
        else _dock.Activate(item, focus: true);
        if (_dock.WindowOf(item) is { } w && !w.IsActive)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }
    }

    private void CloseTabSearch(bool restoreFocus)
    {
        if (_tabSearchAdorner is not { } adorner) return;
        _tabSearchAdorner = null;
        AdornerLayer.GetAdornerLayer(adorner.AdornedElement)?.Remove(adorner);
        adorner.Detach();
        if (restoreFocus && _tabSearchReturnFocus is UIElement { IsVisible: true } back) back.Focus();
        _tabSearchReturnFocus = null;
    }
}
