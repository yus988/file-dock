using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Office.Drawings;
using FileDock.Office.Drawings.Shapes;
using FileDock.Office.Drawings.Texts;

namespace FileDock.Office.Tests;

public class DrawingTests
{
    private static Color Read(string xml, Color? placeholder = null) => ColorReader.Read(XElement.Parse(xml), new Theme(null), ColorMap.Default, placeholder)!.Value;

    [Fact]
    public void ColorsAndTheirAdjustments()
    {
        Assert.Equal(Color.FromRgb(0x44, 0x72, 0xC4), Read("<schemeClr val='accent1'/>"));
        Assert.Equal(Colors.White, Read("<schemeClr val='bg1'/>"));
        Assert.Equal(Colors.Red, Read("<schemeClr val='phClr'/>", Colors.Red));
        Assert.Equal(Color.FromRgb(0xDA, 0xE3, 0xF3), Read("<schemeClr val='accent1'><lumMod val='20000'/><lumOff val='80000'/></schemeClr>")); // Office の「白 + 基本色 80%」
        Assert.Equal(Color.FromRgb(0x2F, 0x55, 0x97), Read("<schemeClr val='accent1'><lumMod val='75000'/></schemeClr>"));
        Assert.Equal(128, Read("<srgbClr val='000000'><alpha val='50000'/></srgbClr>").A);
        Assert.Equal(Colors.DarkBlue, Read("<prstClr val='dkBlue'/>"));
        Assert.Null(ColorReader.Read(XElement.Parse("<prstClr val='../x'/>"), new Theme(null), ColorMap.Default));
    }

    [Fact]
    public void PresetShapesFitTheirSize()
    {
        foreach (var name in ShapeDefinition.PresetNames)
        foreach (var (width, height) in new[] { (100.0, 50.0), (50.0, 300.0), (0.0, 0.0), (100.0, 0.0), (5000.0, 1.0) })
        {
            var shape = ShapeGeometry.Preset(name, width, height);
            Assert.NotEmpty(shape.Paths);
            Assert.True(shape.TextRect.Width >= 0 && shape.TextRect.Height >= 0, name);
        }
        foreach (var name in new[] { "ellipse", "roundRect" })
        {
            var bounds = ShapeGeometry.Preset(name, 100, 50).Paths[0].Geometry.Bounds;
            Assert.Equal(0, bounds.X, 6);
            Assert.Equal(0, bounds.Y, 6);
            Assert.Equal(100, bounds.Width, 6);
            Assert.Equal(50, bounds.Height, 6);
        }
    }

    [Fact]
    public void CustomGeometryScalesItsPath()
    {
        var geometry = ShapeGeometry.Create(XElement.Parse(
            "<custGeom><gdLst><gd name='x' fmla='*/ w 1 2'/></gdLst><rect l='l' t='t' r='x' b='b'/><pathLst><path w='10' h='10'><moveTo><pt x='0' y='0'/></moveTo><lnTo><pt x='10' y='0'/></lnTo><lnTo><pt x='10' y='5'/></lnTo><close/></path></pathLst></custGeom>"), 200, 100);
        Assert.Equal(new System.Windows.Rect(0, 0, 200, 50), geometry.Paths[0].Geometry.Bounds);
        Assert.Equal(100, geometry.TextRect.Width, 3);
        // 分からない名前・式は、四角形にする
        Assert.Equal(100, ShapeGeometry.Create(XElement.Parse("<custGeom><gdLst><gd name='x' fmla='evil a b'/></gdLst><pathLst/></custGeom>"), 200, 100).Paths[0].Geometry.Bounds.Height, 3);
    }

    [Theory]
    [InlineData("arabicPeriod", 3, "3.")]
    [InlineData("alphaLcParenR", 28, "bb)")]
    [InlineData("romanUcPeriod", 1994, "MCMXCIV.")]
    [InlineData("arabicParenBoth", 2, "(2)")]
    [InlineData("circleNumDbPlain", 12, "⑫")]
    [InlineData("ea1JpnKorPlain", 23, "二十三")]
    public void AutoNumbers(string type, int number, string expected) => Assert.Equal(expected, AutoNumber.Format(type, number));

    [Fact]
    public void LengthsAcceptUnits()
    {
        Assert.Equal(96, Units.Emu("914400"), 3);
        Assert.Equal(96, Units.Emu("1in"), 3);
        Assert.Equal(0.5, Units.Percent("50000"));
        Assert.Equal(0.5, Units.Percent("50%"));
        Assert.Null(Units.Number("NaN"));
        Assert.Null(Units.Number("1e999"));
    }
}
