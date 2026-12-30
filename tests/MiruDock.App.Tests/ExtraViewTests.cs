using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiruDock.App.Services;
using MiruDock.App.Views.Extras;
using MiruDock.Documents.Archives;
using MiruDock.Documents.Images;

namespace MiruDock.App.Tests;

/// <summary>圧縮ファイル・メール・フォント・複数ページの TIFF・アニメーション GIF の表示部品。</summary>
public sealed class ExtraViewTests : IDisposable
{
    private static readonly string Fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "MiruDockTests", Guid.NewGuid().ToString("N"));

    public ExtraViewTests() => Directory.CreateDirectory(_dir);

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

    private static ArchiveEntry File_(string path, long size = 10) => new(path, size, null, false);

    [Fact]
    public void ArchiveTree_BuildsFoldersAndExpandsSmallArchives()
    {
        var tree = new ArchiveTree([File_("b.txt"), File_("dir/sub/c.txt"), File_("dir/a.txt"), new("dir", 0, null, true)], CancellationToken.None);
        Assert.Equal(["dir", "sub", "c.txt", "a.txt", "b.txt"], tree.VisibleRows().Select(r => r.Name));
        Assert.Equal([0, 1, 2, 1, 0], tree.VisibleRows().Select(r => r.Node.Depth));
    }

    [Fact]
    public void ArchiveTree_LargeArchivesOpenOnlyTheFirstLevel()
    {
        var entries = Enumerable.Range(0, 300).Select(i => File_($"top/inner/{i}.txt")).ToList();
        var tree = new ArchiveTree(entries, CancellationToken.None);
        Assert.Equal(["top", "inner"], tree.VisibleRows().Select(r => r.Name));
    }

    [Fact]
    public void ArchiveSummary()
    {
        var contents = new ArchiveContents([File_("a", 2048)], 1, 2048, 1024, false, false);
        Assert.Equal("1 個のファイル・合計 2 KB（圧縮後 1 KB）", ArchiveView.Summarize(contents));
    }

    [Fact]
    public void Font_ReadsFacesFromACopy()
    {
        var faces = FontFaces.Load(Path.Combine(Fonts, "msgothic.ttc"), CancellationToken.None);
        Assert.True(faces.Count >= 3);
        Assert.Equal(faces.Count, faces.Select(f => f.Title).Distinct().Count());
        Assert.StartsWith(FontFaces.CopyRoot, faces[0].Typeface.FontUri.LocalPath);

        // 元のファイルは掴まない
        var own = Path.Combine(_dir, "own.ttf");
        File.Copy(Path.Combine(Fonts, "arial.ttf"), own);
        Assert.Single(FontFaces.Load(own, CancellationToken.None));
        File.Delete(own);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a font, just text that is long enough")]
    [InlineData("ttcf\0\u0001\0\0\u007f\u007f\u007f\u007f")]
    [InlineData("\0\u0001\0\0\0\u0001\0\0\0\0\0\0glyf\0\0\0\0\u007f\0\0\0\u007f\0\0\0")]
    public void Font_BrokenGivesOneLineReason(string content)
    {
        var path = Path.Combine(_dir, "bad.ttf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(content));
        var ex = Assert.Throws<Documents.DocumentReadException>(() => FontFaces.Load(path, CancellationToken.None));
        Assert.DoesNotContain("\n", ex.Message);
    }

    [Fact]
    public void Font_DeletesOldCopies()
    {
        var old = Directory.CreateDirectory(Path.Combine(_dir, "old")).FullName;
        var kept = Directory.CreateDirectory(Path.Combine(_dir, "kept")).FullName;
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
        Directory.SetLastWriteTimeUtc(kept, DateTime.UtcNow.AddDays(-3));
        FontFaces.DeleteOld(_dir, kept, DateTime.UtcNow.AddDays(-1));
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(kept));
    }

    [Fact]
    public async Task Tiff_MultiPageRendersAndDoesNotLockTheFile()
    {
        var path = Path.Combine(_dir, "pages.tif");
        WriteTiff(path, (200, 100, 96, 96), (100, 200, 204, 98));

        using var source = TiffPageSource.TryOpen(path, CancellationToken.None)!;
        File.Delete(path);

        Assert.Equal(2, source.PageCount);
        Assert.Equal((200.0, 100.0), source.PageSizes[0]);
        Assert.InRange(source.PageSizes[1].Height / source.PageSizes[1].Width, 4.1, 4.2);
        var page = await source.RenderPageAsync(0, 400, CancellationToken.None);
        Assert.Equal((400, 200), (page!.PixelWidth, page.PixelHeight));
        Assert.True(page.IsFrozen);
        source.Dispose();
        Assert.Null(await source.RenderPageAsync(0, 400, CancellationToken.None));
    }

    [Fact]
    public void Tiff_SinglePageOrBrokenGivesNull()
    {
        var one = Path.Combine(_dir, "one.tif");
        WriteTiff(one, (10, 10, 96, 96));
        Assert.Null(TiffPageSource.TryOpen(one, CancellationToken.None));
        var broken = Path.Combine(_dir, "broken.tif");
        File.WriteAllBytes(broken, [.. "II*\0"u8, 255, 255, 255, 127, 1, 2, 3, 4]);
        Assert.Null(TiffPageSource.TryOpen(broken, CancellationToken.None));
    }

    [Fact]
    public void Gif_ComposesOffsetsDisposalAndDelays()
    {
        var path = Path.Combine(_dir, "a.gif");
        // 色: 1 = 赤、2 = 緑、3 = 青、0 = 透明
        File.WriteAllBytes(path, Gif(4, 4,
            (0, 0, 4, 4, 0, 1, 1),   // 全面の赤。残す
            (1, 1, 2, 2, 5, 2, 2),   // 緑。出した後は範囲を透明に
            (0, 0, 1, 1, 2, 3, 3),   // 青。出した後は元に戻す
            (3, 3, 1, 1, 7, 1, 3)));

        var player = AnimatedGifPlayer.TryCreate(path, 100, CancellationToken.None)!;
        File.Delete(path);

        Assert.Equal((4, 4), (player.PixelWidth, player.PixelHeight));
        Assert.Equal([100, 50, 20, 70], player.Delays.Select(d => (int)d.TotalMilliseconds));
        Assert.Equal(0xFF00FF00, Pixel(player.Frames[1], 1, 1));
        Assert.Equal(0xFFFF0000, Pixel(player.Frames[1], 0, 0));
        Assert.Equal(0u, Pixel(player.Frames[2], 1, 1) >> 24);
        Assert.Equal(0xFF0000FF, Pixel(player.Frames[2], 0, 0));
        Assert.Equal(0xFFFF0000, Pixel(player.Frames[3], 0, 0));
        Assert.Equal(0xFF0000FF, Pixel(player.Frames[3], 3, 3));
    }

    [Fact]
    public void Gif_AttachAdvancesAndStopDetaches()
    {
        var path = Path.Combine(_dir, "p.gif");
        File.WriteAllBytes(path, Gif(2, 2, (0, 0, 2, 2, 2, 1, 1), (0, 0, 2, 2, 2, 1, 2)));
        RunOnDispatcher(async () =>
        {
            var player = await Task.Run(() => AnimatedGifPlayer.TryCreate(path, 100, CancellationToken.None)!);
            var image = new Image();
            player.Attach(image);
            Assert.Same(player.Frames[0], image.Source);
            for (var i = 0; i < 100 && image.Source == player.Frames[0]; i++) await Task.Delay(5);
            Assert.Same(player.Frames[1], image.Source);
            player.Pause();
            player.Stop();
        });
    }

    [Fact]
    public void Gif_SingleFrameGivesNull()
    {
        var path = Path.Combine(_dir, "s.gif");
        File.WriteAllBytes(path, Gif(2, 2, (0, 0, 2, 2, 0, 1, 1)));
        Assert.Null(AnimatedGifPlayer.TryCreate(path, 100, CancellationToken.None));
        File.WriteAllBytes(path, "GIF89a broken"u8.ToArray());
        Assert.Null(AnimatedGifPlayer.TryCreate(path, 100, CancellationToken.None));
    }

    [Fact]
    public void Gif_FitKeepsFramesUnderTheLimit()
    {
        Assert.Equal((100, 50, 10), AnimatedGifPlayer.Fit(200, 100, 10, 100));
        var (w, h, frames) = AnimatedGifPlayer.Fit(2000, 2000, 500, 2048);
        Assert.Equal(500, frames);
        Assert.True(4L * w * h * frames <= 256L * 1024 * 1024);
        var many = AnimatedGifPlayer.Fit(2000, 2000, 4000, 2048);
        Assert.Equal(240, many.Width);
        Assert.InRange(many.Frames, 1000, 1200);
    }

    [Fact]
    public void Views_LoadFailAndClear() => RunOnDispatcher(async () =>
    {
        var broken = Path.Combine(_dir, "broken.zip");
        File.WriteAllText(broken, "no");
        foreach (var (load, clear) in new (Func<string, CancellationToken, Task<PreviewLoadResult>>, Action)[]
        {
            Pair(new ArchiveView()), Pair2(new MailView()), Pair3(new FontView()),
        })
        {
            var failed = await load(broken, CancellationToken.None);
            Assert.False(failed.Success);
            Assert.NotNull(failed.Message);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.True((await load(broken, cts.Token)).Canceled);
            clear();
        }

        static (Func<string, CancellationToken, Task<PreviewLoadResult>>, Action) Pair(ArchiveView v) => (v.LoadAsync, v.Clear);
        static (Func<string, CancellationToken, Task<PreviewLoadResult>>, Action) Pair2(MailView v) => (v.LoadAsync, v.Clear);
        static (Func<string, CancellationToken, Task<PreviewLoadResult>>, Action) Pair3(FontView v) => (v.LoadAsync, v.Clear);
    });

    /// <summary>
    /// 見た目の確認（ふだんは何もしない）: MIRUDOCK_RENDER_DIR に見本（sample.zip・sample.eml・pages.tif・anim.gif・sample.psd）を
    /// 置いて実行すると、両方のテーマで描いた PNG を同じフォルダに保存する。
    /// </summary>
    [Fact]
    public void RenderToImages()
    {
        var dir = Environment.GetEnvironmentVariable("MIRUDOCK_RENDER_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        RunOnDispatcher(async () =>
        {
            foreach (var theme in new[] { "Light", "Dark" })
            {
                async Task Shot(UserControl view, Func<Task<PreviewLoadResult>> load, string name, int width = 520, int height = 620, Action? after = null)
                {
                    foreach (var source in new[] { theme, "Styles", "Controls" })
                        view.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(
                            new Uri($"/MiruDock;component/Themes/{source}.xaml", UriKind.Relative)));
                    var result = await load();
                    Assert.True(result.Success, $"{name}: {result.Message}");
                    after?.Invoke();
                    Save(view, width, height, Path.Combine(dir, $"{name}-{theme}.png"));
                }

                var archive = new ArchiveView();
                await Shot(archive, () => archive.LoadAsync(Path.Combine(dir, "sample.zip"), CancellationToken.None), "archive");
                var mail = new MailView();
                await Shot(mail, () => mail.LoadAsync(Path.Combine(dir, "sample.eml"), CancellationToken.None), "mail");
                var japanese = new FontView();
                await Shot(japanese, () => japanese.LoadAsync(Path.Combine(Fonts, "msgothic.ttc"), CancellationToken.None), "font-ttc", height: 760);
                var latin = new FontView();
                await Shot(latin, () => latin.LoadAsync(Path.Combine(Fonts, "georgia.ttf"), CancellationToken.None), "font-latin");
                var symbol = new FontView();
                await Shot(symbol, () => symbol.LoadAsync(Path.Combine(Fonts, "wingding.ttf"), CancellationToken.None), "font-symbol");
            }

            using var tiff = TiffPageSource.TryOpen(Path.Combine(dir, "pages.tif"), CancellationToken.None)!;
            SavePng((await tiff.RenderPageAsync(1, 400, CancellationToken.None))!, Path.Combine(dir, "tiff-page2.png"));
            var gif = AnimatedGifPlayer.TryCreate(Path.Combine(dir, "anim.gif"), 200, CancellationToken.None)!;
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Gray };
            foreach (var frame in gif.Frames) strip.Children.Add(new Image { Source = frame, Width = 120, Height = 90, Margin = new Thickness(4) });
            Save(strip, 128 * gif.Frames.Count, 98, Path.Combine(dir, "gif-frames.png"));
            var psd = PsdComposite.Read(Path.Combine(dir, "sample.psd"), 400, CancellationToken.None)!;
            SavePng(BitmapSource.Create(psd.Width, psd.Height, 96, 96, PixelFormats.Bgra32, null, psd.Bgra, psd.Width * 4), Path.Combine(dir, "psd.png"));
        });
    }

    private static void Save(FrameworkElement view, int width, int height, string path)
    {
        // 仮想化の一覧は、何度か配置をしてから行ができる
        for (var i = 0; i < 3; i++)
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(view);
        SavePng(target, path);
    }

    private static void SavePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static uint Pixel(BitmapSource image, int x, int y)
    {
        var pixel = new int[1];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return (uint)pixel[0];
    }

    private static void WriteTiff(string path, params (int Width, int Height, int DpiX, int DpiY)[] pages)
    {
        var encoder = new TiffBitmapEncoder();
        foreach (var (width, height, dpiX, dpiY) in pages)
        {
            var pixels = new byte[width * height];
            Array.Fill(pixels, (byte)200);
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Gray8, null, pixels, width)));
        }
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>
    /// 4 色（透明・赤・緑・青）の GIF。コマは位置・大きさ・遅延（1/100 秒）・消し方・色。
    /// LZW は辞書を使わず、毎回 clear を挟んで 3 ビットの符号を並べる。
    /// </summary>
    private static byte[] Gif(int width, int height, params (int X, int Y, int W, int H, int Delay, int Disposal, int Color)[] frames)
    {
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("GIF89a"u8);
        w.Write((short)width);
        w.Write((short)height);
        w.Write((byte)0x81); // 4 色の全体の色の表
        w.Write((short)0);
        w.Write((byte[])[0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);
        foreach (var f in frames)
        {
            w.Write((byte[])[0x21, 0xF9, 4, (byte)((f.Disposal << 2) | 1)]);
            w.Write((short)f.Delay);
            w.Write((byte[])[0, 0]);
            w.Write((byte)0x2C);
            w.Write((short)f.X);
            w.Write((short)f.Y);
            w.Write((short)f.W);
            w.Write((short)f.H);
            w.Write((byte)0);
            w.Write((byte)2);
            var bits = 0;
            var count = 0;
            var data = new List<byte>();
            void Code(int code)
            {
                bits |= code << count;
                count += 3;
                while (count >= 8)
                {
                    data.Add((byte)bits);
                    bits >>= 8;
                    count -= 8;
                }
            }
            for (var i = 0; i < f.W * f.H; i++)
            {
                Code(4);
                Code(f.Color);
            }
            Code(5);
            if (count > 0) data.Add((byte)bits);
            w.Write((byte)data.Count);
            w.Write(data.ToArray());
            w.Write((byte)0);
        }
        w.Write((byte)0x3B);
        return file.ToArray();
    }

    /// <summary>STA のスレッドで Dispatcher を回しながら非同期の本体を実行する。</summary>
    private static void RunOnDispatcher(Func<Task> body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await body();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException("STA のテストが失敗: " + failure);
    }
}
