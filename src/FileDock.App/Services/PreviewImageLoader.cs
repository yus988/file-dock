using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileDock.App.Services;

/// <summary>縮小デコードした画像。PixelWidth / PixelHeight は元画像の大きさ（向きの補正後）、DecodedSize は縮小後の長辺。</summary>
public sealed record PreviewImage(BitmapSource Image, int PixelWidth, int PixelHeight, int DecodedSize);

/// <summary>
/// プレビュー用の画像の読み込み（DESIGN 4.14）。UI スレッド外で呼ぶ。
/// 縮小デコード（長辺 maxSize まで）、BitmapCacheOption.OnLoad で読み終えたらファイルを閉じる（ロックしない）。EXIF の向きを補正する。
/// </summary>
public static class PreviewImageLoader
{
    public const int MaxDecodeSize = 2048;

    /// <summary>読めなければ null（WIC のコーデックが無い・壊れている）。</summary>
    public static PreviewImage? Load(string path, int targetSize, CancellationToken cancellationToken = default)
    {
        try
        {
            targetSize = Math.Clamp(targetSize, 16, MaxDecodeSize);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // 1 回目: 大きさと向きだけ（ピクセルは読まない）
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            var orientation = ReadOrientation(frame);
            cancellationToken.ThrowIfCancellationRequested();

            // 2 回目: 長辺を targetSize に縮小してデコード（拡大はしない）
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            var longSide = Math.Max(width, height);
            var decoded = Math.Min(longSide, targetSize);
            if (decoded < longSide)
            {
                if (width >= height) image.DecodePixelWidth = decoded;
                else image.DecodePixelHeight = decoded;
            }
            image.EndInit();
            image.Freeze();

            BitmapSource result = image;
            // 左右反転してから回す: 7（transverse）= 反転 + 90°、5（transpose）= 反転 + 270°
            var rotate = orientation switch { 3 or 4 => 180, 6 or 7 => 90, 8 or 5 => 270, _ => 0 };
            var flip = orientation is 2 or 4 or 5 or 7;
            if (rotate != 0 || flip)
            {
                var group = new TransformGroup();
                if (flip) group.Children.Add(new ScaleTransform(-1, 1));
                if (rotate != 0) group.Children.Add(new RotateTransform(rotate));
                var transformed = new TransformedBitmap(image, group);
                transformed.Freeze();
                result = transformed;
            }
            if (rotate is 90 or 270) (width, height) = (height, width);
            return new PreviewImage(At96Dpi(result), width, height, decoded);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 画像の DPI 情報を 96 に揃える。WPF は DPI 情報で表示の大きさを決めるので、300dpi の画像は
    /// ピクセル数の 1/3 ほどの大きさになり、縮小しかしない表示ではパネルに対して小さく出てしまう。
    /// </summary>
    internal static BitmapSource At96Dpi(BitmapSource source)
    {
        if (Math.Abs(source.DpiX - 96) < 0.5 && Math.Abs(source.DpiY - 96) < 0.5) return source;
        var format = source.Format;
        var stride = (source.PixelWidth * format.BitsPerPixel + 7) / 8;
        var pixels = new byte[(long)stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        var result = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, format, source.Palette, pixels, stride);
        result.Freeze();
        return result;
    }

    /// <summary>EXIF の Orientation（1〜8）。無ければ 1。</summary>
    private static int ReadOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is not BitmapMetadata metadata) return 1;
            foreach (var query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
            {
                if (metadata.ContainsQuery(query) && metadata.GetQuery(query) is ushort value and >= 1 and <= 8) return value;
            }
        }
        catch (Exception)
        {
            // メタデータを読めない形式（BMP など）は向きの補正をしない
        }
        return 1;
    }
}
