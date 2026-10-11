using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.App.Services;
using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>
/// プレビューのシェルのサムネイル（DESIGN 4.14）: Office・PSD・Affinity・STL など、サムネイル ハンドラーがある種類を
/// パネルの大きさ（物理ピクセル、256 刻み、最大 2048）で取り、画像と同じように出す（収まるよう縮小、取れた大きさより拡大しない）。
/// 実物のサムネイルだけを頼む（アイコンしか無ければ何も出さない）。UI スレッド外で取り、選択が変わったら取り消す。キャッシュは ThumbnailCache。
/// </summary>
public partial class PreviewPanel
{
    /// <summary>頼んだ大きさ（0 = サムネイルを出していない）。</summary>
    private int _thumbnailSize;
    /// <summary>取れたサムネイルの長辺。頼んだ大きさより小さければ、それ以上大きくは取れない。</summary>
    private int _thumbnailLongSide;

    /// <summary>キャプチャ・確認用: 出しているサムネイルの大きさ（"1024→768x1024"。出していなければ "-"）。</summary>
    internal string ThumbnailDescription => _thumbnailSize > 0 && PictureImage.Source is BitmapSource b
        ? $"{_thumbnailSize}->{b.PixelWidth}x{b.PixelHeight}"
        : "-";

    private int ThumbnailRequestSize()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return ThumbnailCache.PreviewSize(Math.Max(ContentHost.ActualWidth * dpi.DpiScaleX, ContentHost.ActualHeight * dpi.DpiScaleY));
    }

    private async Task ShowThumbnailAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var size = ThumbnailRequestSize();
        ImageSource? image;
        try
        {
            image = await ThumbnailCache.For(_services).GetPreviewAsync(item.FullPath, item.LastWriteTime, size, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!IsCurrent(gen)) return;
        if (image is not BitmapSource bitmap)
        {
            await ShowNoPreviewAsync(item, gen, ct);
            return;
        }
        PictureImage.Source = bitmap;
        _thumbnailSize = size;
        _thumbnailLongSide = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
    }

    /// <summary>パネルが広がって、取ったサムネイルでは粗くなるなら大きく取り直す（取れた大きさが頼んだ大きさに届いていたときだけ）。</summary>
    private void ReloadThumbnailIfTooSmall()
    {
        if (_item is not { } item || _thumbnailSize == 0 || _thumbnailLongSide < _thumbnailSize) return;
        var want = ThumbnailRequestSize();
        if (want <= _thumbnailSize) return;
        _ = ReloadThumbnailAsync(item, want, _generation, _cts?.Token ?? CancellationToken.None);
    }

    private async Task ReloadThumbnailAsync(FileItemViewModel item, int size, int gen, CancellationToken ct)
    {
        try
        {
            var image = await ThumbnailCache.For(_services).GetPreviewAsync(item.FullPath, item.LastWriteTime, size, ct);
            if (!IsCurrent(gen) || image is not BitmapSource bitmap) return;
            PictureImage.Source = bitmap;
            _thumbnailSize = size;
            _thumbnailLongSide = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
    }

    private void ClearThumbnail()
    {
        _thumbnailSize = 0;
        _thumbnailLongSide = 0;
    }
}
