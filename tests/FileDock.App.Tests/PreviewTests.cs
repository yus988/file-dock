using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileDock.App.Docking;
using FileDock.App.Services;
using FileDock.App.Workspace;
using FileDock.Shell;

namespace FileDock.App.Tests;

public sealed class PreviewImageLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));

    public PreviewImageLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
    }

    private static BitmapSource Solid(int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x40;
            pixels[i + 1] = 0x80;
            pixels[i + 2] = 0xC0;
            pixels[i + 3] = 0xFF;
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    }

    private string SavePng(string name, int width, int height)
    {
        var path = Path.Combine(_dir, name);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Solid(width, height)));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    [Fact]
    public void Load_DownscalesLongSideAndReportsOriginalSize()
    {
        var path = SavePng("wide.png", 1200, 600);
        var image = PreviewImageLoader.Load(path, 300);
        Assert.NotNull(image);
        Assert.Equal(1200, image!.PixelWidth);
        Assert.Equal(600, image.PixelHeight);
        Assert.Equal(300, image.Image.PixelWidth);
        Assert.Equal(150, image.Image.PixelHeight);
        Assert.True(image.Image.IsFrozen);
    }

    [Fact]
    public void Load_TallImageUsesHeightAndNeverUpscales()
    {
        var tall = PreviewImageLoader.Load(SavePng("tall.png", 100, 400), 200)!;
        Assert.Equal(200, tall.Image.PixelHeight);
        var small = PreviewImageLoader.Load(SavePng("small.png", 40, 30), 1000)!;
        Assert.Equal(40, small.Image.PixelWidth);
    }

    [Fact]
    public void Load_ClampsToMaxDecodeSize()
    {
        var image = PreviewImageLoader.Load(SavePng("huge.png", 3000, 100), 99_999)!;
        Assert.Equal(PreviewImageLoader.MaxDecodeSize, image.Image.PixelWidth);
    }

    [Fact]
    public void Load_DoesNotKeepFileLocked()
    {
        var path = SavePng("lock.png", 64, 64);
        Assert.NotNull(PreviewImageLoader.Load(path, 64));
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Load_AppliesExifOrientation()
    {
        var path = Path.Combine(_dir, "rotated.jpg");
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6); // 90° 回転
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Solid(200, 100), null, metadata, null));
        using (var stream = File.Create(path)) encoder.Save(stream);

        var image = PreviewImageLoader.Load(path, 1000)!;
        Assert.Equal(100, image.PixelWidth);
        Assert.Equal(200, image.PixelHeight);
        Assert.Equal(100, image.Image.PixelWidth);
        Assert.Equal(200, image.Image.PixelHeight);
    }

    /// <summary>64x32 の左上 16x16 に赤い印。各向きで補正後に印が来る角（T/B + L/R）。</summary>
    [Theory]
    [InlineData(1, "TL")]
    [InlineData(2, "TR")]
    [InlineData(3, "BR")]
    [InlineData(4, "BL")]
    [InlineData(5, "TL")]
    [InlineData(6, "TR")]
    [InlineData(7, "BR")]
    [InlineData(8, "BL")]
    public void Load_ExifOrientation_PutsMarkerInTheRightCorner(int orientation, string corner)
    {
        const int w = 64, h = 32;
        var stride = w * 4;
        var pixels = new byte[stride * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * stride + x * 4;
                var marker = x < 16 && y < 16;
                pixels[i] = marker ? (byte)0 : (byte)0xFF;     // B
                pixels[i + 1] = marker ? (byte)0 : (byte)0xFF; // G
                pixels[i + 2] = 0xFF;                          // R
                pixels[i + 3] = 0xFF;
            }
        }
        var path = Path.Combine(_dir, $"orient{orientation}.jpg");
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)orientation);
        var encoder = new JpegBitmapEncoder { QualityLevel = 100 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride), null, metadata, null));
        using (var stream = File.Create(path)) encoder.Save(stream);

        var image = PreviewImageLoader.Load(path, 1000)!.Image;
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        bool IsMarker(int x, int y)
        {
            var px = new byte[4];
            bgra.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
            return px[0] < 0x60 && px[1] < 0x60 && px[2] > 0xA0;
        }
        int rw = bgra.PixelWidth, rh = bgra.PixelHeight;
        var corners = new Dictionary<string, (int X, int Y)>
        {
            ["TL"] = (4, 4), ["TR"] = (rw - 5, 4), ["BL"] = (4, rh - 5), ["BR"] = (rw - 5, rh - 5),
        };
        foreach (var (name, (x, y)) in corners) Assert.Equal(name == corner, IsMarker(x, y));
    }

    [Fact]
    public void Load_HighDpiImage_DisplaysAtPixelSize()
    {
        // 300dpi の画像も DIP の大きさ = ピクセル数（96dpi 扱い）。縮小しかしない表示で小さく出ないように
        var path = Path.Combine(_dir, "dpi300.png");
        var source = Solid(600, 400);
        var stride = 600 * 4;
        var pixels = new byte[stride * 400];
        source.CopyPixels(pixels, stride, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(600, 400, 300, 300, PixelFormats.Bgra32, null, pixels, stride)));
        using (var stream = File.Create(path)) encoder.Save(stream);

        var image = PreviewImageLoader.Load(path, 300)!.Image;
        Assert.Equal(300, image.PixelWidth);
        Assert.Equal(300, image.Width, 3);
        Assert.Equal(200, image.Height, 3);
        Assert.True(image.IsFrozen);
    }

    [Fact]
    public void Load_ReturnsNullForNonImage()
    {
        var path = Path.Combine(_dir, "fake.png");
        File.WriteAllText(path, "not an image");
        Assert.Null(PreviewImageLoader.Load(path, 100));
    }
}

public class PreviewLayoutTests
{
    [Fact]
    public void AddPreview_PutsPanelRightOfDocumentsKeepingSideColumn()
    {
        var qa = new DockItem(DefaultLayout.QuickAccessId, DockItemKind.Panel);
        var tags = new DockItem(DefaultLayout.TagsId, DockItemKind.Panel);
        var preview = new DockItem(DefaultLayout.PreviewId, DockItemKind.Panel);
        var (layout, documents) = DefaultLayout.Build(qa, tags);

        DefaultLayout.AddPreview(layout, preview);

        var root = Assert.IsType<DockSplit>(layout.Root);
        Assert.Equal(3, root.Children.Count);
        Assert.Same(documents, root.Children[1]);
        var group = Assert.IsType<DockGroup>(root.Children[2]);
        Assert.Same(preview, group.ActiveItem);
        Assert.Equal(DefaultLayout.SideColumnRatio, root.Ratios[0], 3);
        Assert.Equal(DefaultLayout.PreviewRatio, root.Ratios[2], 3);
        Assert.Equal(1.0, root.Ratios.Sum(), 6);
    }
}

public class LockReleasingFileOperationsTests
{
    private sealed class FakeOperations : IFileOperations
    {
        public List<string> Calls { get; } = [];

        private Task<FileOperationResult> Done(string call)
        {
            Calls.Add(call);
            return Task.FromResult(new FileOperationResult(true, false, []));
        }

        public Task<FileOperationResult> CopyAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder) => Done("copy");
        public Task<FileOperationResult> MoveAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder) => Done("move");
        public Task<FileOperationResult> DeleteAsync(Window owner, IReadOnlyList<string> paths, bool permanent) => Done("delete");
        public Task<FileOperationResult> RenameAsync(Window owner, string path, string newName) => Done("rename");
        public string CreateFolder(string parentFolder, string baseName = "新しいフォルダー") => Path.Combine(parentFolder, baseName);
        public string CreateFile(string parentFolder, string baseName = "新しいテキスト ドキュメント.txt") => Path.Combine(parentFolder, baseName);
    }

    [Fact]
    public async Task ReleasesBeforeEveryOperation_IncludingCopyAndMoveDestinations()
    {
        var inner = new FakeOperations();
        var log = new List<string>();
        var ops = new LockReleasingFileOperations(inner,
            paths =>
            {
                log.Add("release:" + string.Join(",", paths));
                inner.Calls.Add("release");
                return true;
            },
            paths => inner.Calls.Add("finished"),
            TimeSpan.Zero);

        await ops.CopyAsync(null!, [@"C:\src\a.mp4"], @"C:\dest");
        await ops.MoveAsync(null!, [@"C:\src\a.mp4"], @"C:\dest");
        await ops.DeleteAsync(null!, [@"C:\b.mp4"], permanent: false);
        await ops.RenameAsync(null!, @"C:\c.mp4", "d.mp4");

        Assert.Equal(["release", "copy", "finished", "release", "move", "finished", "release", "delete", "finished", "release", "rename", "finished"], inner.Calls);
        // コピーは置き換えられうる移動先だけ、移動は元と移動先の両方
        Assert.Equal(@"release:C:\dest\a.mp4", log[0]);
        Assert.Equal(@"release:C:\src\a.mp4,C:\dest\a.mp4", log[1]);
        Assert.Equal(@"release:C:\c.mp4", log[^1]);
    }

    [Fact]
    public void Destinations_UseEachSourceName_FoldersToo()
    {
        Assert.Equal([@"D:\out\x.wav", @"D:\out\sub"], LockReleasingFileOperations.Destinations([@"C:\a\x.wav", @"C:\a\sub\"], @"D:\out"));
    }

    [Fact]
    public async Task NothingReleased_NoFinishedNotification()
    {
        var inner = new FakeOperations();
        var finished = 0;
        var ops = new LockReleasingFileOperations(inner, _ => false, _ => finished++, TimeSpan.Zero);
        await ops.DeleteAsync(null!, [@"C:\x.txt"], permanent: true);
        Assert.Equal(["delete"], inner.Calls);
        Assert.Equal(0, finished);
    }
}

public class PreviewThumbnailSizeTests
{
    [Theory]
    [InlineData(0, 256)]
    [InlineData(double.NaN, 256)]
    [InlineData(100, 256)]
    [InlineData(256, 256)]
    [InlineData(257, 512)]
    [InlineData(700.5, 768)]
    [InlineData(2048, 2048)]
    [InlineData(5000, 2048)]
    public void PreviewSize_RoundsUpTo256Steps(double longSide, int expected) =>
        Assert.Equal(expected, ThumbnailCache.PreviewSize(longSide));
}
