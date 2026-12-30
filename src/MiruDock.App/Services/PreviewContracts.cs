using System.Windows.Media.Imaging;

namespace MiruDock.App.Services;

/// <summary>表示部品の読み込みの結果。Message は失敗の理由（そのまま一行で出す）。</summary>
public readonly record struct PreviewLoadResult(bool Success, bool Canceled, string? Message)
{
    public static PreviewLoadResult Ok { get; } = new(true, false, null);
    public static PreviewLoadResult Cancelled { get; } = new(false, true, null);
    public static PreviewLoadResult Failed(string message) => new(false, false, message);
}

/// <summary>
/// ページのある文書（PDF・複数ページの TIFF など）。PagedView が、見えているページだけを頼む。どのスレッドから呼んでもよい。
/// ファイルは開いたままにしない（表示中の上書き・名前変更・削除を妨げない）。
/// </summary>
public interface IPageSource : IDisposable
{
    /// <summary>ページごとの大きさ（DIP 相当、1/96 インチ。回転を反映済み）。</summary>
    IReadOnlyList<(double Width, double Height)> PageSizes { get; }

    /// <summary>文書全体のページ数（PageSizes より多ければ、先頭だけを表示している）。</summary>
    int PageCount { get; }

    /// <summary>ページを幅 pixelWidth（物理ピクセル）で描いた画像（Freeze 済み、96 DPI）。描けない・取り消し・閉じた後は null。</summary>
    Task<BitmapSource?> RenderPageAsync(int index, int pixelWidth, CancellationToken cancellationToken);
}
