using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>材質に貼る画像を画素にする。PNG・JPEG・BMP・TIFF・DDS などは Windows の画像の機能（WIC）、TGA は自前で読む。</summary>
public static class TextureDecoder
{
    private const long MaxFileSize = 512L << 20;

    /// <summary>モデルが使う画像を全部読む。読めない画像は戻り値に入らない。</summary>
    public static Dictionary<ModelTexture, TextureImage> DecodeAll(IReadOnlyList<ModelPart> parts, CancellationToken ct, out int failed)
    {
        var textures = parts.Where(p => p.CornerTexCoords is not null && p.Materials is not null)
            .SelectMany(p => p.Materials!).Select(m => m.Texture).OfType<ModelTexture>().Distinct().ToList();
        var result = new Dictionary<ModelTexture, TextureImage>();
        // 枚数が多いモデルは、1 枚ごとを小さくしてメモリを抑える
        var limit = textures.Count switch { <= 8 => 2048, <= 32 => 1024, _ => 512 };
        var errors = 0;
        Parallel.ForEach(textures, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, texture =>
        {
            if (Decode(texture, limit) is { } image)
            {
                lock (result) result[texture] = image;
            }
            else
            {
                Interlocked.Increment(ref errors);
            }
        });
        failed = errors;
        return result;
    }

    public static TextureImage? Decode(ModelTexture texture, int maxSize)
    {
        try
        {
            var data = texture.Data;
            if (data is null)
            {
                var info = new FileInfo(texture.FilePath!);
                if (!info.Exists || info.Length > MaxFileSize) return null;
                using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                data = new byte[stream.Length];
                stream.ReadExactly(data);
            }
            if (data.Length < 4) return null;
            return DecodeWic(data, maxSize) ?? DecodeTga(data, maxSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static TextureImage? DecodeWic(byte[] data, int maxSize)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            BitmapSource source = frame;
            var scale = Math.Min(1.0, maxSize / (double)Math.Max(frame.PixelWidth, frame.PixelHeight));
            if (scale < 1) source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight;
            var pixels = new uint[w * h];
            source.CopyPixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
            return new TextureImage(w, h, pixels);
        }
        catch (Exception ex) when (ex is FileFormatException or NotSupportedException or System.Runtime.InteropServices.COMException or ArgumentException
            or OverflowException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>TGA（ゲーム用のモデルでよく使う）。カラー・白黒・色の表と、それぞれの連長圧縮。</summary>
    internal static TextureImage? DecodeTga(byte[] d, int maxSize)
    {
        if (d.Length < 18) return null;
        int idLength = d[0], mapType = d[1], type = d[2];
        int mapCount = d[5] | d[6] << 8, mapFirst = d[3] | d[4] << 8, mapBits = d[7];
        int w = d[12] | d[13] << 8, h = d[14] | d[15] << 8, bits = d[16], flags = d[17];
        if (w == 0 || h == 0 || mapType > 1 || type is not (1 or 2 or 3 or 9 or 10 or 11)) return null;
        var kind = type & 7;
        if (kind == 1 ? bits != 8 || mapType != 1 || mapBits is not (15 or 16 or 24 or 32) : kind == 3 ? bits is not (8 or 16) : bits is not (15 or 16 or 24 or 32)) return null;
        var p = 18 + idLength;
        var mapBytes = (mapBits + 7) / 8;
        var map = p;
        if (mapType == 1) p += mapCount * mapBytes;
        var bytes = (bits + 7) / 8;
        if (p > d.Length || (long)w * h > 1 << 28) return null;
        // アルファの桁数が 0 の 32 ビットは、アルファを見ない
        var alphaBits = flags & 0x0F;
        uint Color(int at, int depth)
        {
            switch (depth)
            {
                case 15 or 16:
                    var v = d[at] | d[at + 1] << 8;
                    uint r5 = (uint)(v >> 10 & 31), g5 = (uint)(v >> 5 & 31), b5 = (uint)(v & 31);
                    return 0xFF000000u | (r5 << 3 | r5 >> 2) << 16 | (g5 << 3 | g5 >> 2) << 8 | (b5 << 3 | b5 >> 2);
                case 24:
                    return 0xFF000000u | (uint)d[at + 2] << 16 | (uint)d[at + 1] << 8 | d[at];
                default:
                    return (alphaBits == 0 ? 0xFFu : d[at + 3]) << 24 | (uint)d[at + 2] << 16 | (uint)d[at + 1] << 8 | d[at];
            }
        }
        uint Pixel(int at)
        {
            if (kind == 2) return Color(at, bits);
            if (kind == 3) return (bits == 16 ? (uint)d[at + 1] : 0xFFu) << 24 | d[at] * 0x010101u;
            var i = d[at] - mapFirst;
            return i >= 0 && i < mapCount && map + (i + 1) * mapBytes <= d.Length ? Color(map + i * mapBytes, mapBits) : 0xFF000000u;
        }
        var pixels = new uint[w * h];
        var n = 0;
        if (type < 8)
        {
            for (; n < pixels.Length && p + bytes <= d.Length; n++, p += bytes) pixels[n] = Pixel(p);
        }
        else
        {
            while (n < pixels.Length && p < d.Length)
            {
                var head = d[p++];
                var count = Math.Min((head & 0x7F) + 1, pixels.Length - n);
                if ((head & 0x80) != 0)
                {
                    if (p + bytes > d.Length) break;
                    var c = Pixel(p);
                    p += bytes;
                    pixels.AsSpan(n, count).Fill(c);
                    n += count;
                }
                else
                {
                    for (var i = 0; i < count && p + bytes <= d.Length; i++, p += bytes) pixels[n++] = Pixel(p);
                }
            }
        }
        if (n < pixels.Length / 2) return null;
        // 並びは左下から（5 ビット目が立っていれば左上から）
        if ((flags & 0x20) == 0)
        {
            for (var y = 0; y < h / 2; y++)
            {
                var a = pixels.AsSpan(y * w, w);
                var b = pixels.AsSpan((h - 1 - y) * w, w);
                var copy = a.ToArray();
                b.CopyTo(a);
                copy.CopyTo(b);
            }
        }
        if ((flags & 0x10) != 0)
        {
            for (var y = 0; y < h; y++) pixels.AsSpan(y * w, w).Reverse();
        }
        var image = new TextureImage(w, h, pixels);
        var level = 0;
        while (level + 1 < image.LevelCount && Math.Max(image.WidthOf(level), image.HeightOf(level)) > maxSize) level++;
        return level == 0 ? image : new TextureImage(image.WidthOf(level), image.HeightOf(level), image.Level(level));
    }
}
