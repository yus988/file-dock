using System.Windows;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Model3D.Wpf;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの 2 次元の図面（DESIGN 4.14.2）: DXF を動かして・拡大して見る（DrawingViewport。描画は UI スレッドの外）。
/// 読めなければ一行の注記と、シェルのサムネイルがあればそれを出す。ツールバーの「ビューアーで開く」で FileDock3D.exe を開く。
/// </summary>
public partial class PreviewPanel
{
    private DrawingViewport? _drawingView;
    private string? _drawingPath;

    /// <summary>キャプチャ・確認用: 出している図面の表示（作っていなければ null）。</summary>
    internal DrawingViewport? DrawingView => _drawingView;

    /// <summary>キャプチャ・確認用: 図面の読み込みの結果（"loading" "shown" "failed: …" "-"）。</summary>
    internal string DrawingState { get; private set; } = "-";

    private DrawingViewport EnsureDrawingView()
    {
        if (_drawingView is not null) return _drawingView;
        _drawingView = new DrawingViewport { ToolbarExtra = CreateOpenViewerButton(() => _drawingPath) };
        DrawingHost.Children.Add(_drawingView);
        _services.Theme.Changed += (_, _) => _drawingView.RefreshTheme();
        return _drawingView;
    }

    private async Task ShowDrawingAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var view = EnsureDrawingView();
        _drawingPath = item.FullPath;
        DrawingState = "loading";
        DrawingHost.Visibility = Visibility.Visible;
        var result = await view.LoadAsync(item.FullPath, ct);
        if (!IsCurrent(gen) || result.Canceled) return;
        if (result.Success)
        {
            DrawingState = "shown";
            return;
        }
        DrawingState = "failed: " + result.Message;
        AppLog.Info($"図面のプレビュー: {item.FullPath}: {result.Message}");
        DrawingHost.Visibility = Visibility.Collapsed;
        view.Clear();
        ShowMessage(result.Message ?? "図面を表示できません");
        await ShowThumbnailAsync(item, gen, ct);
    }

    private void ClearDrawing()
    {
        _drawingView?.Clear();
        DrawingHost.Visibility = Visibility.Collapsed;
        _drawingPath = null;
        DrawingState = "-";
    }
}
