using System.Globalization;
using MiruDock.Core.Text;

namespace MiruDock.Core.Tests;

public class TitleAbbreviatorTests
{
    [Theory]
    [InlineData("abc", 3)]
    [InlineData("日本語", 6)]
    [InlineData("ｱｲｳ", 3)] // 半角カナ
    [InlineData("ＡＢ", 4)] // 全角英字
    [InlineData("a😀b", 4)]
    [InlineData("", 0)]
    public void MeasureUnits(string text, int expected)
        => Assert.Equal(expected, TitleAbbreviator.MeasureUnits(text));

    [Fact]
    public void ShortTextUnchanged()
        => Assert.Equal("short", TitleAbbreviator.Abbreviate("short", 24));

    [Fact]
    public void ExactFitUnchanged()
    {
        var text = new string('a', 24);
        Assert.Equal(text, TitleAbbreviator.Abbreviate(text, 24));
        Assert.Equal("日本語日本語", TitleAbbreviator.Abbreviate("日本語日本語", 12));
    }

    [Fact]
    public void AsciiMiddleEllipsis()
    {
        var result = TitleAbbreviator.Abbreviate("abcdefghijklmnopqrstuvwxyz", 11);
        Assert.Equal("abcdef…wxyz", result);
        Assert.Equal(11, TitleAbbreviator.MeasureUnits(result));
    }

    [Fact]
    public void SmallMaxKeepsHeadOnly()
    {
        Assert.Equal("abcdefg…", TitleAbbreviator.Abbreviate("abcdefghijklmnopqrstuvwxyz", 8));
        // 全角 3 文字（6）+ "…"（1）。4 文字目の全角は 8 に収まらない
        Assert.Equal("プロジ…", TitleAbbreviator.Abbreviate("プロジェクト資料", 8));
        Assert.Equal("abcdefghi…", TitleAbbreviator.Abbreviate("abcdefghijklmnopqrstuvwxyz", TitleAbbreviator.HeadOnlyMaxUnits));
        Assert.Equal("abc…", TitleAbbreviator.Abbreviate("abcdefghij", 4));
    }

    [Fact]
    public void FullWidthCountsTwo()
    {
        var result = TitleAbbreviator.Abbreviate("とても長いフォルダの名前_v2", 16);
        Assert.True(TitleAbbreviator.MeasureUnits(result) <= 16);
        Assert.StartsWith("とても長", result);
        Assert.EndsWith("_v2", result);
        Assert.Contains("…", result);
    }

    [Fact]
    public void NeverSplitsSurrogatePairsOrEmoji()
    {
        var text = string.Concat(Enumerable.Repeat("😀", 20)) + "👨‍👩‍👧" + string.Concat(Enumerable.Repeat("🎉", 20));
        foreach (var max in Enumerable.Range(1, 40))
        {
            var result = TitleAbbreviator.Abbreviate(text, max);
            Assert.True(TitleAbbreviator.MeasureUnits(result) <= Math.Max(4, max), $"max={max}: {result}");
            // 孤立サロゲートが無いこと
            for (var i = 0; i < result.Length; i++)
            {
                if (char.IsHighSurrogate(result[i])) Assert.True(i + 1 < result.Length && char.IsLowSurrogate(result[i + 1]), $"max={max}");
                if (char.IsLowSurrogate(result[i])) Assert.True(i > 0 && char.IsHighSurrogate(result[i - 1]), $"max={max}");
            }
            // 書記素としても元のどれかと一致する（ZWJ 連結を壊さない）
            var original = Elements(text).ToHashSet();
            Assert.All(Elements(result).Where(e => e != "…"), e => Assert.Contains(e, original));
        }
    }

    [Fact]
    public void VerySmallMaxIsTreatedAsFour()
    {
        var result = TitleAbbreviator.Abbreviate("abcdefghij", 1);
        Assert.Equal(4, TitleAbbreviator.MeasureUnits(result));
        Assert.Contains("…", result);
        Assert.Equal(TitleAbbreviator.Abbreviate("abcdefghij", 4), result);
    }

    private static IEnumerable<string> Elements(string s)
    {
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) yield return e.GetTextElement();
    }
}

public class TabTitleBuilderTests
{
    [Fact]
    public void UniqueNamesStayPlain()
        => Assert.Equal(["foo", "bar", "C:"], TabTitleBuilder.Build([@"C:\a\foo", @"C:\b\bar", @"C:\"], 24));

    [Fact]
    public void DuplicatesGetParent()
    {
        var result = TabTitleBuilder.Build([@"C:\proj1\src", @"C:\proj2\src", @"C:\other"], 40);
        Assert.Equal(["src - proj1", "src - proj2", "other"], result);
    }

    [Fact]
    public void NestedDuplicatesGoFurtherUp()
    {
        var result = TabTitleBuilder.Build([@"C:\x\app\src", @"C:\y\app\src"], 40);
        Assert.Equal([@"src - x\app", @"src - y\app"], result);
    }

    [Fact]
    public void SamePathTwiceKeepsSameName()
        => Assert.Equal(["src", "SRC"], TabTitleBuilder.Build([@"C:\a\src", @"C:\A\SRC\"], 24));

    [Fact]
    public void ShortLimitAppliesToDisambiguatedNames()
    {
        var result = TabTitleBuilder.Build([@"C:\proj1\src", @"C:\proj2\src"], 8);
        Assert.Equal(["src - p…", "src - p…"], result);
        Assert.All(result, r => Assert.True(TitleAbbreviator.MeasureUnits(r) <= 8));
    }

    [Fact]
    public void AbbreviationApplied()
    {
        var result = TabTitleBuilder.Build([@"C:\とても長いフォルダの名前がここに続きます_v2"], 24);
        Assert.Single(result);
        Assert.True(TitleAbbreviator.MeasureUnits(result[0]) <= 24);
        Assert.Contains("…", result[0]);
        Assert.EndsWith("_v2", result[0]);
    }

    [Fact]
    public void PreservesOrderAndCount()
        => Assert.Equal(3, TabTitleBuilder.Build([@"C:\a", @"D:\a", @"C:\b"], 24).Count);
}

public class NaturalStringComparerTests
{
    [Fact]
    public void NumbersCompareNumerically()
    {
        var c = NaturalStringComparer.Instance;
        Assert.True(c.Compare("file2", "file10") < 0);
        Assert.True(c.Compare("file10", "file2") > 0);
        Assert.Equal(0, c.Compare("abc", "ABC"));
        Assert.True(c.Compare(null, "a") < 0);
        Assert.True(c.Compare("a", null) > 0);
        Assert.Equal(0, c.Compare(null, null));
    }

    [Fact]
    public void Sorts()
    {
        var sorted = new[] { "file10.txt", "file1.txt", "file2.txt" }.OrderBy(s => s, NaturalStringComparer.Instance);
        Assert.Equal(["file1.txt", "file2.txt", "file10.txt"], sorted);
    }
}

public class SizeFormatterTests
{
    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(1, "1 KB")]
    [InlineData(1024, "1 KB")]
    [InlineData(1025, "2 KB")]
    [InlineData(1536000, "1,500 KB")]
    [InlineData(1073741824, "1,048,576 KB")]
    public void Kilobytes(long bytes, string expected)
        => Assert.Equal(expected, SizeFormatter.FormatKilobytes(bytes));

    [Theory]
    [InlineData(0, "0 バイト")]
    [InlineData(812, "812 バイト")]
    [InlineData(1023, "1023 バイト")]
    [InlineData(1024, "1 KB")]
    [InlineData(1434, "1.4 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(24641536, "23.5 MB")]
    [InlineData(1095216661, "1.02 GB")]
    [InlineData(1048575, "0.99 MB")]
    [InlineData(1048576, "1 MB")]
    public void Short(long bytes, string expected)
        => Assert.Equal(expected, SizeFormatter.FormatShort(bytes));

    private const long Gb = 1024L * 1024 * 1024;
    private const long Tb = Gb * 1024;

    [Theory]
    [InlineData(15_990_000_000_000, 16_000_000_000_000, "14.5/14.6 TB")] // 16 TB の HDD
    [InlineData(10_000_000_000, 16_000_000_000_000, "0.01/14.6 TB")] // ほとんど空の 16 TB の HDD
    [InlineData(1_066_000_000_000, 8_001_000_000_000, "0.97/7.3 TB")]
    [InlineData(143 * Gb, 931 * Gb, "143/931 GB")]
    [InlineData(143 * Gb, 1_863 * Gb, "0.14/1.8 TB")] // 1 TB 以上は TB
    [InlineData(5 * Gb / 2, 59 * Gb, "2.5/59 GB")]
    [InlineData(Gb / 2, 7 * Gb, "0.50/7.0 GB")]
    [InlineData(0, 2 * Tb, "0/2.0 TB")]
    [InlineData(300L * 1024 * 1024, 900L * 1024 * 1024, "300/900 MB")]
    [InlineData(-1, -1, "0/0 MB")]
    public void UsedOfTotal(long used, long total, string expected)
        => Assert.Equal(expected, SizeFormatter.FormatUsedOfTotal(used, total));
}

public class DriveLabelTests
{
    [Theory]
    [InlineData(@"C:\", "ローカル ディスク (C:)", "C: ローカル ディスク")]
    [InlineData(@"B:\", "HDD_16TB (B:)", "B: HDD_16TB")]
    [InlineData(@"y:\", @"backup (\\nas) (Y:)", "Y: backup")]
    [InlineData(@"Z:\", @"share (\\server\path) (Z:)", "Z: share")]
    [InlineData(@"D:\", "Data (old) (D:)", "D: Data (old)")]
    [InlineData(@"E:\", null, "E:")]
    [InlineData(@"E:\", "(E:)", "E:")]
    [InlineData(@"\\server\share", "share", "share")]
    public void Build(string root, string? shellName, string expected)
        => Assert.Equal(expected, DriveLabel.Build(root, shellName));
}
