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
    public async Task ReleasesBeforeMoveDeleteRename_NotBeforeCopy()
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

        await ops.CopyAsync(null!, [@"C:\a.mp4"], @"C:\dest");
        await ops.MoveAsync(null!, [@"C:\a.mp4"], @"C:\dest");
        await ops.DeleteAsync(null!, [@"C:\b.mp4"], permanent: false);
        await ops.RenameAsync(null!, @"C:\c.mp4", "d.mp4");

        Assert.Equal(["copy", "release", "move", "finished", "release", "delete", "finished", "release", "rename", "finished"], inner.Calls);
        Assert.Equal(@"release:C:\c.mp4", log[^1]);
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
