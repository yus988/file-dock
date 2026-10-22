using System.Windows;
using System.Windows.Documents;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.Views;

namespace FileDock.App;

/// <summary>
/// クイックルック（DESIGN 4.15）の配線: 一覧の Space の頼みで、その一覧のウィンドウの中身に重ねて出す。
/// 開いている間はプレビュー パネルを一時停止する（同時に再生しない）。最小化で再生を一時停止。
/// </summary>
public partial class MainWindow
{
    private QuickLookView? _quickLook;
    private QuickLookAdorner? _quickLookAdorner;

    /// <summary>クイックルック（開いたことが無ければ null。キャプチャ・確認用）。</summary>
    internal QuickLookView? QuickLook => _quickLook;

    /// <summary>コンストラクタから、プレビューの配線の後に呼ぶ。</summary>
    private void InitializeQuickLook()
    {
        EventHandler<FolderView> onRequested = (_, view) => OpenQuickLook(view);
        QuickLookHub.OpenRequested += onRequested;
        Closed += (_, _) => QuickLookHub.OpenRequested -= onRequested;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) _quickLook?.PausePlayback();
        };
        _dock.FloatingWindowOpened += (_, w) => w.StateChanged += (_, _) =>
        {
            if (w.WindowState == WindowState.Minimized) _quickLook?.PausePlayback();
        };
    }

    /// <summary>view で選んでいる項目をクイックルックで出す（選択が無ければ何もしない）。</summary>
    internal void OpenQuickLook(FolderView view)
    {
        if (view.QuickLookTarget is not { } item) return;
        if (Window.GetWindow(view) is not { Content: UIElement root } || AdornerLayer.GetAdornerLayer(root) is not { } layer) return;
        if (_quickLook is null)
        {
            _quickLook = new QuickLookView(_services, _tabs);
            _quickLook.Closed += (_, closedView) => OnQuickLookClosed(closedView);
        }
        var fill = _services.Settings.QuickLookFillWindow;
        _quickLook.SetFillWindow(fill);
        if (_quickLookAdorner is null || !ReferenceEquals(_quickLookAdorner.AdornedElement, root))
        {
            RemoveQuickLookAdorner();
            _quickLookAdorner = new QuickLookAdorner(root, _quickLook);
            layer.Add(_quickLookAdorner);
        }
        // ウィンドウいっぱいのときもタイトル バー（移動・最小化・閉じる）は覆わない
        _quickLookAdorner.TopInset = fill ? () => TitleBarBottom(root) : null;
        _quickLookAdorner.InvalidateMeasure();
        _previewPanel.Suspended = true;
        _quickLook.Open(view, item);
    }

    /// <summary>root の中のタイトル バーの下端（無ければ 0）。</summary>
    private static double TitleBarBottom(UIElement root)
    {
        if (FolderView.FindDescendant<WindowTitleBar>(root) is not { IsVisible: true } bar) return 0;
        return Math.Max(0, bar.TranslatePoint(new Point(0, bar.ActualHeight), root).Y);
    }

    private void OnQuickLookClosed(FolderView view)
    {
        RemoveQuickLookAdorner();
        _previewPanel.Suspended = false;
        view.FocusList();
    }

    private void RemoveQuickLookAdorner()
    {
        if (_quickLookAdorner is not { } adorner) return;
        AdornerLayer.GetAdornerLayer(adorner.AdornedElement)?.Remove(adorner);
        adorner.Detach();
        _quickLookAdorner = null;
    }
}
