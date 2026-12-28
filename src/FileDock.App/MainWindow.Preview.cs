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
    private void InitializePreview(System.Windows.Media.Brush iconBrush)
    {
        _previewPanel = new PreviewPanel(_services, _tabs);
        _previewItem = DefaultLayout.CreatePreviewItem(_previewPanel, iconBrush);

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
        ShowPreviewInFront();
        _previewPanel.RequestPlay(request.View, request.Item);
    }

    /// <summary>
    /// プレビューを見える状態にする。レイアウトに無ければ出し、グループの裏のタブならアクティブにし、
    /// 最小化したフローティングウィンドウにあれば元に戻す。
    /// </summary>
    private void ShowPreviewInFront()
    {
        if (!IsPanelVisible(DefaultLayout.PreviewId))
        {
            TogglePanel(DefaultLayout.PreviewId);
            return;
        }
        if (_previewItem.Group is { } g && !ReferenceEquals(g.ActiveItem, _previewItem)) _dock.Activate(_previewItem, focus: false);
        if (_dock.WindowOf(_previewItem) is { WindowState: WindowState.Minimized } w) w.WindowState = WindowState.Normal;
    }

    /// <summary>プレビューがレイアウトにあり、グループの裏に隠れていない（タブとして手前にある）。</summary>
    private bool IsPreviewInFront() =>
        IsPanelVisible(DefaultLayout.PreviewId) && _previewItem.Group is { } g && ReferenceEquals(g.ActiveItem, _previewItem);

    private void OnPreviewToggleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.P && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            // 裏のタブになっていれば隠さずに手前へ出す
            if (IsPanelVisible(DefaultLayout.PreviewId) && !IsPreviewInFront()) ShowPreviewInFront();
            else TogglePanel(DefaultLayout.PreviewId);
            e.Handled = true;
        }
    }

    /// <summary>キャプチャ用: プレビューを隠す。</summary>
    internal void HidePreviewForCapture()
    {
        if (IsPanelVisible(DefaultLayout.PreviewId)) TogglePanel(DefaultLayout.PreviewId);
    }

    /// <summary>キャプチャ用: 左のパネルを隠し、フォルダの一覧とプレビュー（幅の比 previewRatio）だけにする。</summary>
    internal void ShowOnlyListAndPreviewForCapture(double previewRatio)
    {
        foreach (var id in new[] { DefaultLayout.QuickAccessId, DefaultLayout.TagsId })
            if (IsPanelVisible(id)) TogglePanel(id);
        if (!IsPanelVisible(DefaultLayout.PreviewId)) TogglePanel(DefaultLayout.PreviewId);
        if (_dock.MainLayout.Root is not Docking.DockSplit { Ratios.Count: 2 } root) return;
        root.SetRatios([1 - previewRatio, previewRatio]);
        _dock.MainHost.Rebuild();
    }

    private void OnTogglePreviewClick(object sender, RoutedEventArgs e) => TogglePanel(DefaultLayout.PreviewId);

    /// <summary>最後の場所が無いとき: フォルダのタブのグループの右（ルートの右端）。</summary>
    private void ShowPreviewAtDefaultPlace() =>
        _dock.AddItemAtRoot(_dock.MainLayout, _previewItem, DockSide.Right, DefaultLayout.PreviewRatio, activate: false);
}
