using System.Text;
using FileDock.Documents.Sheets;

namespace FileDock.Documents.Tests.Sheets;

public class XlsxReaderTests : TempFolderTests
{
    private Workbook Open(XlsxBuilder builder, SheetLimits? limits = null) =>
        SheetReader.Open(builder.Save(PathOf(Guid.NewGuid().ToString("N") + ".xlsx")), limits ?? SheetLimits.Default, CancellationToken.None);

    private Sheet Read(XlsxBuilder builder, SheetLimits? limits = null) => Open(builder, limits).ReadSheet(0, CancellationToken.None);

    private static string Rows(string cells) => $"<sheetData>{cells}</sheetData>";

    [Fact]
    public void ReadsEveryKindOfValue()
    {
        var sheet = Read(new XlsxBuilder
        {
            SharedStrings = "<si><t>文字</t></si><si><t xml:space=\"preserve\"> 空白 </t><rPh sb=\"0\" eb=\"1\"><t>フリガナ</t></rPh></si>"
                + "<si><r><t>前</t></r><r><rPr><b/><color rgb=\"FFFF0000\"/><sz val=\"14\"/></rPr><t>赤</t></r></si>",
        }.Sheet("表", Rows("""
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c><c r="D1"><v>1.5</v></c></row>
            <row r="3"><c r="A3" t="b"><v>1</v></c><c r="B3" t="e"><v>#DIV/0!</v></c><c r="C3" t="str"><f>A1&amp;"x"</f><v>文字x</v></c>
              <c r="D3" t="inlineStr"><is><t>中_x000D__x000A_行</t></is></c><c r="E3" t="s"><v>999</v></c><c r="F3"><f>1+1</f></c></row>
            """)));
        Assert.Equal((3, 5), (sheet.RowCount, sheet.ColumnCount));
        Assert.Equal("文字", sheet.DisplayText(0, 0));
        Assert.Equal(" 空白 ", sheet.DisplayText(0, 1));
        Assert.True(sheet.TryGetCell(0, 2, out var rich));
        Assert.Equal("前赤", rich.Text);
        Assert.Equal(new RichTextRun(1, 1, new SheetFont("Yu Gothic UI", 14, Bold: true, Color: new SheetColor(255, 0, 0))), rich.Rich!.Runs[1]);
        Assert.Equal("1.5", sheet.DisplayText(0, 3));
        Assert.Equal("", sheet.DisplayText(1, 0));
        Assert.Equal("TRUE", sheet.DisplayText(2, 0));
        Assert.Equal("#DIV/0!", sheet.DisplayText(2, 1));
        Assert.Equal("文字x", sheet.DisplayText(2, 2));
        Assert.Equal("=A1&\"x\"", sheet.FormulaAt(2, 2));
        Assert.Equal("中\n行", sheet.DisplayText(2, 3));
        Assert.True(sheet.HasUncalculatedFormula);
        Assert.Equal("=1+1", sheet.FormulaAt(2, 5));
    }

    [Fact]
    public void CellsWithoutReferencesAndOutOfOrder()
    {
        var sheet = Read(new XlsxBuilder().Sheet("表", Rows("""<row><c><v>1</v></c><c><v>2</v></c></row><row><c r="C2"><v>3</v></c><c r="A2"><v>4</v></c></row><row r="1"><c r="B1"><v>9</v></c></row>""")));
        Assert.Equal(["1", "9", "4", "3"], new[] { (0, 0), (0, 1), (1, 0), (1, 2) }.Select(p => sheet.DisplayText(p.Item1, p.Item2)));
    }

    [Fact]
    public void SharedFormulasShiftRelativeReferences()
    {
        var sheet = Read(new XlsxBuilder().Sheet("表", Rows("""
            <row r="1"><c r="B1"><f t="shared" ref="B1:C2" si="0">A1*$D$1+SUM(A$1:$A1)+LOG10(Q1!A1)&amp;"A1"&amp;'A1'!B2+SUM(A:A)</f><v>1</v></c></row>
            <row r="2"><c r="C2"><f t="shared" si="0"/><v>2</v></c></row>
            """)));
        Assert.Equal("=B2*$D$1+SUM(B$1:$A2)+LOG10(Q1!B2)&\"A1\"&'A1'!C3+SUM(B:B)", sheet.FormulaAt(1, 2));
    }

    [Fact]
    public void ReadsLayoutSettings()
    {
        var sheet = Read(new XlsxBuilder().Sheet("表", """
            <sheetViews><sheetView showGridLines="0" showZeros="0" topLeftCell="A3"><pane xSplit="1" ySplit="2" topLeftCell="B9" state="frozen"/></sheetView></sheetViews>
            <sheetFormatPr defaultColWidth="9.5" defaultRowHeight="18" zeroHeight="1"/>
            <cols><col min="1" max="2" width="20" customWidth="1"/><col min="3" max="16384" hidden="1"/></cols>
            <sheetData><row r="1" ht="30" customHeight="1"><c r="A1"><v>0</v></c></row><row r="2" hidden="1"><c r="A2"><v>1</v></c></row></sheetData>
            <mergeCells><mergeCell ref="A1:B2"/><mergeCell ref="broken"/><mergeCell ref="C5"/></mergeCells>
            """));
        Assert.False(sheet.ShowGridLines);
        Assert.Equal("", sheet.DisplayText(0, 0));
        Assert.Equal((4, 1), (sheet.FrozenRows, sheet.FrozenColumns));
        Assert.Equal((9.5, 18.0, true), (sheet.DefaultColumnWidth, sheet.DefaultRowHeight, sheet.DefaultRowHidden));
        Assert.Equal([new SheetColumns(0, 1, 20, false, -1), new SheetColumns(2, 16383, null, true, -1)], sheet.Columns);
        Assert.Equal(30, sheet.RowAt(0)!.Height);
        Assert.True(sheet.RowAt(1)!.Hidden);
        Assert.Equal([new CellRange(0, 0, 1, 1)], sheet.Merges);
    }

    [Fact]
    public void ReadsStylesWithThemeAndTint()
    {
        var sheet = Read(new XlsxBuilder
        {
            Styles = """
                <numFmts><numFmt numFmtId="164" formatCode="yyyy/m/d"/></numFmts>
                <fonts><font><sz val="11"/><name val="Meiryo"/></font><font><b/><i val="0"/><u/><strike/><sz val="14"/><color theme="0"/><name val="Arial"/></font></fonts>
                <fills><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor theme="4" tint="0.8"/></patternFill></fill></fills>
                <borders><border/><border><left style="thin"><color auto="1"/></left><bottom style="double"><color indexed="10"/></bottom></border></borders>
                <cellStyleXfs><xf fontId="0"/></cellStyleXfs>
                <cellXfs><xf/><xf numFmtId="164" fontId="1" fillId="2" borderId="1"><alignment horizontal="center" vertical="top" wrapText="1" indent="2" textRotation="90"/></xf></cellXfs>
                """,
        }.Sheet("表", Rows("""<row r="1"><c r="A1" s="1"><v>46382</v></c><c r="B1" s="99"><v>1</v></c></row>""")));
        var style = sheet.StyleAt(0, 0);
        Assert.Equal(new SheetFont("Arial", 14, Bold: true, Italic: false, Underline: true, Strike: true, SheetColor.White), style.Font);
        Assert.Equal(new SheetColor(0xDC, 0xE6, 0xF2), style.Fill); // Office の「アクセント 1、白 + 80%」（Office の計算は DCE6F1。丸めの差で 1 だけ違う）
        Assert.Equal(new BorderEdge(BorderLine.Thin, SheetColor.Black), style.Borders.Left);
        Assert.Equal(new BorderEdge(BorderLine.Double, new SheetColor(255, 0, 0)), style.Borders.Bottom);
        Assert.Equal((CellHorizontalAlignment.Center, CellVerticalAlignment.Top, true, 2, 90), (style.Horizontal, style.Vertical, style.Wrap, style.Indent, style.Rotation));
        Assert.True(style.Format.HasCalendar);
        Assert.Equal("Meiryo", sheet.NormalFont.Name);
        Assert.Equal(sheet.Styles[0], sheet.StyleAt(0, 1)); // 範囲の外の番号は既定
    }

    [Fact]
    public void EmptyCellsTakeRowThenColumnStyle()
    {
        var sheet = Read(new XlsxBuilder
        {
            Styles = "<fonts><font/></fonts><fills><fill/><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF112233\"/></patternFill></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"445566\"/></patternFill></fill></fills>"
                + "<cellXfs><xf/><xf fillId=\"1\"/><xf fillId=\"2\"/></cellXfs>",
        }.Sheet("表", "<cols><col min=\"2\" max=\"2\" style=\"1\"/></cols>" + Rows("<row r=\"1\" s=\"2\" customFormat=\"1\"/>")));
        Assert.Equal(new SheetColor(0x44, 0x55, 0x66), sheet.StyleAt(0, 1).Fill);
        Assert.Equal(new SheetColor(0x11, 0x22, 0x33), sheet.StyleAt(5, 1).Fill);
        Assert.Null(sheet.StyleAt(5, 0).Fill);
    }

    [Fact]
    public void SheetListSkipsHiddenAndIsReadOnDemand()
    {
        var path = new XlsxBuilder()
            .Sheet("一", Rows("<row><c><v>1</v></c></row>"))
            .Sheet("隠し", "", state: "hidden")
            .Sheet("壊れ", "<sheetData><row></sheetData>")
            .Sheet("グラフ", "", type: "chartsheet")
            .Save(PathOf("a.xlsx"));
        var workbook = SheetReader.Open(path, CancellationToken.None);
        Assert.Equal(["一", "壊れ", "グラフ"], workbook.SheetNames);
        Assert.Equal("1", workbook.ReadSheet(0, CancellationToken.None).DisplayText(0, 0));
        Assert.Same(workbook.ReadSheet(0, CancellationToken.None), workbook.ReadSheet(0, CancellationToken.None));
        Assert.Throws<DocumentReadException>(() => workbook.ReadSheet(1, CancellationToken.None));
        Assert.True(workbook.ReadSheet(2, CancellationToken.None).HasChart);
        File.Delete(path); // 開いたままにしていない
    }

    [Fact]
    public void AChangedFileIsNotMixedWithTheOldStrings()
    {
        var path = new XlsxBuilder().Sheet("一", "").Sheet("二", "").Save(PathOf("a.xlsx"));
        var workbook = SheetReader.Open(path, CancellationToken.None);
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Contains("変更", Assert.Throws<DocumentReadException>(() => workbook.ReadSheet(1, CancellationToken.None)).Message);
    }

    [Fact]
    public void ReadsWhileAnotherProgramHasTheFileOpen()
    {
        var path = new XlsxBuilder().Sheet("一", Rows("<row><c><v>7</v></c></row>")).Save(PathOf("a.xlsx"));
        using var other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        Assert.Equal("7", SheetReader.Open(path, CancellationToken.None).ReadSheet(0, CancellationToken.None).DisplayText(0, 0));
    }

    [Fact]
    public void ReadsPicturesAndChartsButNotExternalFiles()
    {
        byte[] picture = [1, 2, 3];
        const string drawing = """
            <d:wsDr xmlns:d="http://x/sd" xmlns:a="http://x/a" xmlns:r="http://x/r">
              <d:twoCellAnchor><d:from><d:col>1</d:col><d:colOff>9525</d:colOff><d:row>2</d:row><d:rowOff>19050</d:rowOff></d:from><d:to><d:col>4</d:col><d:colOff>0</d:colOff><d:row>9</d:row><d:rowOff>0</d:rowOff></d:to>
                <d:pic><d:blipFill><a:blip r:embed="rId1"/><a:srcRect l="25000"/></d:blipFill></d:pic></d:twoCellAnchor>
              <d:oneCellAnchor><d:from><d:col>0</d:col><d:row>0</d:row></d:from><d:ext cx="952500" cy="476250"/><d:pic><d:blipFill><a:blip r:embed="rId2"/></d:blipFill></d:pic></d:oneCellAnchor>
              <d:oneCellAnchor><d:from><d:col>0</d:col><d:row>0</d:row></d:from><d:ext cx="952500" cy="476250"/><d:pic><d:blipFill><a:blip r:embed="rId1"/></d:blipFill></d:pic></d:oneCellAnchor>
              <d:twoCellAnchor><d:graphicFrame><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"/></a:graphic></d:graphicFrame></d:twoCellAnchor>
            </d:wsDr>
            """;
        var sheet = Read(new XlsxBuilder().Sheet("表", "<sheetData/><drawing r:id=\"rId1\"/>")
            .Relations("xl/worksheets/_rels/sheet1.xml.rels", ("rId1", "drawing", "../drawings/drawing1.xml", false))
            .Part("xl/drawings/drawing1.xml", drawing)
            .Relations("xl/drawings/_rels/drawing1.xml.rels", ("rId1", "image", "../media/a.png", false), ("rId2", "image", "file:///C:/secret.png", true))
            .Part("xl/media/a.png", picture));
        Assert.True(sheet.HasChart);
        Assert.Equal(2, sheet.Images.Count);
        Assert.Equal(picture, sheet.Images[0].Data);
        Assert.Equal(new ImageCorner(2, 1, 1, 2), sheet.Images[0].From);
        Assert.Equal(0.25, sheet.Images[0].Crop.Left);
        Assert.Equal((100.0, 50.0), (sheet.Images[1].Width, sheet.Images[1].Height));
        Assert.Equal((10, 5), (sheet.RowCount, sheet.ColumnCount));
    }

    [Fact]
    public void TableStylesColorTheCells()
    {
        var sheet = Read(new XlsxBuilder().Sheet("表", Rows("""<row r="1"><c r="A1"><v>1</v></c></row><row r="2"/><row r="3"><c r="B3"><v>3</v></c></row>"""))
            .Relations("xl/worksheets/_rels/sheet1.xml.rels", ("rId1", "table", "../tables/table1.xml", false))
            .Part("xl/tables/table1.xml", "<table ref=\"A1:B3\"><tableStyleInfo name=\"TableStyleMedium2\" showRowStripes=\"1\"/></table>"));
        var header = sheet.StyleAt(0, 1);
        Assert.Equal((new SheetColor(0x4F, 0x81, 0xBD), SheetColor.White, true), (header.Fill!.Value, header.Font.Color!.Value, header.Font.Bold));
        Assert.Equal(new SheetColor(0xDC, 0xE6, 0xF2), sheet.StyleAt(1, 0).Fill);
        Assert.Null(sheet.StyleAt(2, 0).Fill);
        Assert.True(sheet.StyleAt(2, 1).Borders is { Right.IsVisible: true, Bottom.IsVisible: true, Left.IsVisible: false });
    }

    [Theory]
    [InlineData(21, 28, 11)]
    public void EveryBuiltInTableStyleExists(int light, int medium, int dark)
    {
        var palette = new SheetPalette();
        foreach (var (kind, count) in new[] { ("Light", light), ("Medium", medium), ("Dark", dark) })
        {
            for (var i = 1; i <= count; i++) Assert.NotNull(TableStyle.BuiltIn($"TableStyle{kind}{i}", palette));
            Assert.Null(TableStyle.BuiltIn($"TableStyle{kind}{count + 1}", palette));
        }
        Assert.Null(TableStyle.BuiltIn("TableStyleMedium", palette));
    }

    [Fact]
    public void The1904WorkbookShiftsDates()
    {
        var sheet = Read(new XlsxBuilder { WorkbookProperties = "date1904=\"1\"", Styles = "<fonts><font/></fonts><cellXfs><xf numFmtId=\"14\"/></cellXfs>" }
            .Sheet("表", Rows("<row><c><v>0</v></c></row>")));
        Assert.Equal("1904/1/1", sheet.DisplayText(0, 0));
    }

    [Fact]
    public void StopsAtTheLimits()
    {
        var rows = string.Concat(Enumerable.Range(1, 20).Select(r => $"<row r=\"{r}\"><c r=\"A{r}\"><v>{r}</v></c><c r=\"B{r}\"><v>{r}</v></c></row>"));
        var builder = () => new XlsxBuilder().Sheet("表", Rows(rows) + "<mergeCells><mergeCell ref=\"A1:B1\"/></mergeCells>");
        var byRows = Read(builder(), new SheetLimits { MaxRows = 5 });
        Assert.True(byRows.Truncated);
        Assert.Equal(5, byRows.RowCount);
        Assert.Single(byRows.Merges); // セルの後ろの指定も読む
        var byCells = Read(builder(), new SheetLimits { MaxCells = 7 });
        Assert.True(byCells.Truncated);
        Assert.Equal(4, byCells.RowCount);
        Assert.False(Read(builder(), new SheetLimits { MaxRows = 20 }).Truncated);
        // 上限の後が書式だけの空のセルなら、途中までとは言わない
        var styled = new XlsxBuilder().Sheet("表", Rows("<row r=\"1\"><c r=\"A1\"><v>1</v></c></row><row r=\"9\"><c r=\"A9\" s=\"0\"/></row>"));
        Assert.False(Read(styled, new SheetLimits { MaxRows = 5 }).Truncated);
    }

    [Fact]
    public void RefusesZipBombs()
    {
        var builder = () => new XlsxBuilder().Sheet("表", Rows("<row><c><v>1</v></c></row>") + new string(' ', 200_000));
        Assert.Contains("上限", Assert.Throws<DocumentReadException>(() => Read(builder(), new SheetLimits { MaxEntryBytes = 50_000 })).Message);
        Assert.Contains("上限", Assert.Throws<DocumentReadException>(() => Read(builder(), new SheetLimits { MaxTotalBytes = 50_000 })).Message);
    }

    [Fact]
    public void RefusesDocumentTypeDefinitions()
    {
        var path = PathOf("a.xlsx");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open()))
        {
            writer.Write("<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///C:/Windows/win.ini\">]><workbook>&a;</workbook>");
        }
        Assert.Throws<DocumentReadException>(() => SheetReader.Open(path, CancellationToken.None));
    }

    [Fact]
    public void BrokenAndProtectedFiles()
    {
        string Write(string name, byte[] data)
        {
            File.WriteAllBytes(PathOf(name), data);
            return PathOf(name);
        }

        string MessageOf(string path) => Assert.Throws<DocumentReadException>(() => SheetReader.Open(path, CancellationToken.None)).Message;

        Assert.Equal("パスワードで保護されているため表示できません", MessageOf(Write("ole.xlsx", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0])));
        Assert.Contains("壊れている", MessageOf(Write("empty.xlsx", [])));
        Assert.Contains("壊れている", MessageOf(Write("text.xlsx", Encoding.UTF8.GetBytes("hello, this is not a zip"))));
        Assert.Contains("開けない", MessageOf(PathOf("missing.xlsx")));
        var whole = File.ReadAllBytes(new XlsxBuilder().Sheet("表", Rows("")).Save(PathOf("ok.xlsx")));
        Assert.Contains("壊れている", MessageOf(Write("cut.xlsx", whole[..(whole.Length / 2)])));
    }

    [Fact]
    public void CancellationStopsReading()
    {
        var path = new XlsxBuilder().Sheet("表", Rows("<row><c><v>1</v></c></row>")).Save(PathOf("a.xlsx"));
        using var cancellation = new CancellationTokenSource();
        var workbook = SheetReader.Open(path, cancellation.Token);
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => workbook.ReadSheet(0, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => SheetReader.Open(path, cancellation.Token));
        Assert.Equal("1", workbook.ReadSheet(0, CancellationToken.None).DisplayText(0, 0));
    }

    [Theory]
    [InlineData("A1", 0, 0)]
    [InlineData("$AB$12", 11, 27)]
    [InlineData("XFD1048576", 1048575, 16383)]
    public void ParsesAddresses(string text, int row, int column)
    {
        Assert.True(CellAddress.TryParse(text, out var r, out var c));
        Assert.Equal((row, column), (r, c));
        Assert.Equal(text.Replace("$", ""), CellAddress.Of(r, c));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("1")]
    [InlineData("A0")]
    [InlineData("XFE1")]
    [InlineData("A1048577")]
    [InlineData("A1x")]
    public void RejectsBadAddresses(string text) => Assert.False(CellAddress.TryParse(text, out _, out _));
}
