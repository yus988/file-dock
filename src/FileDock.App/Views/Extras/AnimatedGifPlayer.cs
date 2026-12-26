using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Services;

namespace FileDock.App.Views.Extras;

/// <summary>
/// アニメーション GIF の再生。コマの重ね合わせ（位置・消し方）は読み込みの時（UI スレッドの外）に済ませ、
/// 再生は出来上がった画像を遅延の時間ごとに差し替えるだけにする。TryCreate 以外は UI スレッドで呼ぶ。
/// </summary>
public sealed class AnimatedGifPlayer
{
    private const long MaxFileBytes = 256L * 1024 * 1024;
    private const long MaxFrameBytes = 256L * 1024 * 1024;
    private const long MaxCanvasPixels = 40_000_000;
    private const int MaxFrames = 4000;
    /// <summary>全部のコマを収めるために縮小する下限（これより小さくするなら、先頭のコマだけにする）。</summary>
    private const int MinLongSide = 240;

    private readonly IReadOnlyList<BitmapSource> _frames;
    private readonly IReadOnlyList<TimeSpan> _delays;
    private DispatcherTimer? _timer;
    private Image? _image;
    private int _index;

    private AnimatedGifPlayer(IReadOnlyList<BitmapSource> frames, IReadOnlyList<TimeSpan> delays, int width, int height)
    {
        _frames = frames;
        _delays = delays;
        PixelWidth = width;
        PixelHeight = height;
    }

    /// <summary>元の画像の大きさ。</summary>
    public int PixelWidth { get; }
    public int PixelHeight { get; }

    internal IReadOnlyList<BitmapSource> Frames => _frames;
    internal IReadOnlyList<TimeSpan> Delays => _delays;

    /// <summary>読み込む（UI スレッドの外で呼ぶ）。1 コマ・読めない・大きすぎるものは null（静止画として出す）。</summary>
    public static AnimatedGifPlayer? TryCreate(string path, int maxLongSide, CancellationToken ct)
    {
        try
        {
            byte[] bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (file.Length > MaxFileBytes) return null;
                bytes = new byte[file.Length];
                file.ReadExactly(bytes);
            }
            if (!bytes.AsSpan().StartsWith("GIF8"u8) || bytes.Length < 13) return null;
            // 論理画面の大きさ
            int width = bytes[6] | (bytes[7] << 8), height = bytes[8] | (bytes[9] << 8);
            if (width == 0 || height == 0 || (long)width * height > MaxCanvasPixels) return null;

            ct.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var count = Math.Min(decoder.Frames.Count, MaxFrames);
            if (count < 2) return null;

            var (outWidth, outHeight, kept) = Fit(width, height, count, Math.Max(1, maxLongSide));
            var canvas = new int[width * height];
            var frames = new List<BitmapSource>(kept);
            var delays = new List<TimeSpan>(kept);
            for (var i = 0; i < kept; i++)
            {
                ct.ThrowIfCancellationRequested();
                var frame = decoder.Frames[i];
                var metadata = frame.Metadata as BitmapMetadata;
                var left = Query(metadata, "/imgdesc/Left");
                var top = Query(metadata, "/imgdesc/Top");
                var delay = Query(metadata, "/grctlext/Delay"); // 1/100 秒
                var disposal = Query(metadata, "/grctlext/Disposal");

                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int frameWidth = converted.PixelWidth, frameHeight = converted.PixelHeight;
                if ((long)frameWidth * frameHeight > MaxCanvasPixels) return null;
                var pixels = new int[frameWidth * frameHeight];
                converted.CopyPixels(pixels, frameWidth * 4, 0);

                // 3 = このコマを出した後、出す前の画面に戻す
                var previous = disposal == 3 ? (int[])canvas.Clone() : null;
                var copyWidth = Math.Min(frameWidth, width - left);
                var copyHeight = Math.Min(frameHeight, height - top);
                for (var y = 0; y < copyHeight; y++)
                {
                    for (var x = 0; x < copyWidth; x++)
                    {
                        var pixel = pixels[y * frameWidth + x];
                        if (pixel >>> 24 != 0) canvas[(top + y) * width + left + x] = pixel;
                    }
                }

                frames.Add(Snapshot(canvas, width, height, outWidth, outHeight));
                // 20 ms 未満はブラウザと同じく 100 ms とみなす
                delays.Add(TimeSpan.FromMilliseconds(delay < 2 ? 100 : delay * 10));

                if (previous is not null) canvas = previous;
                else if (disposal == 2)
                {
                    // 2 = コマの範囲を透明に戻す
                    for (var y = 0; y < copyHeight; y++) Array.Clear(canvas, (top + y) * width + left, Math.Max(0, copyWidth));
                }
            }
            return new AnimatedGifPlayer(frames, delays, width, height);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Info($"GIF を再生できません: {ex.Message}");
            return null;
        }
    }

    /// <summary>コマの合計が上限に収まる大きさと数。縮小しても収まらなければ、先頭から入るだけ。</summary>
    internal static (int Width, int Height, int Frames) Fit(int width, int height, int count, int maxLongSide)
    {
        var longSide = Math.Max(width, height);
        var scale = Math.Min(1.0, (double)maxLongSide / longSide);
        var needed = 4.0 * width * height * scale * scale * count;
        if (needed > MaxFrameBytes) scale = Math.Max(scale * Math.Sqrt(MaxFrameBytes / needed), Math.Min(scale, (double)MinLongSide / longSide));
        var outWidth = Math.Max(1, (int)(width * scale));
        var outHeight = Math.Max(1, (int)(height * scale));
        return (outWidth, outHeight, (int)Math.Max(1, Math.Min(count, MaxFrameBytes / (4L * outWidth * outHeight))));
    }

    /// <summary>いまの画面を、出力の大きさに（面積で平均して）縮めた画像にする。</summary>
    private static BitmapSource Snapshot(int[] canvas, int width, int height, int outWidth, int outHeight)
    {
        int[] pixels;
        if (outWidth == width && outHeight == height) pixels = canvas;
        else
        {
            pixels = new int[outWidth * outHeight];
            for (var y = 0; y < outHeight; y++)
            {
                int y0 = (int)((long)y * height / outHeight), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * height / outHeight));
                for (var x = 0; x < outWidth; x++)
                {
                    int x0 = (int)((long)x * width / outWidth), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * width / outWidth));
                    long a = 0, r = 0, g = 0, b = 0;
                    for (var sy = y0; sy < y1; sy++)
                    {
                        for (var sx = x0; sx < x1; sx++)
                        {
                            var p = (uint)canvas[sy * width + sx];
                            var alpha = p >> 24;
                            a += alpha;
                            r += ((p >> 16) & 255) * alpha;
                            g += ((p >> 8) & 255) * alpha;
                            b += (p & 255) * alpha;
                        }
                    }
                    if (a == 0) continue;
                    var area = (y1 - y0) * (x1 - x0);
                    pixels[y * outWidth + x] = unchecked((int)(((uint)(a / area) << 24) | ((uint)(r / a) << 16) | ((uint)(g / a) << 8) | (uint)(b / a)));
                }
            }
        }
        // BitmapSource.Create は画素を写すので、canvas は使い回せる
        var image = BitmapSource.Create(outWidth, outHeight, 96, 96, PixelFormats.Bgra32, null, pixels, outWidth * 4);
        image.Freeze();
        return image;
    }

    private static int Query(BitmapMetadata? metadata, string query)
    {
        if (metadata is null || !metadata.ContainsQuery(query)) return 0;
        return metadata.GetQuery(query) switch { ushort u => u, byte b => b, _ => 0 };
    }

    /// <summary>image に出して再生する（Pause の後は、止めたコマから続ける）。</summary>
    public void Attach(Image image)
    {
        _timer?.Stop();
        _image = image;
        image.Source = _frames[_index];
        _timer ??= CreateTimer();
        // 先頭のコマしか持てなかったものは動かさない
        if (_frames.Count < 2) return;
        _timer.Interval = _delays[_index];
        _timer.Start();
    }

    public void Pause() => _timer?.Stop();

    /// <summary>止めて Image から外す。</summary>
    public void Stop()
    {
        _timer?.Stop();
        if (_image is not null && _image.Source == _frames[_index]) _image.Source = null;
        _image = null;
        _index = 0;
    }

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render);
        timer.Tick += (_, _) => Advance();
        return timer;
    }

    private void Advance()
    {
        if (_image is null || _timer is null) return;
        _index = (_index + 1) % _frames.Count;
        _image.Source = _frames[_index];
        _timer.Interval = _delays[_index];
    }
}
