using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents;
using MiruDock.Office.Charts;
using static MiruDock.Office.Tests.ChartXml;

namespace MiruDock.Office.Tests;

/// <summary>試験用のグラフの XML。</summary>
internal static class ChartXml
{
    public static string Num(string tag, params object[] values) =>
        $"<c:{tag}><c:numRef><c:f>x</c:f><c:numCache><c:formatCode>General</c:formatCode><c:ptCount val=\"{values.Length}\"/>{string.Concat(values.Select((v, i) => FormattableString.Invariant($"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>")))}</c:numCache></c:numRef></c:{tag}>";

    public static string Fill(string rgb) => $"<c:spPr><a:solidFill><a:srgbClr val=\"{rgb}\"/></a:solidFill></c:spPr>";

    public static string Series(int index, string data, string extra = "") =>
        $"<c:ser><c:idx val=\"{index}\"/><c:order val=\"{index}\"/><c:tx><c:v>s{index}</c:v></c:tx>{extra}{data}</c:ser>";

    public static string Axes(string category = "", string value = "", string tag = "catAx") =>
        $"<c:{tag}><c:axId val=\"1\"/>{category}<c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:{tag}><c:valAx><c:axId val=\"2\"/>{value}<c:axPos val=\"l\"/><c:majorGridlines/><c:crossAx val=\"1\"/></c:valAx>";

    public const string Ids = "<c:axId val=\"1\"/><c:axId val=\"2\"/>";

    /// <summary>plot は、グラフの種類の要素と軸。</summary>
    public static string Space(string plot, string rest = "", string title = "<c:autoTitleDeleted val=\"1\"/>") =>
        $"<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><c:chart>{title}<c:plotArea>{plot}</c:plotArea>{rest}</c:chart></c:chartSpace>";
}

public sealed class ChartTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mirudock-chart-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>スライドの (100, 100) に、400×300 ポイントで置いて描く。</summary>
    private async Task<Pixels> Draw(string chart)
    {
        var builder = new PptxBuilder { SlideRelations = "<Relationship Id=\"rIdC\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart\" Target=\"../charts/chart1.xml\"/>" }
            .Slide($"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"4\" name=\"c\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x=\"{100 * 12700}\" y=\"{100 * 12700}\"/><a:ext cx=\"{400 * 12700}\" cy=\"{300 * 12700}\"/></p:xfrm><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"><c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"rIdC\"/></a:graphicData></a:graphic></p:graphicFrame>")
            .Part("ppt/charts/chart1.xml", Encoding.UTF8.GetBytes(chart));
        using var document = await OfficeDocument.OpenAsync(builder.Save(Path.Combine(_folder, Guid.NewGuid() + ".pptx")));
        var image = await document.RenderPageAsync(0, 1440, CancellationToken.None);
        Assert.True(image is not null && document.LastError is null, document.LastError?.ToString());
        return new Pixels(image, 720);
    }

    /// <summary>グラフの中で、この色の画素のある範囲（ポイント）。無ければ null。</summary>
    private static (double Left, double Top, double Right, double Bottom, int Count)? Find(Pixels pixels, string rgb)
    {
        var color = (Color)ColorConverter.ConvertFromString("#" + rgb);
        double left = 1e9, top = 1e9, right = -1, bottom = -1;
        var count = 0;
        for (var y = 100.0; y < 400; y++)
        for (var x = 100.0; x < 500; x++)
        {
            if (pixels.At(x, y) != color) continue;
            count++;
            (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        }
        return count == 0 ? null : (left, top, right, bottom, count);
    }

    // ---- 軸の刻み（PowerPoint の出力の実測値） ----

    [Theory]
    [InlineData(0, 5, 0, 6, 1)]
    [InlineData(2.5, 4.3, 0, 5, 0.5)]
    [InlineData(0, 95, 0, 100, 10)]
    [InlineData(0, 96, 0, 120, 20)]
    [InlineData(80, 100, 0, 120, 20)]
    [InlineData(85, 100, 75, 105, 5)]
    [InlineData(95, 100, 92, 101, 1)]
    [InlineData(-5, 5, -6, 6, 2)]
    [InlineData(-3, 17, -5, 20, 5)]
    [InlineData(-100, -20, -120, 0, 20)]
    [InlineData(-100, -90, -102, -84, 2)]
    [InlineData(0.001, 0.0042, 0, 0.0045, 0.0005)]
    [InlineData(12000, 12500, 11700, 12600, 100)]
    [InlineData(3, 3, 0, 3.5, 0.5)]
    [InlineData(0, 0, 0, 1, 0.1)]
    [InlineData(50, 60, 44, 62, 2)]
    [InlineData(49, 60, 0, 70, 10)]
    [InlineData(3370, 3680, 3200, 3750, 50)]
    [InlineData(-60, 55, -80, 80, 20)]
    [InlineData(0.998, 1.06, 0.96, 1.07, 0.01)]
    public void AutomaticScaleMatchesPowerPoint(double low, double high, double min, double max, double major)
    {
        var scale = AxisScale.Create(low, high, null, null, null, 10);
        Assert.Equal(min, scale.Min, 1e-9 * Math.Max(1, Math.Abs(max)));
        Assert.Equal(max, scale.Max, 1e-9 * Math.Max(1, Math.Abs(max)));
        Assert.Equal(major, scale.Major, 1e-9 * Math.Max(1, major));
    }

    [Fact]
    public void ScaleHonorsFixedValuesPercentAndLogarithm()
    {
        var pinned = AxisScale.Create(3, 47, 10, 60, 25, 10);
        Assert.Equal((10.0, 60.0, 25.0), (pinned.Min, pinned.Max, pinned.Major));
        Assert.Equal([10, 35, 60], pinned.Ticks());
        var percent = AxisScale.Create(0.2, 1, null, null, null, 10, percent: true);
        Assert.Equal((0.0, 1.0, 0.1), (percent.Min, percent.Max, percent.Major));
        Assert.Equal(0.3, percent.Ticks()[3]);
        var log = AxisScale.Create(3, 7000, null, null, null, 10, 10);
        Assert.Equal([1, 10, 100, 1000, 10000], log.Ticks());
        Assert.Equal(0.5, log.Position(100), 1e-9);
    }

    [Theory]
    [InlineData(double.NaN, double.NaN)]
    [InlineData(double.PositiveInfinity, double.NegativeInfinity)]
    [InlineData(-1e199, 1e199)]
    [InlineData(1e-300, 2e-300)]
    [InlineData(5, 5.0000000000000009)]
    public void ScaleSurvivesExtremes(double low, double high)
    {
        foreach (var (min, max, major) in new (double?, double?, double?)[] { (null, null, null), (5, 5, 0), (9, null, 1e-300), (null, -9, 1e300) })
        {
            var scale = AxisScale.Create(low, high, min, max, major, 10);
            Assert.True(scale.Max > scale.Min);
            Assert.InRange(scale.Ticks().Count, 1, 1001);
        }
    }

    // ---- 積み上げと割合 ----

    private static ChartGroup Group(string kind, string grouping, params object[][] rows) => ChartReader.Read(XElement.Parse(Space(
        $"<c:{kind}><c:grouping val=\"{grouping}\"/>{string.Concat(rows.Select((r, i) => Series(i, Num("val", r))))}{Ids}</c:{kind}>{Axes()}")), CancellationToken.None)!.Groups[0];

    [Fact]
    public void StacksSeparatePositiveAndNegativeBars()
    {
        var bars = CartesianSeries.Stack(Group("barChart", "stacked", [3, -2], [4, -1], [-5, 6]));
        Assert.Equal((3.0, 7.0), bars[1][0]);
        Assert.Equal((0.0, -5.0), bars[2][0]);
        Assert.Equal((-2.0, -3.0), bars[1][1]);
        Assert.Equal((0.0, 6.0), bars[2][1]);
        // 線は、正負に関わらず続けて足す
        Assert.Equal(2.0, CartesianSeries.Stack(Group("lineChart", "stacked", [3], [4], [-5]))[2][0].To);
    }

    [Fact]
    public void PercentStacksDivideByTheTotal()
    {
        var bars = CartesianSeries.Stack(Group("barChart", "percentStacked", [1, 0, "x"], [3, 0, 5]));
        Assert.Equal((0.0, 0.25), bars[0][0]);
        Assert.Equal((0.25, 1.0), bars[1][0]);
        Assert.Equal((0.0, 0.0), bars[1][1]);
        Assert.True(double.IsNaN(bars[0][2].To));
        Assert.Equal((0.0, 1.0), bars[1][2]);
    }

    [Fact]
    public void PiePercentsAddUpToOneHundred()
    {
        // 58.57、22.86、10、8.57 → PowerPoint は 58、23、10、9 と出す
        Assert.Equal([0.58, 0.23, 0.1, 0.09], PiePainter.Percents([8.2, 3.2, 1.4, 1.2], 14));
    }

    [Fact]
    public void TrendLineIsTheLeastSquaresFit()
    {
        var (slope, intercept, r2) = TrendLine.Fit([(0.7, 2.7), (1.8, 3.2), (2.6, 0.8), (4.2, 5.1)])!.Value;
        Assert.Equal((0.5709, 1.6227, 0.2263), (Math.Round(slope, 4), Math.Round(intercept, 4), Math.Round(r2, 4)));
        Assert.Null(TrendLine.Fit([(1, 2), (1, 3)]));
    }

    // ---- 描画 ----

    [Fact]
    public async Task BarsHaveHeightsProportionalToTheirValues()
    {
        var pixels = await Draw(Space($"<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>{Series(0, Num("val", 4), Fill("FF0000"))}{Series(1, Num("val", 2), Fill("0000FF"))}{Ids}</c:barChart>{Axes()}"));
        var (red, blue) = (Find(pixels, "FF0000")!.Value, Find(pixels, "0000FF")!.Value);
        Assert.Equal(red.Bottom, blue.Bottom, 1.0);
        Assert.Equal(2, (red.Bottom - red.Top) / (blue.Bottom - blue.Top), 0.05);
        Assert.True(red.Right < blue.Left + 1);
    }

    [Fact]
    public async Task HorizontalStackedBarsContinueFromEachOther()
    {
        var axes = Axes().Replace("\"b\"", "\"x\"").Replace("\"l\"", "\"b\"").Replace("\"x\"", "\"l\"");
        var pixels = await Draw(Space($"<c:barChart><c:barDir val=\"bar\"/><c:grouping val=\"stacked\"/>{Series(0, Num("val", 4), Fill("FF0000"))}{Series(1, Num("val", 2), Fill("0000FF"))}<c:overlap val=\"100\"/>{Ids}</c:barChart>{axes}"));
        var (red, blue) = (Find(pixels, "FF0000")!.Value, Find(pixels, "0000FF")!.Value);
        Assert.Equal(red.Right, blue.Left, 1.5);
        Assert.Equal(red.Top, blue.Top, 1.0);
        Assert.Equal(2, (red.Right - red.Left) / (blue.Right - blue.Left), 0.05);
    }

    [Fact]
    public async Task SecondAxisHasItsOwnScale()
    {
        var second = "<c:catAx><c:axId val=\"3\"/><c:delete val=\"1\"/><c:axPos val=\"b\"/><c:crossAx val=\"4\"/></c:catAx><c:valAx><c:axId val=\"4\"/><c:axPos val=\"r\"/><c:crossAx val=\"3\"/><c:crosses val=\"max\"/></c:valAx>";
        var pixels = await Draw(Space($"<c:barChart><c:barDir val=\"col\"/>{Series(0, Num("val", 5, 5), Fill("FF0000"))}{Ids}</c:barChart><c:areaChart>{Series(1, Num("val", 500, 500), Fill("0000FF"))}<c:axId val=\"3\"/><c:axId val=\"4\"/></c:areaChart>{Axes()}{second}"));
        Assert.Equal(Find(pixels, "FF0000")!.Value.Top, Find(pixels, "0000FF")!.Value.Top, 1.5);
    }

    [Fact]
    public async Task PieStartsAtTheTopAndGoesClockwise()
    {
        var points = string.Concat(new[] { "FF0000", "00FF00", "0000FF" }.Select((c, i) => $"<c:dPt><c:idx val=\"{i}\"/>{Fill(c)}</c:dPt>"));
        var pixels = await Draw(Space($"<c:pieChart>{Series(0, Num("val", 1, 1, 2), points)}</c:pieChart>"));
        Assert.Equal(Colors.Red, pixels.At(340, 210));
        Assert.Equal(Colors.Lime, pixels.At(340, 290));
        Assert.Equal(Colors.Blue, pixels.At(260, 250));
        var hole = await Draw(Space($"<c:doughnutChart>{Series(0, Num("val", 1, 1, 2), points)}<c:holeSize val=\"50\"/></c:doughnutChart>"));
        Assert.Equal(Colors.White, hole.At(310, 240));
        Assert.Equal(Colors.Red, hole.At(370, 180));
    }

    [Fact]
    public async Task LegendTitleAndLabelsAreDrawn()
    {
        var plot = $"<c:barChart><c:barDir val=\"col\"/>{Series(0, Num("val", 4, 2) + "<c:dLbls><c:dLbl><c:idx val=\"1\"/><c:delete val=\"1\"/></c:dLbl><c:showVal val=\"1\"/></c:dLbls>", Fill("FF0000"))}{Ids}</c:barChart>{Axes("<c:delete val=\"1\"/>", "<c:delete val=\"1\"/>").Replace("<c:majorGridlines/>", "")}";
        var pixels = await Draw(Space(plot, "<c:legend><c:legendPos val=\"r\"/></c:legend>", ""));
        // 系列が 1 つなら、その名前が表題になる
        Assert.NotNull(pixels.Dark(250, 105, 100, 20));
        Assert.NotNull(pixels.Dark(480, 230, 18, 40));
        var bars = Find(pixels, "FF0000")!.Value;
        Assert.NotNull(pixels.Dark(bars.Left, bars.Top - 22, 100, 20));
        // 消したラベルは出ない
        Assert.Null(pixels.Dark(330, bars.Top + 30, 120, 80));
    }

    public static TheoryData<string> Kinds => [.. new[]
    {
        "<c:barChart><c:barDir val=\"col\"/>{0}</c:barChart>", "<c:bar3DChart><c:barDir val=\"bar\"/><c:grouping val=\"percentStacked\"/>{0}</c:bar3DChart>",
        "<c:lineChart><c:grouping val=\"standard\"/>{0}<c:dropLines/><c:hiLowLines/><c:upDownBars/></c:lineChart>", "<c:lineChart><c:grouping val=\"percentStacked\"/>{0}</c:lineChart>",
        "<c:areaChart><c:grouping val=\"standard\"/>{0}</c:areaChart>", "<c:areaChart><c:grouping val=\"stacked\"/>{0}</c:areaChart>", "<c:stockChart>{0}<c:hiLowLines/><c:upDownBars><c:gapWidth val=\"150\"/></c:upDownBars></c:stockChart>",
        "<c:pieChart>{0}</c:pieChart>", "<c:ofPieChart>{0}</c:ofPieChart>", "<c:doughnutChart>{0}</c:doughnutChart>",
        "<c:radarChart><c:radarStyle val=\"marker\"/>{0}</c:radarChart>", "<c:radarChart><c:radarStyle val=\"filled\"/>{0}</c:radarChart>",
        "<c:scatterChart><c:scatterStyle val=\"lineMarker\"/>{1}</c:scatterChart>", "<c:bubbleChart>{1}</c:bubbleChart>",
    }];

    private const string Extras = "<c:dLbls><c:showVal val=\"1\"/><c:showCatName val=\"1\"/><c:showSerName val=\"1\"/><c:showPercent val=\"1\"/><c:showBubbleSize val=\"1\"/><c:showLegendKey val=\"1\"/></c:dLbls>"
        + "<c:trendline><c:trendlineType val=\"linear\"/><c:dispRSqr val=\"1\"/><c:dispEq val=\"1\"/></c:trendline><c:trendline><c:trendlineType val=\"movingAvg\"/><c:period val=\"2\"/></c:trendline>"
        + "<c:errBars><c:errBarType val=\"both\"/><c:errValType val=\"stdDev\"/><c:val val=\"1\"/></c:errBars>";

    private const string Legend = "<c:legend><c:legendPos val=\"b\"/></c:legend>";

    private static string Fit(string kind, params object[][] rows)
    {
        var plain = string.Concat(rows.Select((r, i) => Series(i, Extras + Num("cat", r) + Num("val", r))));
        var xy = string.Concat(rows.Select((r, i) => Series(i, Extras + Num("xVal", r) + Num("yVal", r) + Num("bubbleSize", r))));
        return kind.Replace("{0}", plain + Ids).Replace("{1}", xy + Ids) + (kind.Contains("{1}") ? Axes(tag: "valAx") : Axes());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task EveryKindIsDrawn(string kind)
    {
        var pixels = await Draw(Space(Fit(kind, [3, 5, 2, 4], [1, 2, 6, 3], [2, 2, 4, 5]), Legend));
        Assert.NotNull(pixels.Dark(100, 100, 400, 300));
        // 3 つの系列が出る（円だけは、最初の系列の 4 つの要素）
        Assert.True(Colorful(pixels) > 100);
    }

    private static int Colorful(Pixels pixels)
    {
        var count = 0;
        for (var y = 100.0; y < 400; y += 1)
        for (var x = 100.0; x < 500; x += 1)
            if (pixels.At(x, y) is var c && Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 60) count++;
        return count;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task BrokenValuesDoNotStopTheDrawing(string kind)
    {
        object[][][] sets = [[[]], [[], [1]], [["NaN", "INF", "x", ""]], [[0, 0, 0]], [[-1, -2, -3], [-1, 0, 5]], [["1e199", "-1e199", "1e308"]], [["1e-300", "2e-300"]], [[5]]];
        foreach (var rows in sets) await Draw(Space(Fit(kind, rows), Legend, ""));
        foreach (var axis in new[] { "<c:scaling><c:logBase val=\"10\"/></c:scaling>", "<c:scaling><c:min val=\"9\"/><c:max val=\"1\"/></c:scaling>", "<c:scaling><c:orientation val=\"maxMin\"/><c:min val=\"4.9999999\"/><c:max val=\"5\"/></c:scaling><c:majorUnit val=\"1e-9\"/>", "<c:crossesAt val=\"1e300\"/>" })
            await Draw(Space(Fit(kind, [3, -5, 0, 4], [1, 2]).Replace("<c:axId val=\"2\"/><c:axPos", $"<c:axId val=\"2\"/>{axis}<c:axPos"), Legend));
        // 軸の無いグラフと、軸の番号の合わないグラフ
        await Draw(Space(Fit(kind, [3, 5]).Split("<c:catAx>")[0].Split("<c:valAx>")[0]));
        await Draw(Space(Fit(kind, [3, 5]).Replace("<c:crossAx val=\"1\"/>", "<c:crossAx val=\"77\"/>")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<c:barChart/>")]
    [InlineData("<c:surfaceChart><c:ser/></c:surfaceChart>")]
    [InlineData("<c:barChart><c:ser/><c:ser><c:val/></c:ser></c:barChart>")]
    public async Task ChartsWithoutDataAreSkipped(string plot) => await Draw(Space(plot));

    [Fact]
    public async Task PointIndexesOutsideTheRangeAreIgnored()
    {
        const string Points = "<c:pt idx=\"-3\"><c:v>9</c:v></c:pt><c:pt idx=\"2147483647\"><c:v>9</c:v></c:pt><c:pt idx=\"0\"><c:v>4</c:v></c:pt>";
        var levels = "<c:cat><c:multiLvlStrRef><c:multiLvlStrCache><c:ptCount val=\"-1\"/><c:lvl><c:pt idx=\"0\"><c:v>a</c:v></c:pt></c:lvl><c:lvl><c:pt idx=\"-5\"><c:v>b</c:v></c:pt><c:pt idx=\"99\"><c:v>c</c:v></c:pt></c:lvl></c:multiLvlStrCache></c:multiLvlStrRef></c:cat>";
        foreach (var flag in new[] { "0", "1" })
        {
            var pixels = await Draw(Space($"<c:barChart><c:barDir val=\"col\"/>{Series(0, levels + $"<c:val><c:numLit><c:ptCount val=\"2000000000\"/>{Points}</c:numLit></c:val>", Fill("FF0000"))}{Ids}</c:barChart>{Axes().Replace("</c:catAx>", $"<c:noMultiLvlLbl val=\"{flag}\"/></c:catAx>")}"));
            Assert.NotNull(pixels);
        }
    }

    [Fact]
    public void ManyPointsAreThinnedAndSeriesAreLimited()
    {
        var points = string.Concat(Enumerable.Range(0, 60_000).Select(i => $"<c:pt idx=\"{i}\"><c:v>{i}</c:v></c:pt>"));
        var data = ChartReader.Read(XElement.Parse(Space($"<c:lineChart>{Series(0, $"<c:val><c:numLit><c:ptCount val=\"60000\"/>{points}</c:numLit></c:val>")}{string.Concat(Enumerable.Range(1, 400).Select(i => Series(i, Num("val", 1))))}{Ids}</c:lineChart>{Axes()}")), CancellationToken.None)!;
        Assert.InRange(data.Series.First().Values.Length, 5_000, 10_000);
        Assert.InRange(data.Series.Count(), 1, 256);
        Assert.Equal(data.Series.First().Stride, data.Series.First().Values[1]);
    }

    [Fact]
    public async Task LargeChartsFinishInReasonableTime()
    {
        var row = Enumerable.Range(0, 10_000).Select(i => (object)(i * 7919 % 1000)).ToArray();
        var watch = Stopwatch.StartNew();
        foreach (var kind in new[] { "<c:barChart><c:barDir val=\"col\"/>{0}</c:barChart>", "<c:lineChart>{0}</c:lineChart>", "<c:scatterChart>{1}</c:scatterChart>", "<c:pieChart>{0}</c:pieChart>" })
            await Draw(Space(Fit(kind, row, row), Legend));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40), watch.Elapsed.ToString());
    }

    [Fact]
    public void ReadingCanBeCancelled()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var space = XElement.Parse(Space(Fit("<c:lineChart>{0}</c:lineChart>", [1, 2])));
        Assert.ThrowsAny<OperationCanceledException>(() => ChartReader.Read(space, source.Token));
    }
}
