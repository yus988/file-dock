using System.Windows;
using FileDock.Office.Drawings.Shapes;

namespace FileDock.Office.Tests;

/// <summary>既定の形（ECMA-376 の ST_ShapeType の 187 種）。位置は、PowerPoint の PDF 出力から読んだ値。</summary>
public class PresetShapeTests
{
    private const string Names = """
        line lineInv triangle rtTriangle rect diamond parallelogram trapezoid nonIsoscelesTrapezoid pentagon hexagon heptagon octagon decagon dodecagon star4 star5 star6 star7 star8 star10
        star12 star16 star24 star32 roundRect round1Rect round2SameRect round2DiagRect snipRoundRect snip1Rect snip2SameRect snip2DiagRect plaque ellipse teardrop homePlate chevron
        pieWedge pie blockArc donut noSmoking rightArrow leftArrow upArrow downArrow stripedRightArrow notchedRightArrow bentUpArrow leftRightArrow upDownArrow leftUpArrow leftRightUpArrow
        quadArrow leftArrowCallout rightArrowCallout upArrowCallout downArrowCallout leftRightArrowCallout upDownArrowCallout quadArrowCallout bentArrow uturnArrow circularArrow
        leftCircularArrow leftRightCircularArrow curvedRightArrow curvedLeftArrow curvedUpArrow curvedDownArrow swooshArrow cube can lightningBolt heart sun moon smileyFace irregularSeal1
        irregularSeal2 foldedCorner bevel frame halfFrame corner diagStripe chord arc leftBracket rightBracket leftBrace rightBrace bracketPair bracePair straightConnector1 bentConnector2
        bentConnector3 bentConnector4 bentConnector5 curvedConnector2 curvedConnector3 curvedConnector4 curvedConnector5 callout1 callout2 callout3 accentCallout1 accentCallout2
        accentCallout3 borderCallout1 borderCallout2 borderCallout3 accentBorderCallout1 accentBorderCallout2 accentBorderCallout3 wedgeRectCallout wedgeRoundRectCallout
        wedgeEllipseCallout cloudCallout cloud ribbon ribbon2 ellipseRibbon ellipseRibbon2 leftRightRibbon verticalScroll horizontalScroll wave doubleWave plus flowChartProcess
        flowChartDecision flowChartInputOutput flowChartPredefinedProcess flowChartInternalStorage flowChartDocument flowChartMultidocument flowChartTerminator flowChartPreparation
        flowChartManualInput flowChartManualOperation flowChartConnector flowChartPunchedCard flowChartPunchedTape flowChartSummingJunction flowChartOr flowChartCollate flowChartSort
        flowChartExtract flowChartMerge flowChartOfflineStorage flowChartOnlineStorage flowChartMagneticTape flowChartMagneticDisk flowChartMagneticDrum flowChartDisplay flowChartDelay
        flowChartAlternateProcess flowChartOffpageConnector actionButtonBlank actionButtonHome actionButtonHelp actionButtonInformation actionButtonForwardNext actionButtonBackPrevious
        actionButtonEnd actionButtonBeginning actionButtonReturn actionButtonDocument actionButtonSound actionButtonMovie gear6 gear9 funnel mathPlus mathMinus mathMultiply mathDivide
        mathEqual mathNotEqual cornerTabs squareTabs plaqueTabs chartX chartStar chartPlus
        """;

    private static IEnumerable<string> All => Names.Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void EveryStandardShapeIsDefined()
    {
        Assert.Equal(187, All.Distinct().Count());
        Assert.Empty(All.Except(ShapeDefinition.PresetNames));
    }

    [Fact]
    public void ExtremeSizesAndAdjustmentsAreSafe()
    {
        foreach (var name in All)
        {
            var adjusts = ShapeDefinition.Preset(name)!.Adjusts;
            foreach (var (width, height) in new[] { (0.0, 0.0), (0.0, 80.0), (80.0, 0.0), (100.0, 100.0), (10000.0, 0.5), (0.5, 10000.0) })
            foreach (var value in new[] { double.NaN, 0, 1, -1e9, 50000, 1e9, 21600000 })
            {
                var shape = ShapeGeometry.Preset(name, width, height, double.IsNaN(value) ? [] : [.. adjusts.Select(a => (a.Name, value))]);
                foreach (var path in shape.Paths)
                {
                    var bounds = path.Geometry.Bounds;
                    Assert.True(bounds.IsEmpty || double.IsFinite(bounds.X + bounds.Y + bounds.Width + bounds.Height), $"{name} {width}x{height} {value}");
                }
            }
        }
    }

    [Theory]
    [InlineData("star5", 34, 30.7, 76, 61.2)]
    [InlineData("gear6", 24.5, 20.3, 85.4, 59.8)]
    [InlineData("circularArrow", 19.6, 15.3, 90.4, 64.8)]
    [InlineData("flowChartMultidocument", 0, 13.7, 94.7, 77.1)]
    [InlineData("pentagon", 21, 18.9, 89, 80)]
    public void TextAreasMatchPowerPoint(string name, double left, double top, double right, double bottom)
    {
        var rect = ShapeGeometry.Preset(name, 110, 80).TextRect;
        Assert.Equal(left, rect.Left, 0.2);
        Assert.Equal(top, rect.Top, 0.2);
        Assert.Equal(right, rect.Right, 0.2);
        Assert.Equal(bottom, rect.Bottom, 0.2);
    }

    // 弧の角度は、図形の大きさに合わせて伸ばす前の座標で読む（逆だと、横長の雲がゆがむ）
    [Fact]
    public void ArcAnglesAreReadInPathSpace()
    {
        var bounds = ShapeGeometry.Preset("cloud", 150, 45).Paths[0].Geometry.Bounds;
        Assert.Equal(-0.1, bounds.Left, 0.3);
        Assert.Equal(0.1, bounds.Top, 0.3);
        Assert.Equal(150.1, bounds.Right, 0.3);
        Assert.Equal(45.2, bounds.Bottom, 0.3);
    }

    [Fact]
    public void AdjustmentsUseTheStandardNames()
    {
        // 吹き出しの先: 中心から (-20.833%, 62.5%)
        var bounds = ShapeGeometry.Preset("wedgeRectCallout", 100, 100, ("adj1", 0), ("adj2", 80000)).Paths[0].Geometry.Bounds;
        Assert.Equal(new Rect(0, 0, 100, 130), new Rect(Math.Round(bounds.X, 6), Math.Round(bounds.Y, 6), Math.Round(bounds.Width, 6), Math.Round(bounds.Height, 6)));
    }
}
