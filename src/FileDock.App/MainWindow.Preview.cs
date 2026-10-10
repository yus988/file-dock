using System.Windows;
using System.Windows.Input;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.Views;
using FileDock.App.Workspace;

namespace FileDock.App;

/// <summary>プレビュー パネル（DESIGN 4.14）の配線: 表示切替（表示メニュー・Alt+P）、最小化で一時停止、一覧の ▶ / ■。</summary>
public partial class MainWindow
{
    private PreviewPanel _previewPanel = null!;
    private DockItem _previewItem = null!;

    internal PreviewPanel PreviewPanel => _previewPanel;

    /// <summary>コンストラクタから、既定レイアウトを組む前に呼ぶ。</summary>
    private void InitializePreview()
    {
        _previewPanel = new PreviewPanel(_services, _tabs);
        _previewItem = DefaultLayout.CreatePreviewItem(_previewPanel);

        ViewMenu.SubmenuOpened += (_, _) => PreviewMenuItem.IsChecked = IsPanelVisible(DefaultLayout.PreviewId);
        PreviewKeyDown += OnPreviewToggleKey;
        _dock.FloatingWindowOpened += (_, w) =>
        {
            w.PreviewKeyDown += OnPreviewToggleKey;
            w.StateChanged += (_, _) =>
            {
                if (w.WindowState == WindowState.Minimized && _dock.WindowOf(_previewItem) == w) _previewPanel.PausePlayback();
            };
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && _dock.WindowOf(_previewItem) == this) _previewPanel.PausePlayback();
        };
        MediaPlaybackHub.PlayRequested += (_, request) => PlayInPreview(request);
        MediaPlaybackHub.StopRequested += (_, _) => _previewPanel.StopFromList();
    }

    /// <summary>一覧の ▶: プレビューが隠れていれば表示してから、その項目を選んで再生する。</summary>
    internal void PlayInPreview(MediaPlayRequest request)
    {
        if (!IsPanelVisible(DefaultLayout.PreviewId)) TogglePanel(DefaultLayout.PreviewId);
        _previewPanel.RequestPlay(request.View, request.Item);
    }

    private void OnPreviewToggleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.P && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            TogglePanel(DefaultLayout.PreviewId);
            e.Handled = true;
        }
    }

    /// <summary>キャプチャ用: プレビューを隠す。</summary>
    internal void HidePreviewForCapture()
    {
        if (IsPanelVisible(DefaultLayout.PreviewId)) TogglePanel(DefaultLayout.PreviewId);
    }

    private void OnTogglePreviewClick(object sender, RoutedEventArgs e) => TogglePanel(DefaultLayout.PreviewId);

    /// <summary>最後の場所が無いとき: フォルダのタブのグループの右（ルートの右端）。</summary>
    private void ShowPreviewAtDefaultPlace() =>
        _dock.AddItemAtRoot(_dock.MainLayout, _previewItem, DockSide.Right, DefaultLayout.PreviewRatio, activate: false);
}
