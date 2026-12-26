using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.Views.Paged;

namespace FileDock.App.Tests;

/// <summary>ページをスクロールする面（DESIGN 4.14.3）: 見えているページだけを描く・ページ送り・拡大の中心。</summary>
public sealed class PageSurfaceTests
{
    private sealed class FakePages(int count, double width, double height) : IPageSource
    {
        public List<(int Index, int Width)> Requests { get; } = [];
        public IReadOnlyList<(double Width, double Height)> PageSizes { get; } = Enumerable.Repeat((width, height), count).ToArray();
        public int PageCount => count;

        public Task<BitmapSource?> RenderPageAsync(int index, int pixelWidth, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add((index, pixelWidth));
            var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
            image.Freeze();
            return Task.FromResult<BitmapSource?>(image);
        }

        public void Dispose()
        {
        }
    }

    private static PageSurface Create(IPageSource source, double width, double height)
    {
        var surface = new PageSurface(isStrip: false) { Width = width, Height = height };
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        surface.SetSource(source);
        Settle(surface);
        return surface;
    }

    private static void Settle(PageSurface surface)
    {
        surface.UpdateLayout();
        // 控えている処理（Background・ContextIdle）と、描き始めのタイマーを進める
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.ApplicationIdle, (_, _) => frame.Continue = false, surface.Dispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        surface.UpdateLayout();
    }

    [Fact]
    public void RealizesOnlyVisiblePages_AndMovesByPage() => Sta(() =>
    {
        var source = new FakePages(1000, 794, 1123);
        var surface = Create(source, 420, 900);
        var canvas = (Canvas)surface.Content;
        Assert.InRange(canvas.Children.Count, 2, 5);
        Assert.Equal(1000, surface.PageLayout.Pages.Length);

        surface.GoToPage(500);
        Settle(surface);
        Assert.Equal(500, surface.CurrentPage);
        Assert.Equal(surface.PageLayout.Stops[500], surface.VerticalOffset, 1.0);
        Assert.InRange(canvas.Children.Count, 2, 9);

        surface.GoToPage(5000);
        Settle(surface);
        Assert.Equal(999, surface.CurrentPage);
        surface.GoToPage(-3);
        Settle(surface);
        Assert.Equal(0, surface.CurrentPage);
        Assert.Equal(0, surface.VerticalOffset);
    });

    [Fact]
    public void SmallPages_StepOneByOne_EvenWhenSeveralAreVisible() => Sta(() =>
    {
        // 狭いパネルのスライド: 画面に 3 枚ほど見えていても、1 枚ずつ進む
        var surface = Create(new FakePages(6, 1280, 720), 420, 900);
        for (var page = 1; page < 6; page++)
        {
            surface.GoToPage(surface.CurrentPage + 1);
            Settle(surface);
            Assert.Equal(page, surface.CurrentPage);
        }
    });

    [Fact]
    public void Zoom_KeepsThePointUnderTheCursor() => Sta(() =>
    {
        var surface = Create(new FakePages(20, 794, 1123), 800, 900);
        surface.GoToPage(7);
        Settle(surface);
        var at = new Point(300, 400);
        (double X, double Y) Relative()
        {
            var page = surface.PageLayout.Pages[7];
            return ((at.X + surface.HorizontalOffset - page.X) / page.Width, (at.Y + surface.VerticalOffset - page.Y) / page.Height);
        }
        var before = Relative();
        surface.SetZoom(surface.CurrentScale * 2, at);
        Settle(surface);
        var after = Relative();
        Assert.Equal(PageZoomMode.Fixed, surface.Mode);
        Assert.Equal(before.X, after.X, 0.01);
        Assert.Equal(before.Y, after.Y, 0.01);
    });

    private static void Wheel(PageSurface surface, int delta) => surface.RaiseEvent(
        new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

    [Fact]
    public void Wheel_ScrollsPortraitPages_AndFlipsWholePages() => Sta(() =>
    {
        var portrait = Create(new FakePages(5, 794, 1123), 420, 900);
        Wheel(portrait, -120);
        Settle(portrait);
        Assert.Equal(120, portrait.VerticalOffset);
        Wheel(portrait, 240);
        Settle(portrait);
        Assert.Equal(0, portrait.VerticalOffset);

        // 広い表示のスライド: 1 段で 1 枚。細かい刻みのホイールは、1 段分たまってから
        var slides = Create(new FakePages(5, 1280, 720), 1500, 800);
        Assert.True(slides.PageLayout.SnapsToPage);
        Wheel(slides, -120);
        Settle(slides);
        Assert.Equal(1, slides.CurrentPage);
        Wheel(slides, -60);
        Settle(slides);
        Assert.Equal(1, slides.CurrentPage);
        Wheel(slides, -60);
        Settle(slides);
        Assert.Equal(2, slides.CurrentPage);
        Assert.Equal(slides.PageLayout.Stops[2], slides.VerticalOffset, 1.0);
        Wheel(slides, 240);
        Settle(slides);
        Assert.Equal(0, slides.CurrentPage);
    });

    [Fact]
    public void Resize_KeepsThePage() => Sta(() =>
    {
        var surface = Create(new FakePages(50, 794, 1123), 420, 900);
        surface.GoToPage(20);
        Settle(surface);
        surface.Width = 700;
        surface.Measure(new Size(700, 900));
        surface.Arrange(new Rect(0, 0, 700, 900));
        Settle(surface);
        Assert.Equal(20, surface.CurrentPage);
        Assert.Equal(surface.PageLayout.Stops[20], surface.VerticalOffset, 2.0);
    });

    private static void Sta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException("STA のテストが失敗: " + failure);
    }
}
