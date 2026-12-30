using MiruDock.App.Views.Paged;

namespace MiruDock.App.Tests;

/// <summary>ページの並びの計算（DESIGN 4.14.3）。</summary>
public sealed class PageLayoutTests
{
    private static readonly (double, double) A4 = (794, 1123);
    private static readonly (double, double) Slide = (1280, 720);

    private static (double, double)[] Pages((double, double) size, int count) => Enumerable.Repeat(size, count).ToArray();

    [Fact]
    public void NarrowPanel_FitsWidth_AndStacksPages()
    {
        var layout = PageLayout.Compute(Pages(A4, 3), PageZoomMode.Auto, 1, 420, 900);
        Assert.False(layout.SnapsToPage);
        Assert.All(layout.Pages, p => Assert.Equal(400, p.Width));
        Assert.Equal(10, layout.Pages[0].Y);
        Assert.Equal(layout.Pages[0].Bottom + 10, layout.Pages[1].Y);
        Assert.Equal(layout.Pages[2].Bottom + 10, layout.Height);
        Assert.Equal(0, layout.Stops[0]);
        Assert.Equal(layout.Pages[1].Y - 10, layout.Stops[1]);
    }

    [Fact]
    public void WideView_PortraitIsCapped_LandscapeShowsWholePage()
    {
        var portrait = PageLayout.Compute(Pages(A4, 2), PageZoomMode.Auto, 1, 1800, 900);
        Assert.Equal(Math.Round(794 * PageLayout.AutoMaxScale), portrait.Pages[0].Width);
        Assert.False(portrait.SnapsToPage);

        var slides = PageLayout.Compute(Pages(Slide, 4), PageZoomMode.Auto, 1, 1500, 800);
        Assert.True(slides.SnapsToPage);
        Assert.Equal(780, slides.Pages[0].Height);
        Assert.Equal([0, 800, 1600, 2400], slides.Stops);
        Assert.Equal(3200, slides.Height);
    }

    [Fact]
    public void FitPage_NeverExceedsView_AndCentersEachPage()
    {
        var layout = PageLayout.Compute([A4, Slide], PageZoomMode.FitPage, 1, 600, 500);
        Assert.True(layout.SnapsToPage);
        Assert.Equal(480, layout.Pages[0].Height);
        Assert.Equal(580, layout.Pages[1].Width);
        Assert.Equal(500 + (500 - layout.Pages[1].Height) / 2, layout.Pages[1].Y, 1.0);
    }

    [Fact]
    public void FixedZoom_WiderThanView_ExtendsWidth()
    {
        var layout = PageLayout.Compute(Pages(A4, 1), PageZoomMode.Fixed, 2, 600, 500);
        Assert.Equal(1588, layout.Pages[0].Width);
        Assert.Equal(1608, layout.Width);
        Assert.Equal(10, layout.Pages[0].X);
    }

    [Fact]
    public void ShortContent_IsCenteredVertically_ButNotInTheList()
    {
        var layout = PageLayout.Compute([(1000, 100)], PageZoomMode.FitWidth, 1, 420, 600);
        Assert.Equal(280, layout.Pages[0].Y);
        Assert.Equal(600, layout.Height);
        var list = PageLayout.Compute([(1000, 100)], PageZoomMode.FitWidth, 1, 420, 600, label: 18);
        Assert.Equal(10, list.Pages[0].Y);
    }

    [Fact]
    public void Range_FindsVisiblePages()
    {
        var layout = PageLayout.Compute(Pages(A4, 1000), PageZoomMode.FitWidth, 1, 420, 900);
        var page = layout.Pages[500];
        Assert.Equal((500, 500), layout.Range(page.Top + 1, page.Bottom - 1));
        Assert.Equal((499, 501), layout.Range(page.Top - 20, page.Bottom + 20));
        Assert.Equal((999, 999), layout.Range(layout.Height + 100, layout.Height + 200));
        Assert.Equal((0, -1), PageLayout.Empty.Range(0, 100));
    }

    [Fact]
    public void CurrentPage_FollowsScroll()
    {
        var layout = PageLayout.Compute(Pages(A4, 5), PageZoomMode.FitWidth, 1, 1020, 900);
        Assert.Equal(0, layout.CurrentPage(0, 900));
        Assert.Equal(1, layout.CurrentPage(layout.Stops[1], 900));
        // 上のページがまだ 1/3 より多く見えている間は、上のページ
        Assert.Equal(1, layout.CurrentPage(layout.Pages[1].Bottom - 400, 900));
        Assert.Equal(2, layout.CurrentPage(layout.Pages[1].Bottom - 100, 900));
        Assert.Equal(4, layout.CurrentPage(layout.Height - 900, 900));

        // 小さなページが並ぶとき: いちばん上に見えているページ
        var small = PageLayout.Compute(Pages(Slide, 30), PageZoomMode.FitWidth, 1, 420, 900);
        Assert.Equal(7, small.CurrentPage(small.Stops[7], 900));
    }

    [Theory]
    [InlineData(0, 900)]
    [InlineData(420, 0)]
    public void EmptyView_HasNoPages(double width, double height) =>
        Assert.Empty(PageLayout.Compute(Pages(A4, 3), PageZoomMode.Auto, 1, width, height).Pages);
}
