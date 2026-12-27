using FileDock.Office.Text;

namespace FileDock.Office.Tests;

public class TextTests
{
    // MS ゴシックは、全角 1・半角 0.5 で幅が決まっている
    private static readonly CharStyle Style = new() { Latin = "MS Gothic", EastAsian = "MS Gothic", Size = 10 };

    private static List<TextLine> Break(string text, double width, ShapingOptions? options = null, TabStops? tabs = null)
    {
        var glyphs = TextShaper.Shape([new TextInline(text, Style)], options ?? new ShapingOptions());
        var breaker = new LineBreaker(glyphs, tabs ?? TabStops.Default);
        var lines = new List<TextLine>();
        while (!breaker.AtEnd) lines.Add(breaker.Next(0, width));
        return lines;
    }

    private static string[] Texts(string text, double width, ShapingOptions? options = null) =>
        [.. Break(text, width, options).Select(l => string.Concat(l.Glyphs.ToArray().Select(g => char.ConvertFromUtf32(g.CodePoint))))];

    [Fact]
    public void JapaneseBreaksAnywhereButNotBeforePunctuation()
    {
        Assert.Equal(["あいうえお", "かき"], Texts("あいうえおかき", 50));
        Assert.Equal(["あいうえ", "お。か"], Texts("あいうえお。か", 50));
        Assert.Equal(["あいうえ", "（お）"], Texts("あいうえ（お）", 50));
        Assert.Equal(["あいうえお。", "か"], Texts("あいうえお。か", 50, new ShapingOptions { HangingPunctuation = true }));
    }

    [Fact]
    public void SmallKanaDependsOnTheStrictness()
    {
        Assert.Equal(["あいうえお", "ょか"], Texts("あいうえおょか", 50));
        Assert.Equal(["あいうえ", "おょか"], Texts("あいうえおょか", 50, new ShapingOptions { Kinsoku = Kinsoku.Strict }));
    }

    [Fact]
    public void EnglishBreaksAtSpacesAndHyphens()
    {
        Assert.Equal(["aaa bbb ", "ccc"], Texts("aaa bbb ccc", 50));
        Assert.Equal(["aaa bbb-", "ccc"], Texts("aaa bbb-ccc", 45));
        Assert.Equal(["abcdefghij", "klm"], Texts("abcdefghijklm", 50)); // 1 語が長すぎれば、途中で折る
        Assert.Equal(["日本 ", "abcdefgh"], Texts("日本 abcdefgh", 45));
    }

    [Fact]
    public void AlwaysAdvancesEvenWhenNothingFits() => Assert.Equal(3, Break("漢字か", 1).Count);

    [Fact]
    public void TrailingSpacesDoNotCount()
    {
        var line = Break("abc   ", 100)[0];
        Assert.Equal(15, line.Width, 3);
        Assert.Equal(3, line.VisibleEnd);
    }

    [Fact]
    public void TabsAlign()
    {
        var tabs = new TabStops([new TabStop(40), new TabStop(100, TabAlignment.Right), new TabStop(150, TabAlignment.Center), new TabStop(200, TabAlignment.Decimal)], 50);
        double Start(string text, int index)
        {
            var line = Break(text, 1000, null, tabs)[0];
            return line.PositionOf(index);
        }
        Assert.Equal(40, Start("a\tb", 2), 3);
        Assert.Equal(90, Start("a\tb\tcd", 4), 3); // 右端が 100
        Assert.Equal(145, Start("a\tb\tc\tde", 6), 3); // 中心が 150
        Assert.Equal(190, Start("a\tb\tc\td\t12.5", 8), 3); // 小数点が 200
        Assert.Equal(250, Start("a\tb\tc\td\te\tf", 10), 3); // 決めた位置の先は等間隔
    }

    [Fact]
    public void JustifyFillsTheWidth()
    {
        var line = Break("あいう えお", 100)[0];
        line.Justify(80);
        Assert.Equal(80, line.Width, 3);
        Assert.True(line.PositionOf(1) > 10);
        var english = Break("ab cd ef", 100)[0];
        english.Justify(60);
        Assert.Equal(5, english.PositionOf(1), 3); // 英文は、語の間だけを広げる
        Assert.Equal(60, english.Width, 3);
    }

    [Fact]
    public void AutoSpaceAndCompression()
    {
        Assert.Equal(10 + 2.5 + 5, Break("漢a", 100, new ShapingOptions { AutoSpace = true })[0].Width, 3);
        Assert.Equal(35, Break("」「漢字", 100, new ShapingOptions { CompressPunctuation = true })[0].Width, 3);
    }

    [Fact]
    public void MissingFontsAndCharactersFallBack()
    {
        var glyph = TextShaper.Shape([new TextInline("漢", new CharStyle { Latin = "無い書体", EastAsian = "Arial", Size = 10 })], new ShapingOptions())[0];
        Assert.NotEqual(0, glyph.Index);
        Assert.False(FontCatalog.IsInstalled("file:///C:/evil#x"));
        Assert.Equal(FontCatalog.Resolve("MS PGothic", true, false, false).Glyphs, FontCatalog.Resolve("ＭＳ Ｐゴシック", true, false, false).Glyphs);
    }

    [Fact]
    public void RightToLeftTextIsShaped()
    {
        var glyphs = TextShaper.Shape([new TextInline("abc مرحبا", Style)], new ShapingOptions());
        Assert.NotNull(glyphs[^1].Shaped);
        Assert.True(glyphs[^1].Advance > 0);
    }

    [Fact]
    public void WordLineMetricsMatchTheFontTables()
    {
        var gothic = FontCatalog.Resolve("MS Gothic", true, false, false);
        Assert.True(gothic.IsEastAsian);
        Assert.Equal(1, gothic.Ascent + gothic.Descent, 2);
        var arial = FontCatalog.Resolve("Arial", false, false, false);
        Assert.False(arial.IsEastAsian);
        Assert.Equal(1.15, arial.Ascent + arial.Descent + arial.ExternalLeading, 2);
    }
}
