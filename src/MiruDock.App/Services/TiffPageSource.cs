using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiruDock.App.Services;

/// <summary>
/// 複数ページの TIFF。ファイルは全部メモリに読んで閉じる。WPF のデコーダーは作ったスレッドでしか使えないので、
/// ページを描くたびに作り直す（中身はそのページだけを読む）。
/// </summary>
public sealed class TiffPageSource : IPageSource
{
    /// <summary>表示するページ数の上限。</summary>
    public const int MaxPages = 200;

    public const long MaxFileBytes = 512L * 1024 * 1024;

    private const long MaxPagePixels = 200_000_000;

    private const BitmapCreateOptions Options = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile byte[]? _bytes;

    private TiffPageSource(byte[] bytes, IReadOnlyList<(double Width, double Height)> sizes, int pageCount)
    {
        _bytes = bytes;
        PageSizes = sizes;
        PageCount = pageCount;
    }

    public IReadOnlyList<(double Width, double Height)> PageSizes { get; }

    public int PageCount { get; }

    /// <summary>開く（UI スレッドの外で呼ぶ）。1 ページだけ・読めない・大きすぎるものは null（ふつうの画像として出す）。</summary>
    public static TiffPageSource? TryOpen(string path, CancellationToken cancellationToken)
    {
        try
        {
            byte[] bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                if (file.Length is > MaxFileBytes or < 8) return null;
                var head = new byte[4];
                file.ReadExactly(head);
                if (!(head.AsSpan().StartsWith("II"u8) || head.AsSpan().StartsWith("MM"u8))) return null;
                file.Position = 0;
                bytes = new byte[file.Length];
                for (var offset = 0; offset < bytes.Length;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = file.Read(bytes, offset, Math.Min(4 * 1024 * 1024, bytes.Length - offset));
                    if (read == 0) throw new EndOfStreamException();
                    offset += read;
                }
            }

            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new TiffBitmapDecoder(stream, Options | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var count = decoder.Frames.Count;
            if (count < 2) return null;
            var sizes = new List<(double, double)>(Math.Min(count, MaxPages));
            for (var i = 0; i < count && i < MaxPages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var frame = decoder.Frames[i];
                // 縦横の解像度が違うもの（FAX など）も正しい形にする
                sizes.Add((Math.Max(1, frame.PixelWidth * 96 / Dpi(frame.DpiX)), Math.Max(1, frame.PixelHeight * 96 / Dpi(frame.DpiY))));
            }
            return new TiffPageSource(bytes, sizes, count);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Info($"TIFF を開けません: {ex.Message}");
            return null;
        }
    }

    private static double Dpi(double dpi) => double.IsFinite(dpi) && dpi >= 1 ? dpi : 96;

    public async Task<BitmapSource?> RenderPageAsync(int index, int pixelWidth, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= PageSizes.Count) return null;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        try
        {
            return await Task.Run(() => Render(index, Math.Clamp(pixelWidth, 16, 4096), cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private BitmapSource? Render(int index, int pixelWidth, CancellationToken cancellationToken)
    {
        if (_bytes is not { } bytes || cancellationToken.IsCancellationRequested) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new TiffBitmapDecoder(stream, Options, BitmapCacheOption.None);
            var frame = decoder.Frames[index];
            if ((long)frame.PixelWidth * frame.PixelHeight > MaxPagePixels) return null;
            var (width, height) = PageSizes[index];
            var pixelHeight = (int)Math.Clamp(Math.Round(pixelWidth * height / width), 1, 16384);
            var scaled = new TransformedBitmap(frame, new ScaleTransform((double)pixelWidth / frame.PixelWidth, (double)pixelHeight / frame.PixelHeight));
            var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            // デコーダーから切り離した画像にする
            var stride = converted.PixelWidth * 4;
            var pixels = new byte[(long)stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            var result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return cancellationToken.IsCancellationRequested ? null : result;
        }
        catch (Exception ex)
        {
            AppLog.Info($"TIFF のページを描画できません: {index + 1}: {ex.Message}");
            return null;
        }
    }

    public void Dispose() => _bytes = null;
}
