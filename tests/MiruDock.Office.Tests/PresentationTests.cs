using System.IO;
using System.Text;
using System.Windows.Media;
using MiruDock.Documents;
using static MiruDock.Office.Tests.PptxBuilder;

namespace MiruDock.Office.Tests;

public sealed class PresentationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mirudock-office-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private async Task<Pixels> Draw(PptxBuilder builder, int page = 0)
    {
        using var document = await OfficeDocument.OpenAsync(builder.Save(Path.Combine(_folder, Guid.NewGuid() + ".pptx")));
        var image = await document.RenderPageAsync(page, 1440, CancellationToken.None);
        Assert.True(image is not null, document.LastError?.ToString());
        return new Pixels(image, 720);
    }

    private static string Text(string paragraphs, string body = "") => $"<p:txBody><a:bodyPr {body}/><a:lstStyle/>{paragraphs}</p:txBody>";

    private static string Run(string text, string properties = "sz=\"2000\"") => $"<a:p><a:r><a:rPr {properties}/><a:t>{text}</a:t></a:r></a:p>";

    private static void Near(Color expected, Color actual, int tolerance = 3) => Assert.True(
        Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance, $"{expected} のはずが {actual}");

    [Fact]
    public async Task ReportsSlidesAndSize()
    {
        using var document = await OfficeDocument.OpenAsync(new PptxBuilder().Slide("").Slide("").Save(Path.Combine(_folder, "a.pptx")));
        Assert.Equal(2, document.PageCount);
        Assert.Equal((960.0, 720.0), document.PageSizes[0]);
    }

    [Fact]
    public async Task ShapesAreDrawnInOrderWithTheirTransforms()
    {
        var pixels = await Draw(new PptxBuilder().Slide(
            Shape(100, 100, 100, 100, Solid("FF0000")) + Shape(150, 150, 100, 100, Solid("00FF00"))
            // 90 度回すと、縦長が横長になる
            + Shape(400, 100, 40, 200, Solid("0000FF"), transform: "rot=\"5400000\"")
            // 右向きの矢印を左右に反転すると、左の端は先（上下が白い）
            + Shape(400, 300, 200, 100, Solid("FF00FF"), geometry: "rightArrow", transform: "flipH=\"1\"")));
        Near(Colors.Red, pixels.At(120, 120));
        Near(Colors.Lime, pixels.At(160, 160));
        Near(Colors.Blue, pixels.At(330, 200));
        Near(Colors.White, pixels.At(420, 120));
        Near(Colors.White, pixels.At(410, 310));
        Near(Colors.Magenta, pixels.At(590, 350));
        Near(Colors.Magenta, pixels.At(410, 350));
    }

    [Fact]
    public async Task GroupsMapTheirChildrenAndFlip()
    {
        // 子の座標 0〜100 を、200〜400 に広げて左右に反転する
        const string Group = "<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"9\" name=\"g\"/></p:nvGrpSpPr><p:grpSpPr><a:xfrm flipH=\"1\"><a:off x=\"2540000\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"1270000\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"1270000\" cy=\"1270000\"/></a:xfrm></p:grpSpPr>";
        var pixels = await Draw(new PptxBuilder().Slide(Group + Shape(0, 0, 25, 100, Solid("FF0000")) + "</p:grpSp>"));
        Near(Colors.Red, pixels.At(395, 150));
        Near(Colors.Red, pixels.At(355, 150));
        Near(Colors.White, pixels.At(345, 150));
        Near(Colors.White, pixels.At(205, 150));
    }

    [Fact]
    public async Task PlaceholdersInheritPositionFillAndTextFromLayoutAndMaster()
    {
        const string Placeholder = "<p:sp><p:nvSpPr><p:cNvPr id=\"3\" name=\"t\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"title\"/></p:nvPr></p:nvSpPr>";
        var builder = new PptxBuilder
        {
            Master = Placeholder + "<p:spPr><a:xfrm><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"5080000\" cy=\"1270000\"/></a:xfrm></p:spPr><p:txBody><a:bodyPr anchor=\"b\" lIns=\"0\" bIns=\"0\"/><a:lstStyle/><a:p><a:r><a:t>マスターの見本の文字</a:t></a:r></a:p></p:txBody></p:sp>",
            Layout = Placeholder + $"<p:spPr>{Solid("FFFF00")}</p:spPr></p:sp>",
            TextStyles = "<p:txStyles><p:titleStyle><a:lvl1pPr algn=\"r\"><a:defRPr sz=\"4000\"/></a:lvl1pPr></p:titleStyle></p:txStyles>",
        };
        var pixels = await Draw(builder.Slide(Placeholder + "<p:spPr/>" + Text(Run("I", "")) + "</p:sp>"));
        Near(Colors.Yellow, pixels.At(110, 110)); // 位置はマスター、塗りはレイアウト
        var ink = pixels.Dark(100, 100, 400, 100)!.Value;
        Assert.InRange(ink.Left, 470, 493); // 右揃え（右の余白 7.2 ポイント）
        Assert.InRange(ink.Bottom, 188, 195); // 下に揃え、40 ポイントの基準線は下から 0.26 行
        Assert.InRange(ink.Bottom - ink.Top, 24, 32);
    }

    [Fact]
    public async Task MasterShapesCanBeHidden()
    {
        var master = Shape(0, 0, 720, 50, Solid("00FFFF"));
        Near(Colors.Cyan, (await Draw(new PptxBuilder { Master = master }.Slide(""))).At(10, 10));
        Near(Colors.White, (await Draw(new PptxBuilder { Master = master, SlideAttributes = "showMasterSp=\"0\"" }.Slide(""))).At(10, 10));
    }

    [Fact]
    public async Task BackgroundFillsThePage()
    {
        var pixels = await Draw(new PptxBuilder().Slide("", $"<p:bg><p:bgPr>{Solid("123456")}</p:bgPr></p:bg>"));
        Near(Color.FromRgb(0x12, 0x34, 0x56), pixels.At(700, 530));
    }

    [Fact]
    public async Task LineHeightIsOnePointTwoTimesTheSize()
    {
        var pixels = await Draw(new PptxBuilder().Slide(
            Shape(100, 100, 200, 300, "", Text(Run("H", "sz=\"4000\"") + Run("H", "sz=\"4000\"") + Run("H", "sz=\"4000\""), "tIns=\"0\" lIns=\"0\""))));
        var first = pixels.Dark(100, 100, 200, 46)!.Value;
        var third = pixels.Dark(100, 200, 200, 46)!.Value;
        Assert.Equal(96, third.Bottom - first.Bottom, 1.0);
    }

    [Fact]
    public async Task NumbersCountPerLevel()
    {
        // 2 段目をはさんでも 1 段目の番号は続く。幅で見分ける（1. 2. は同じ幅、10 番台は広い）
        static string Item(int level, string start = "") => $"<a:p><a:pPr marL=\"685800\" indent=\"-685800\" lvl=\"{level}\"><a:buAutoNum type=\"arabicPeriod\" {start}/></a:pPr><a:r><a:rPr sz=\"2000\"/><a:t>x</a:t></a:r></a:p>";
        var pixels = await Draw(new PptxBuilder().Slide(Shape(100, 100, 300, 300, "", Text(Item(0, "startAt=\"9\"") + Item(1) + Item(0, "startAt=\"9\""), "tIns=\"0\" lIns=\"0\""))));
        double Width(int line)
        {
            var ink = pixels.Dark(100, 100 + 24 * line, 50, 24)!.Value;
            return ink.Right - ink.Left;
        }
        Assert.True(Width(2) > Width(0) * 1.4, $"3 行目は「10.」のはず: {Width(0)} {Width(2)}");
    }

    [Fact]
    public async Task TablesGrowRowsAndUseBuiltInStyles()
    {
        static string Cell(string text) => $"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/>{Run(text)}</a:txBody><a:tcPr/></a:tc>";
        var table = "<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"4\" name=\"t\"/></p:nvGraphicFramePr><p:xfrm><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"508000\"/></p:xfrm><a:graphic><a:graphicData uri=\"t\">"
                    + "<a:tbl><a:tblPr firstRow=\"1\" bandRow=\"1\"><a:tableStyleId>{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}</a:tableStyleId></a:tblPr><a:tblGrid><a:gridCol w=\"1270000\"/><a:gridCol w=\"1270000\"/></a:tblGrid>"
                    + $"<a:tr h=\"254000\">{Cell("a")}{Cell("b")}</a:tr><a:tr h=\"254000\">{Cell("長い文字が入ると行の高さが増える")}{Cell("")}</a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>";
        var pixels = await Draw(new PptxBuilder().Slide(table));
        Near(Color.FromRgb(0x44, 0x72, 0xC4), pixels.At(190, 105)); // 見出しの行はアクセント 1
        Assert.NotEqual(Colors.White, pixels.At(290, 190)); // 書いてある高さ（合計 40 ポイント）より下まで伸びる
        Near(Colors.White, pixels.At(290, 330));
    }

    [Fact]
    public async Task ShrunkTextUsesWholePoints()
    {
        // 29 × 0.85 = 24.65 は 25 ポイントになる。行間は 20% 減（25 × 1.2 × 0.8 = 24）
        var pixels = await Draw(new PptxBuilder().Slide(Shape(100, 100, 300, 300, "",
            $"<p:txBody><a:bodyPr tIns=\"0\" lIns=\"0\"><a:normAutofit fontScale=\"85000\" lnSpcReduction=\"20000\"/></a:bodyPr><a:lstStyle/>{Run("H", "sz=\"2900\"")}{Run("H", "sz=\"2900\"")}{Run("H", "sz=\"2900\"")}{Run("H", "sz=\"2900\"")}</p:txBody>")));
        var ink = pixels.Dark(100, 95, 200, 200)!.Value;
        var single = (await Draw(new PptxBuilder().Slide(Shape(100, 100, 300, 300, "", Text(Run("H", "sz=\"2500\""), "tIns=\"0\" lIns=\"0\""))))).Dark(100, 95, 200, 200)!.Value;
        Assert.Equal(single.Bottom - single.Top + 72, ink.Bottom - ink.Top, 1.0);
    }

    [Fact]
    public async Task TextColorComesFromTheStyleOfTheLayout()
    {
        const string Placeholder = "<p:sp><p:nvSpPr><p:cNvPr id=\"3\" name=\"t\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"body\" idx=\"1\"/></p:nvPr></p:nvSpPr>";
        var builder = new PptxBuilder
        {
            Layout = Placeholder + "<p:spPr><a:xfrm><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"5080000\" cy=\"1270000\"/></a:xfrm></p:spPr><p:style><a:lnRef idx=\"0\"/><a:fillRef idx=\"0\"/><a:effectRef idx=\"0\"/><a:fontRef idx=\"minor\"><a:srgbClr val=\"FF0000\"/></a:fontRef></p:style></p:sp>",
            TextStyles = "<p:txStyles><p:bodyStyle><a:lvl1pPr><a:buNone/><a:defRPr sz=\"6000\"><a:solidFill><a:srgbClr val=\"0000FF\"/></a:solidFill></a:defRPr></a:lvl1pPr></p:bodyStyle></p:txStyles>",
        };
        var pixels = await Draw(builder.Slide(Placeholder + "<p:spPr/>" + Text(Run("■■", "")) + "</p:sp>"));
        Near(Colors.Red, pixels.At(140, 140));
    }

    [Fact]
    public async Task ShadowsFollowTheirDirectionAndScale()
    {
        static string Effect(string attributes) => $"<a:effectLst><a:outerShdw {attributes}><a:srgbClr val=\"808080\"/></a:outerShdw></a:effectLst>";
        var pixels = await Draw(new PptxBuilder().Slide(
            // 右へ 20 ポイント。図形を 90 度回しても、影の向きは変わらない
            Shape(100, 100, 100, 100, Solid("FF0000") + Effect("dist=\"254000\" dir=\"0\" rotWithShape=\"0\""), transform: "rot=\"5400000\"")
            // 高さを 1/4 にした影を、下端を基準に 40 ポイント下へ
            + Shape(400, 100, 100, 100, Solid("FF0000") + Effect("dist=\"508000\" dir=\"5400000\" sy=\"25000\" algn=\"b\""))));
        Near(Color.FromRgb(128, 128, 128), pixels.At(215, 150));
        Near(Colors.White, pixels.At(150, 215));
        Near(Color.FromRgb(128, 128, 128), pixels.At(450, 230));
        Near(Colors.White, pixels.At(450, 210));
        Near(Colors.White, pixels.At(450, 245));
    }

    [Fact]
    public async Task ReflectionsFadeBelowTheShape()
    {
        var pixels = await Draw(new PptxBuilder().Slide(Shape(100, 100, 100, 100,
            Solid("FF0000") + "<a:effectLst><a:reflection stA=\"50000\" endPos=\"50000\" dir=\"5400000\" sy=\"-100000\" algn=\"bl\"/></a:effectLst>")));
        Near(Color.FromRgb(255, 130, 130), pixels.At(150, 201), 8);
        Assert.InRange(pixels.At(150, 225).G, 180, 200);
        Near(Colors.White, pixels.At(150, 255));
    }

    [Fact]
    public async Task GradientCentersOutsideTheRangeStartFromTheMiddle()
    {
        var pixels = await Draw(new PptxBuilder().Slide(Shape(0, 0, 400, 400,
            "<a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"/></a:gs></a:gsLst><a:path path=\"circle\"><a:fillToRect l=\"50000\" t=\"50000\" r=\"100000\" b=\"100000\"/></a:path></a:gradFill>")));
        Near(Colors.Red, pixels.At(200, 200), 6);
        Near(Colors.Blue, pixels.At(2, 2), 40);
        Near(Colors.Blue, pixels.At(397, 397), 40);
    }

    [Fact]
    public async Task DiagramsUseTheSavedDrawing()
    {
        // 図形は 90 度回っていて、文字の範囲は -90 度（合わせて、文字は横向き）
        const string Drawing = "<dsp:drawing xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dsp:spTree><dsp:sp><dsp:spPr><a:xfrm rot=\"5400000\"><a:off x=\"1905000\" y=\"-1270000\"/><a:ext cx=\"1270000\" cy=\"3810000\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"FFFF00\"/></a:solidFill></dsp:spPr>"
            + "<dsp:txBody><a:bodyPr anchor=\"ctr\"/><a:lstStyle/><a:p><a:r><a:rPr sz=\"3000\"/><a:t>横に長い文字</a:t></a:r></a:p></dsp:txBody><dsp:txXfrm rot=\"-5400000\"><a:off x=\"635000\" y=\"0\"/><a:ext cx=\"3810000\" cy=\"1270000\"/></dsp:txXfrm></dsp:sp></dsp:spTree></dsp:drawing>";
        const string Data = "<dgm:dataModel xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dgm:extLst><a:ext uri=\"x\"><dsp:dataModelExt xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\" relId=\"rIdG\"/></a:ext></dgm:extLst></dgm:dataModel>";
        var builder = new PptxBuilder
        {
            SlideRelations = "<Relationship Id=\"rIdD\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/diagramData\" Target=\"../diagrams/data1.xml\"/><Relationship Id=\"rIdG\" Type=\"http://schemas.microsoft.com/office/2007/relationships/diagramDrawing\" Target=\"../diagrams/drawing1.xml\"/>",
        }.Part("ppt/diagrams/data1.xml", Encoding.UTF8.GetBytes(Data)).Part("ppt/diagrams/drawing1.xml", Encoding.UTF8.GetBytes(Drawing));
        var pixels = await Draw(builder.Slide("<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"4\" name=\"d\"/></p:nvGraphicFramePr><p:xfrm><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"5080000\" cy=\"2540000\"/></p:xfrm><a:graphic><a:graphicData uri=\"d\"><dgm:relIds xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" r:dm=\"rIdD\"/></a:graphicData></a:graphic></p:graphicFrame>"));
        Near(Colors.Yellow, pixels.At(440, 110));
        Near(Colors.White, pixels.At(300, 210));
        var ink = pixels.Dark(100, 100, 400, 100)!.Value;
        Assert.True(ink.Right - ink.Left > 150 && ink.Bottom - ink.Top < 40, ink.ToString());
    }

    [Fact]
    public async Task AlternateContentUsesTheFallbackForUnknownExtensions()
    {
        var pixels = await Draw(new PptxBuilder().Slide(
            $"<mc:AlternateContent><mc:Choice xmlns:zz=\"urn:unknown\" Requires=\"zz\">{Shape(0, 0, 100, 100, Solid("FF0000"))}</mc:Choice><mc:Fallback>{Shape(0, 0, 100, 100, Solid("00FF00"))}</mc:Fallback></mc:AlternateContent>"));
        Near(Colors.Lime, pixels.At(50, 50));
    }

    [Fact]
    public async Task BrokenPartsDoNotStopTheOthers()
    {
        var deep = string.Concat(Enumerable.Repeat("<p:grpSp><p:grpSpPr/>", 500)) + string.Concat(Enumerable.Repeat("</p:grpSp>", 500));
        var pixels = await Draw(new PptxBuilder().Slide(
            deep + Shape(double.MaxValue, 0, 10, 10, Solid("FF0000")) + "<p:pic><p:blipFill><a:blip r:embed=\"none\"/></p:blipFill></p:pic><p:sp/><p:graphicFrame/>"
            + Shape(0, 0, -5, -5, Solid("FF0000")) + Shape(0, 100, 50, 50, Solid("zzz"), Text("<a:p><a:pPr marL=\"NaN\" indent=\"-99999999999999\"/><a:r><a:rPr sz=\"-5\"/><a:t>x</a:t></a:r></a:p>"), geometry: "noSuchShape")
            + Shape(300, 300, 50, 50, Solid("0000FF"))));
        Near(Colors.Blue, pixels.At(320, 320));
    }

    [Fact]
    public async Task ABrokenSlideLeavesTheOtherSlidesReadable()
    {
        using var document = await OfficeDocument.OpenAsync(new PptxBuilder().RawSlide("<p:sld").Slide(Shape(0, 0, 100, 100, Solid("FF0000"))).Save(Path.Combine(_folder, "b.pptx")));
        Assert.Null(await document.RenderPageAsync(0, 200, CancellationToken.None));
        Assert.NotNull(document.LastError);
        Assert.NotNull(await document.RenderPageAsync(1, 200, CancellationToken.None));
    }

    [Fact]
    public async Task UnreadableFilesReportAShortReason()
    {
        var garbage = Path.Combine(_folder, "c.pptx");
        File.WriteAllText(garbage, "これは zip ではない");
        Assert.Equal("ファイルが壊れているため表示できません", (await Assert.ThrowsAsync<DocumentReadException>(() => OfficeDocument.OpenAsync(garbage))).Message);
        var encrypted = Path.Combine(_folder, "d.pptx");
        File.WriteAllBytes(encrypted, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[600]]);
        Assert.Contains("パスワード", (await Assert.ThrowsAsync<DocumentReadException>(() => OfficeDocument.OpenAsync(encrypted))).Message);
        await Assert.ThrowsAsync<DocumentReadException>(() => OfficeDocument.OpenAsync(Path.Combine(_folder, "none.pptx")));
    }

    [Fact]
    public async Task TheFileIsNotKeptOpen()
    {
        var path = new PptxBuilder().Slide("").Save(Path.Combine(_folder, "e.pptx"));
        using var document = await OfficeDocument.OpenAsync(path);
        File.Move(path, path + ".moved");
        using (File.Open(path + ".moved", FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Assert.NotNull(await document.RenderPageAsync(0, 100, CancellationToken.None));
    }

    [Fact]
    public async Task ExternalPicturesAreNotRead()
    {
        // 外部の参照は、関係の一覧に入れない（読みに行かず、図形ごと飛ばす）
        var builder = new PptxBuilder { SlideRelations = "<Relationship Id=\"rIdX\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"http://127.0.0.1:9/x.png\" TargetMode=\"External\"/>" };
        var pixels = await Draw(builder.Slide("<p:pic><p:nvPicPr><p:cNvPr id=\"5\" name=\"x\"/></p:nvPicPr><p:blipFill><a:blip r:link=\"rIdX\" r:embed=\"rIdX\"/><a:stretch/></p:blipFill><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1270000\" cy=\"1270000\"/></a:xfrm></p:spPr></p:pic>"));
        Near(Colors.White, pixels.At(50, 50));
    }
}
