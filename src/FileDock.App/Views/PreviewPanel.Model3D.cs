using System.Windows;
using System.Windows.Controls;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Model3D.Wpf;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの 3D モデル（DESIGN 4.14）: STL・OBJ・3MF・STEP・IGES・FBX・Blender・Fusion を回して見る（ModelViewport。CPU のソフトウェア描画）。
/// 読み込みは UI スレッドの外で、選択が変わったら取り消す（STEP の変換プログラムも止める）。
/// 読めなければ一行の注記と、シェルのサムネイルがあればそれを出す。ツールバーの「ビューアーで開く」で FileDock3D.exe を開く。
/// </summary>
public partial class PreviewPanel
{
    private ModelViewport? _modelView;
    private string? _modelPath;

    /// <summary>キャプチャ・確認用: 出している 3D の表示（作っていなければ null）。</summary>
    internal ModelViewport? ModelView => _modelView;

    /// <summary>キャプチャ・確認用: 3D モデルの読み込みの結果（"loading" "shown" "failed: …" "-"）。</summary>
    internal string ModelState { get; private set; } = "-";

    /// <summary>STEP の変換プログラムが読んでいるファイル（ファイルを手放す頼みの判断用）。</summary>
    private string? ModelBusyPath => _modelView?.LoadingPath;

    private ModelViewport EnsureModelView()
    {
        if (_modelView is not null) return _modelView;
        _modelView = new ModelViewport { ToolbarExtra = CreateOpenViewerButton(() => _modelPath) };
        ModelHost.Children.Add(_modelView);
        // テーマの切り替え（背景・ツールバーの色はリソースの参照ではなくコードで作るため）
        _services.Theme.Changed += (_, _) => _modelView.RefreshTheme();
        return _modelView;
    }

    /// <summary>「ビューアーで開く」のボタン（3D モデルと図面の表示のツールバーの右端）。</summary>
    private Button CreateOpenViewerButton(Func<string?> path)
    {
        var button = new Button
        {
            // OpenInNewWindow（狭いパネルでも並びに収まるよう記号にする）
            Content = "",
            FontFamily = (System.Windows.Media.FontFamily)FindResource("GlyphFont"),
            FontSize = 13,
            ToolTip = "ビューアーで開く（FileDock 3D Viewer）",
            Width = 28,
            Style = ModelViewport.ToolbarButtonStyle,
        };
        button.Click += (_, _) =>
        {
            if (path() is { } file) OpenInModelViewer(file);
        };
        return button;
    }

    private async Task ShowModelAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var view = EnsureModelView();
        _modelPath = item.FullPath;
        ModelState = "loading";
        ModelHost.Visibility = Visibility.Visible;
        var result = await view.LoadAsync(item.FullPath, ct);
        if (!IsCurrent(gen) || result.Canceled) return;
        if (result.Success)
        {
            ModelState = "shown";
            return;
        }
        ModelState = "failed: " + result.Message;
        AppLog.Info($"3D モデルのプレビュー: {item.FullPath}: {result.Message}");
        ModelHost.Visibility = Visibility.Collapsed;
        view.Clear();
        ShowMessage(result.Message ?? "3D モデルを表示できません");
        await ShowThumbnailAsync(item, gen, ct);
    }

    private void ClearModel()
    {
        _modelView?.Clear();
        ModelHost.Visibility = Visibility.Collapsed;
        _modelPath = null;
        ModelState = "-";
    }

    /// <summary>FileDock3D.exe（FileDock.exe と同じフォルダ）でそのファイルを開く。</summary>
    internal void OpenInModelViewer(string path)
    {
        if (!ModelViewerLauncher.TryOpen(path, out var error)) ShowMessage(error);
    }
}
