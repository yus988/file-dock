using MiruDock.Office.Words;
using MiruDock.Office.Words.Layout;
using static MiruDock.Office.Tests.Words.DocxBuilder;

namespace MiruDock.Office.Tests.Words;

/// <summary>Word の文書の割り付け。期待する値は、本物の Word の出力を測って分かった決まりから。</summary>
public class WordLayoutTests
{
    private const string Justified = "<w:jc w:val=\"both\"/>";

    private static async Task<IReadOnlyList<PlacedLine>> Lay(string body, string? section = null, string styles = "", string? numbering = null) =>
        [.. (await WordLines.With(Make(body, section, styles, numbering), WordLines.Of)).Where(l => l.Text.Length > 0)];

    private static string Kana(int count) => new('あ', count);

    private static string Many(int count, string properties = "") => string.Concat(Enumerable.Range(0, count).Select(i => P($"行{i}", properties)));

    // ---- 書式の継承 ----

    [Fact]
    public async Task StylesInheritAndDirectFormattingWins()
    {
        const string styles = "<w:style w:type=\"paragraph\" w:styleId=\"base\"><w:pPr><w:ind w:left=\"400\"/></w:pPr><w:rPr><w:sz w:val=\"40\"/></w:rPr></w:style><w:style w:type=\"paragraph\" w:styleId=\"child\"><w:basedOn w:val=\"base\"/></w:style>";
        var lines = await Lay(P("ああ", "<w:pStyle w:val=\"child\"/>") + P("ああ", "<w:pStyle w:val=\"child\"/><w:ind w:left=\"0\"/>", "<w:sz w:val=\"20\"/>"), styles: styles);
        Assert.Equal((70, 40), (lines[0].X, lines[0].Width), Near);
        Assert.Equal((50, 20), (lines[1].X, lines[1].Width), Near);
    }

    [Fact]
    public async Task HiddenAndDeletedTextIsNotShown()
    {
        var lines = await Lay($"<w:p>{R("見える")}{R("隠し", "<w:vanish/>")}<w:del><w:r><w:delText>削除</w:delText></w:r></w:del><w:ins>{R("挿入")}</w:ins></w:p>");
        Assert.Equal("見える挿入", Assert.Single(lines).Text);
    }

    // ---- 段落 ----

    [Fact]
    public async Task TabsAlignToTheirStops()
    {
        var lines = await Lay("<w:p><w:pPr><w:tabs><w:tab w:val=\"right\" w:pos=\"4000\"/></w:tabs></w:pPr>" + R("あ") + "<w:r><w:tab/></w:r>" + R("いう") + "</w:p>");
        Assert.Equal(200, Assert.Single(lines).Width, 1);
    }

    [Fact]
    public async Task ClosingPunctuationDoesNotStartALine()
    {
        var lines = await Lay(P(Kana(20) + "。" + Kana(3)));
        Assert.Equal(Kana(19), lines[0].Text);
        Assert.StartsWith("あ。", lines[1].Text);
    }

    [Fact]
    public async Task JustifiedLinesHangPunctuationAndShrinkSpaces()
    {
        // 句点は余白にぶら下がる
        Assert.Equal(Kana(20) + "。", (await Lay(P(Kana(20) + "。" + Kana(3), Justified)))[0].Text);
        // 空白は 4 分の 3 の幅まで詰まるので、5 ポイント足りない行にも入る。左揃えでは詰まらない
        const string words = "aaaaaa bbbbbb cccccc dddddd eeeeee ffffff";
        Assert.Equal(words, (await Lay(P(words, Justified)))[0].Text);
        Assert.Equal(2, (await Lay(P(words))).Count);
    }

    [Fact]
    public async Task SpaceBetweenParagraphsIsTheLargerOne()
    {
        var lines = await Lay(P("一", "<w:spacing w:after=\"200\"/>") + P("二", "<w:spacing w:before=\"400\"/>"));
        Assert.Equal(13 + 20, lines[1].Baseline - lines[0].Baseline, 0.3);
    }

    // ---- 番号 ----

    [Fact]
    public async Task NumbersCountPerLevelAndRestart()
    {
        static string Level(int i, string format, string text) => $"<w:lvl w:ilvl=\"{i}\"><w:start w:val=\"1\"/><w:numFmt w:val=\"{format}\"/><w:suff w:val=\"nothing\"/><w:lvlText w:val=\"{text}\"/></w:lvl>";
        var numbering = $"<w:abstractNum w:abstractNumId=\"0\">{Level(0, "decimal", "第%1章")}{Level(1, "decimal", "%1.%2")}{Level(2, "aiueoFullWidth", "(%3)")}</w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>";
        static string Item(int level) => P("-", $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"1\"/></w:numPr>");
        var lines = await Lay(Item(0) + Item(1) + Item(1) + Item(2) + Item(2) + Item(0) + Item(1), numbering: numbering);
        Assert.Equal(["第1章-", "1.1-", "1.2-", "(ア)-", "(イ)-", "第2章-", "2.1-"], lines.Select(l => l.Text));
    }

    // ---- ページ割り ----

    [Fact]
    public async Task PagesBreakWhereWordBreaksThem()
    {
        Assert.Equal([1, 2], (await Lay(P("一") + P("二", "<w:pageBreakBefore/>"))).Select(l => l.Page));
        // 見出しは、次の段落と同じページへ
        var keep = await Lay(Many(9) + P("見出し", "<w:keepNext/>") + P("本文"));
        Assert.Equal((2, 2), (keep[^2].Page, keep[^1].Page));
        // 段落の最後の 1 行だけを次のページに残さない（2 行ずつに分ける）
        var widow = await Lay(Many(7) + P(Kana(80)));
        Assert.Equal([1, 1, 2, 2], widow.TakeLast(4).Select(l => l.Page));
        var free = await Lay(Many(7) + P(Kana(80), "<w:widowControl w:val=\"0\"/>"));
        Assert.Equal([1, 1, 1, 2], free.TakeLast(4).Select(l => l.Page));
    }

    [Fact]
    public async Task ColumnsFillInOrder()
    {
        var lines = await Lay(Many(15), Section("<w:cols w:num=\"2\" w:space=\"400\"/>"));
        Assert.All(lines, l => Assert.Equal(1, l.Page));
        Assert.Equal(50, lines[9].X, 1);
        Assert.Equal(160, lines[10].X, 1);
        Assert.Equal(lines[0].Baseline, lines[10].Baseline, 1);
    }

    [Fact]
    public async Task OddPageSectionsInsertABlankPage()
    {
        var pages = await WordLines.With(Make($"<w:p><w:pPr>{Section()}</w:pPr>{R("一")}</w:p>" + P("二"), Section("<w:type w:val=\"oddPage\"/>")), p => p.Pages.Select(x => (x.Number, x.IsBlank)).ToList());
        Assert.Equal([(1, false), (2, true), (3, false)], pages);
    }

    [Fact]
    public async Task PageFieldsAreCalculated()
    {
        const string page = "<w:fldSimple w:instr=\" PAGE \"><w:r><w:t>99</w:t></w:r></w:fldSimple>", total = "<w:fldSimple w:instr=\" NUMPAGES \"><w:r><w:t>99</w:t></w:r></w:fldSimple>";
        var lines = await Lay(P("一") + $"<w:p><w:pPr><w:pageBreakBefore/></w:pPr>{page}{R("/")}{total}</w:p>");
        Assert.Equal("2/2", lines[^1].Text);
    }

    // ---- 表 ----

    [Fact]
    public async Task TablesPlaceMergedCells()
    {
        var table = Table([1000, 1000, 1000],
            Row(Cell(2000, P("横"), "<w:gridSpan w:val=\"2\"/>") + Cell(1000, P("縦"), "<w:vMerge w:val=\"restart\"/>")),
            Row(Cell(1000, P("左")) + Cell(1000, P("中")) + Cell(1000, P("出ない"), "<w:vMerge/>")));
        var lines = await Lay(table);
        Assert.Equal(["横", "縦", "左", "中"], lines.Select(l => l.Text));
        Assert.Equal(100, lines[1].X - lines[0].X, 1);
        Assert.Equal(50, lines[3].X - lines[2].X, 1);
    }

    [Fact]
    public async Task HeaderRowsRepeatOnEveryPage()
    {
        var rows = Enumerable.Range(0, 14).Select(i => Row(Cell(2000, P($"行{i}")))).Prepend(Row(Cell(2000, P("見出し")), "<w:tblHeader/>")).ToArray();
        var lines = await Lay(Table([2000], rows));
        Assert.Equal([1, 2], lines.Where(l => l.Text == "見出し").Select(l => l.Page));
        Assert.Equal(14, lines.Count(l => l.Text.StartsWith('行')));
    }

    [Fact]
    public async Task RowsSplitWithoutLeavingASingleLine()
    {
        // 2 行の段落は、行の途中では切れない
        var lines = await Lay(Many(9) + Table([2400], Row(Cell(2400, P(Kana(15))))));
        Assert.Equal([2, 2], lines.TakeLast(2).Select(l => l.Page));
    }

    // ---- 図の回り込み ----

    [Fact]
    public async Task TextWrapsAroundFloatingShapes()
    {
        const int emu = 12700;
        var shape = $"<w:r><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" relativeHeight=\"1\" behindDoc=\"0\"><wp:positionH relativeFrom=\"column\"><wp:posOffset>0</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV><wp:extent cx=\"{100 * emu}\" cy=\"{20 * emu}\"/><wp:wrapSquare wrapText=\"bothSides\"/><wp:docPr id=\"1\" name=\"s\"/><a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"><wps:wsp><wps:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{100 * emu}\" cy=\"{20 * emu}\"/></a:xfrm><a:prstGeom prst=\"rect\"/></wps:spPr><wps:bodyPr/></wps:wsp></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r>";
        var lines = await Lay($"<w:p>{shape}{R(Kana(45))}</w:p>");
        Assert.Equal([150, 150, 50, 50], lines.Select(l => Math.Round(l.X)));
        Assert.Equal([10, 10, 20, 5], lines.Select(l => l.Text.Length));
    }

    // ---- 壊れた文書 ----

    [Fact]
    public async Task BrokenDocumentsStillOpen()
    {
        const string loop = "<w:style w:type=\"paragraph\" w:styleId=\"x\"><w:basedOn w:val=\"y\"/></w:style><w:style w:type=\"paragraph\" w:styleId=\"y\"><w:basedOn w:val=\"x\"/></w:style>";
        Assert.Equal("本文", Assert.Single(await Lay(P("本文", "<w:pStyle w:val=\"x\"/>"), styles: loop)).Text);

        var nested = P("底");
        for (var i = 0; i < 60; i++) nested = Table([2000], Row(Cell(2000, nested + P(""))));
        Assert.Contains(await Lay(nested + P("後")), l => l.Text == "後");

        var huge = await Lay(P("大", "<w:ind w:left=\"99999999999\" w:right=\"-2147483648\"/><w:spacing w:before=\"999999999\" w:line=\"1\" w:lineRule=\"exact\"/>", "<w:sz w:val=\"999999999\"/>") + P("後"));
        Assert.Contains(huge, l => l.Text == "後");
    }

    [Fact]
    public async Task NegativeSizesDrawAnEmptyArea()
    {
        // 字下げが本文の幅を越える段落の囲みと、幅の無いページ
        const string box = "<w:pBdr><w:top w:val=\"single\" w:sz=\"8\"/><w:bottom w:val=\"single\" w:sz=\"8\"/><w:left w:val=\"single\" w:sz=\"8\"/></w:pBdr><w:shd w:val=\"clear\" w:fill=\"FFFF00\"/><w:ind w:left=\"9000\" w:right=\"9000\"/>";
        const string floating = "<w:tbl><w:tblPr><w:tblpPr w:leftFromText=\"-9000\" w:rightFromText=\"-9000\" w:topFromText=\"-9000\" w:bottomFromText=\"-9000\" w:vertAnchor=\"text\" w:tblpY=\"1\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"500\"/></w:tblGrid><w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl>";
        await WordLines.With(Make(P("あ", box) + floating + P("後")), Draw);
        await WordLines.With(Make(P("あ", box), Section().Replace("w:right=\"1000\"", "w:right=\"9000\"")), Draw);

        static int Draw(WordPages pages)
        {
            for (var i = 0; i < pages.PageSizes.Count; i++)
            {
                using var dc = new System.Windows.Media.DrawingGroup().Open();
                pages.DrawPage(i, dc);
            }
            return pages.PageSizes.Count;
        }
    }

    [Fact]
    public async Task EmptyDocumentIsReportedAsUnreadable() =>
        await Assert.ThrowsAsync<Documents.DocumentReadException>(() => WordLines.With(Make("", rawDocument: $"<w:document {Namespaces}/>"), WordLines.Of));

    private static readonly IEqualityComparer<(double, double)> Near = EqualityComparer<(double, double)>.Create((a, b) => Math.Abs(a.Item1 - b.Item1) < 0.2 && Math.Abs(a.Item2 - b.Item2) < 0.2);
}
