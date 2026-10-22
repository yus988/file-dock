using System.Windows;
using System.Windows.Documents;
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
    // 画面全体に出すときの枠なしのウィンドウ（設定 QuickLookFullScreen。キャプチャモードでは画面に出さないので使わない）
    private Window? _quickLookWindow;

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
        if (Window.GetWindow(view) is not { Content: UIElement root } owner || AdornerLayer.GetAdornerLayer(root) is not { } layer) return;
        if (_quickLook is null)
        {
            _quickLook = new QuickLookView(_services, _tabs);
            _quickLook.Closed += (_, closedView) => OnQuickLookClosed(closedView);
        }
        if (_services.Settings.QuickLookFullScreen && !_services.IsCaptureMode)
        {
            RemoveQuickLookAdorner();
            ShowQuickLookWindow(owner);
        }
        else if (_quickLookAdorner is null || !ReferenceEquals(_quickLookAdorner.AdornedElement, root))
        {
            CloseQuickLookWindow();
            RemoveQuickLookAdorner();
            _quickLookAdorner = new QuickLookAdorner(root, _quickLook);
            layer.Add(_quickLookAdorner);
        }
        _previewPanel.Suspended = true;
        _quickLook.Open(view, item);
    }

    /// <summary>owner のある画面いっぱいの枠なしのウィンドウに出す（タスク バーも覆う）。</summary>
    private void ShowQuickLookWindow(Window owner)
    {
        if (_quickLookWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        var w = new Window
        {
            Title = "クイックルック - FileDock",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.Manual,
            // 最大化する画面を選ぶため、まず owner の中央に小さく置く
            Left = owner.Left + Math.Max(0, owner.ActualWidth / 2 - 50),
            Top = owner.Top + Math.Max(0, owner.ActualHeight / 2 - 50),
            Width = 100,
            Height = 100,
            Content = _quickLook,
        };
        w.SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");
        w.SourceInitialized += (_, _) => w.WindowState = WindowState.Maximized;
        // Alt+F4 などで閉じたときもクイックルックを閉じる
        w.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_quickLookWindow, w)) return;
            _quickLookWindow = null;
            w.Content = null;
            _quickLook?.Close();
        };
        _quickLookWindow = w;
        w.Show();
        w.Activate();
    }

    private void CloseQuickLookWindow()
    {
        if (_quickLookWindow is not { } w) return;
        _quickLookWindow = null;
        w.Content = null;
        w.Owner?.Activate();
        w.Close();
    }

    private void OnQuickLookClosed(FolderView view)
    {
        CloseQuickLookWindow();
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
