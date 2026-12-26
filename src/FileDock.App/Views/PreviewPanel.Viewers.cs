using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views.Extras;
using FileDock.Documents;
using FileDock.Documents.Images;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの、種類ごとの表示部品（DESIGN 4.14.6）: 圧縮ファイルの一覧・メール・フォント。初めて要るときに作って ViewerHost に入れ、使い回す。
/// 画像のうち、動く GIF・複数ページの TIFF・PSD もここ。
/// </summary>
public partial class PreviewPanel
{
    private ArchiveView? _archiveView;
    private MailView? _mailView;
    private FontView? _fontView;
    private FrameworkElement? _viewer;
    private Action? _clearViewer;
    private string? _viewerBusyPath;
    private AnimatedGifPlayer? _gif;

    /// <summary>キャプチャ・確認用: 種類ごとの表示部品の状態（"ArchiveView: shown" "failed: 理由" "-"）。</summary>
    internal string ViewerState { get; private set; } = "-";

    private Task ShowArchiveAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        _archiveView ??= AddViewer(new ArchiveView());
        return ShowViewerAsync(_archiveView, _archiveView.LoadAsync, _archiveView.Clear, item, gen, ct);
    }

    private Task ShowMailAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        _mailView ??= AddViewer(new MailView());
        return ShowViewerAsync(_mailView, _mailView.LoadAsync, _mailView.Clear, item, gen, ct);
    }

    private Task ShowFontAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        _fontView ??= AddViewer(new FontView());
        return ShowViewerAsync(_fontView, _fontView.LoadAsync, _fontView.Clear, item, gen, ct);
    }

    private T AddViewer<T>(T view) where T : FrameworkElement
    {
        view.Visibility = Visibility.Collapsed;
        ViewerHost.Children.Add(view);
        return view;
    }

    /// <summary>表示部品に読み込ませて出す。読めなければ一行の理由と、シェルのサムネイルがあればそれ。出せたら true。</summary>
    private async Task<bool> ShowViewerAsync(FrameworkElement view, Func<string, CancellationToken, Task<PreviewLoadResult>> load, Action clear,
        FileItemViewModel item, int gen, CancellationToken ct, string? path = null)
    {
        path ??= item.FullPath;
        _viewer = view;
        _clearViewer = clear;
        _viewerBusyPath = path;
        ViewerState = "loading";
        view.Visibility = Visibility.Visible;
        ViewerHost.Visibility = Visibility.Visible;
        var result = await load(path, ct);
        if (!IsCurrent(gen) || result.Canceled) return false;
        _viewerBusyPath = null;
        if (result.Success)
        {
            ViewerState = view.GetType().Name + ": shown" + (IsSheetShown ? " " + _sheetView!.StateDescription : string.Empty);
            return true;
        }
        AppLog.Info($"{view.GetType().Name}: {path}: {result.Message}");
        ClearViewer();
        ViewerState = "failed: " + result.Message;
        ShowMessage(result.Message ?? "表示できません");
        await ShowThumbnailAsync(item, gen, ct);
        return false;
    }

    private void ClearViewer()
    {
        _clearViewer?.Invoke();
        _clearViewer = null;
        if (_viewer is not null) _viewer.Visibility = Visibility.Collapsed;
        _viewer = null;
        _viewerBusyPath = null;
        ViewerHost.Visibility = Visibility.Collapsed;
        ViewerState = "-";
        _gif?.Stop();
        _gif = null;
    }

    // ---- 画像のうち、ふつうの読み込みでは足りないもの ----

    private static bool HasExtension(string path, params string[] extensions) =>
        extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>複数ページの TIFF なら、ページで出して true。</summary>
    private async Task<bool> TryShowTiffPagesAsync(string path, int gen, CancellationToken ct)
    {
        if (!HasExtension(path, ".tif", ".tiff")) return false;
        var source = await Task.Run(() => TiffPageSource.TryOpen(path, ct), ct);
        if (source is null) return false;
        if (IsCurrent(gen)) ShowPages(source);
        else source.Dispose();
        return true;
    }

    /// <summary>動く GIF なら、静止画（1 コマ目）を出した後に再生へ切り替える。</summary>
    private async Task TryPlayGifAsync(string path, int gen, CancellationToken ct)
    {
        if (!HasExtension(path, ".gif")) return;
        var size = DecodeSize();
        var player = await Task.Run(() => AnimatedGifPlayer.TryCreate(path, size, ct), ct);
        if (player is null || !IsCurrent(gen)) return;
        _gif = player;
        // 広げても読み直さない（読み直すと静止画に戻る）
        _decodedImageSize = 0;
        player.Attach(PictureImage);
        if (_suspended) player.Pause();
    }

    /// <summary>PSD・PSB の統合画像を出す。無い・対応していない形ならシェルのサムネイル。</summary>
    private async Task ShowPsdAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        BitmapSource? image = null;
        try
        {
            image = await Task.Run(() =>
            {
                if (PsdComposite.Read(path, PreviewImageLoader.MaxDecodeSize, ct) is not { } psd) return null;
                var bitmap = BitmapSource.Create(psd.Width, psd.Height, 96, 96, PixelFormats.Bgra32, null, psd.Bgra, psd.Width * 4);
                bitmap.Freeze();
                return bitmap;
            }, ct);
        }
        catch (DocumentReadException ex)
        {
            AppLog.Info($"PSD のプレビュー: {path}: {ex.Message}");
        }
        if (!IsCurrent(gen)) return;
        if (image is null) await ShowThumbnailAsync(item, gen, ct);
        else PictureImage.Source = image;
    }
}
