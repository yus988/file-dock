using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiruDock.Documents;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Drawings;

/// <summary>
/// 文書の中の画像。同じ画像（ロゴなど）を何度も読まない。大きな写真は、表示に要る大きさまで縮めて読む。描画のスレッドからだけ使う。
/// </summary>
internal sealed class ImageStore
{
    private const long MaxImageBytes = 128L * 1024 * 1024;
    private const long MaxPixels = 100_000_000;
    private const long MaxCachedPixels = 120_000_000;

    // 拡大（400% まで）しても粗くならず、写真だらけの文書でもメモリを使い切らない大きさ
    private const int MaxSide = 2400;

    private readonly Dictionary<string, BitmapSource?> _cache = [];
    private long _cachedPixels;

    /// <summary>読む。読めない形式・壊れているものは null。width・height は表示する大きさ（DIP。メタファイルを描く大きさに使う）。</summary>
    public BitmapSource? Load(OoxmlPackage package, string part, double width, double height)
    {
        if (_cache.TryGetValue(part, out var cached)) return cached;
        BitmapSource? image = null;
        try
        {
            if (package.ReadBytes(part, MaxImageBytes) is { Length: > 4 } bytes) image = Decode(bytes, width, height);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or DocumentReadException))
        {
            // 読めない画像は出さない（WIC のコーデックは、壊れ方によっていろいろな例外を投げる）
        }
        if (image is not null)
        {
            _cachedPixels += (long)image.PixelWidth * image.PixelHeight;
            if (_cachedPixels > MaxCachedPixels)
            {
                _cache.Clear();
                _cachedPixels = (long)image.PixelWidth * image.PixelHeight;
            }
        }
        return _cache[part] = image;
    }

    internal static BitmapSource? Decode(byte[] bytes, double width, double height)
    {
        if (bytes[0] == 0x1F && bytes[1] == 0x8B) bytes = Inflate(bytes); // .emz・.wmz
        if (Metafile.IsMetafile(bytes)) return Metafile.Render(bytes, width, height);
        int pixelWidth, pixelHeight;
        using (var stream = new MemoryStream(bytes, writable: false))
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            (pixelWidth, pixelHeight) = (frame.PixelWidth, frame.PixelHeight);
        }
        if (pixelWidth < 1 || pixelHeight < 1 || (long)pixelWidth * pixelHeight > MaxPixels) return null;
        var image = new BitmapImage();
        using (var stream = new MemoryStream(bytes, writable: false))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (Math.Max(pixelWidth, pixelHeight) > MaxSide)
            {
                if (pixelWidth >= pixelHeight) image.DecodePixelWidth = MaxSide;
                else image.DecodePixelHeight = MaxSide;
            }
            image.StreamSource = stream;
            image.EndInit();
        }
        image.Freeze();
        return image;
    }

    private static byte[] Inflate(byte[] bytes)
    {
        using var source = new GZipStream(new MemoryStream(bytes, writable: false), CompressionMode.Decompress);
        using var result = new MemoryStream();
        var buffer = new byte[64 * 1024];
        for (int n; (n = source.Read(buffer)) > 0;)
        {
            result.Write(buffer, 0, n);
            if (result.Length > MaxImageBytes) throw new InvalidDataException("展開後の画像が大きすぎる");
        }
        return result.ToArray();
    }

    /// <summary>画素を加工する（濃淡・2 色化など）。</summary>
    public static BitmapSource Map(BitmapSource source, Func<Color, Color> convert)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var c = convert(Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]));
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (c.B, c.G, c.R, c.A);
        }
        var result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }
}
