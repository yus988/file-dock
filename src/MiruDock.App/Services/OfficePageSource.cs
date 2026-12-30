using System.Windows.Media.Imaging;
using MiruDock.Office;

namespace MiruDock.App.Services;

/// <summary>MiruDock が自分で組んで描く Word・PowerPoint の文書（MiruDock.Office）を、ページの表示につなぐ。</summary>
internal sealed class OfficePageSource(OfficeDocument document, string path) : IPageSource
{
    private bool _reported;

    public IReadOnlyList<(double Width, double Height)> PageSizes => document.PageSizes;

    public int PageCount => document.PageCount;

    public async Task<BitmapSource?> RenderPageAsync(int index, int pixelWidth, CancellationToken cancellationToken)
    {
        var image = await document.RenderPageAsync(index, pixelWidth, cancellationToken).ConfigureAwait(false);
        if (image is null && document.LastError is { } error && !_reported)
        {
            _reported = true;
            AppLog.Error($"文書のページを描画できません: {path}: {index + 1}", error);
        }
        return image;
    }

    public void Dispose() => document.Dispose();
}
