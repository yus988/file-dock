using FileDock.Documents.Sheets;

namespace FileDock.Documents.Tests.Sheets;

public class NumberFormatTests
{
    // 2026/12/26 17:05:09
    private const double Sample = 46382 + (17 * 3600 + 5 * 60 + 9) / 86400.0;

    [Theory]
    [InlineData("0", 1234.5, "1235")]
    [InlineData("#,##0", 1234567.891, "1,234,568")]
    [InlineData("#,##0", 0, "0")]
    [InlineData("#,###", 0, "")]
    [InlineData("0.00", -0.005, "-0.01")]
    [InlineData("0.##", 5, "5.")]
    [InlineData("0.0?", 1.5, "1.5 ")]
    [InlineData(".00", 12.345, "12.35")]
    [InlineData("0,000", 5, "0,005")]
    [InlineData("#,##0,", 1234567, "1,235")]
    [InlineData("0.0,,\"百万\"", 12345678, "12.3百万")]
    [InlineData("0%", 0.125, "13%")]
    [InlineData("0.0%", 0.1234, "12.3%")]
    [InlineData("0.00E+00", 1234567.891, "1.23E+06")]
    [InlineData("0.00E+00", 9.999e-5, "1.00E-04")]
    [InlineData("##0.0E+0", 12345, "12.3E+3")]
    [InlineData("0.00E+00", 0, "0.00E+00")]
    [InlineData("000-0000", 1234567, "123-4567")]
    [InlineData("000-0000", 5, "000-0005")]
    [InlineData("\"¥\"#,##0", -1200, "-¥1,200")]
    [InlineData("\\¥#,##0", 1200, "¥1,200")]
    [InlineData("\\\\#,##0", 1200, "¥1,200")]
    [InlineData("[$€-407]#,##0", 1200, "€1,200")]
    [InlineData("[$¥-411]#,##0", 1200, "¥1,200")]
    [InlineData("# ?/?", 1.75, "1 3/4")]
    [InlineData("# ??/??", 3.14159, "3 14/99")]
    [InlineData("?/?", 1.5, "3/2")]
    [InlineData("# ?/8", 2.25, "2 2/8")]
    [InlineData("# ?/?", 5, "5    ")]
    [InlineData("General\"円\"", 12.5, "12.5円")]
    [InlineData("0;;", -5, "")]
    [InlineData(";;;", 5, "")]
    [InlineData("0\"個\"", 3, "3個")]
    [InlineData("h:mm;@", 0.5, "12:00")]
    public void Numbers(string code, double value, string expected) => Assert.Equal(expected, Format(code, value));

    [Theory]
    [InlineData(1200, "1,200", false)]
    [InlineData(-1200, "-1,200", true)]
    public void NegativeSectionWithColor(double value, string expected, bool red)
    {
        var cell = NumberFormat.Parse("#,##0;[赤]-#,##0").Format(value);
        Assert.Equal(expected, cell.Text);
        Assert.Equal(red ? new SheetColor(255, 0, 0) : null, cell.Color);
    }

    [Theory]
    [InlineData(150, "多い")]
    [InlineData(50, "50")]
    [InlineData(-50, "-50")]
    public void Conditions(double value, string expected) => Assert.Equal(expected, Format("[>=100]\"多い\";0", value));

    [Fact]
    public void AccountingFormatKeepsTheFillPosition()
    {
        var cell = NumberFormat.BuiltIn(42).Format(1234);
        Assert.Equal(" ¥1,234 ", cell.Text);
        Assert.Equal(2, cell.FillIndex);
        Assert.Equal(' ', cell.FillChar);
        Assert.Equal(" ¥- ", NumberFormat.BuiltIn(42).Format(0).Text);
    }

    [Theory]
    [InlineData("yyyy/m/d", "2026/12/26")]
    [InlineData("yy-mm-dd", "26-12-26")]
    [InlineData("yyyy\"年\"m\"月\"d\"日\"", "2026年12月26日")]
    [InlineData("yyyy年m月d日(aaa)", "2026年12月26日(土)")]
    [InlineData("aaaa", "土曜日")]
    [InlineData("[$-411]ggge\"年\"m\"月\"d\"日\";@", "令和8年12月26日")]
    [InlineData("[$-ja-JP]ge.m.d", "R8.12.26")]
    [InlineData("gge", "令8")]
    [InlineData("d-mmm-yy", "26-Dec-26")]
    [InlineData("dddd, mmmm d", "Saturday, December 26")]
    [InlineData("h:mm", "17:05")]
    [InlineData("h:mm:ss AM/PM", "5:05:09 PM")]
    [InlineData("[$-411]AM/PM h:mm", "午後 5:05")]
    [InlineData("mm:ss.0", "05:09.0")]
    [InlineData("h\"時\"mm\"分\"", "17時05分")]
    [InlineData("yyyy/m/d h:mm", "2026/12/26 17:05")]
    [InlineData("[$-F800]dddd, mmmm dd, yyyy", "2026年12月26日")]
    [InlineData("[$-F400]h:mm:ss AM/PM", "17:05:09")]
    public void Dates(string code, string expected) => Assert.Equal(expected, Format(code, Sample));

    [Theory]
    [InlineData(1, "1900/1/1")]
    [InlineData(59, "1900/2/28")]
    [InlineData(60, "1900/2/29")] // Excel にだけある日
    [InlineData(61, "1900/3/1")]
    [InlineData(0, "1900/1/0")]
    public void The1900Calendar(double serial, string expected) => Assert.Equal(expected, Format("yyyy/m/d", serial));

    [Fact]
    public void The1904Calendar() => Assert.Equal("2026/12/26", NumberFormat.Parse("yyyy/m/d").Format(46382 - 1462, date1904: true).Text);

    [Theory]
    [InlineData(32515, "昭和64年1月7日")]
    [InlineData(32516, "平成1年1月8日")]
    [InlineData(43585, "平成31年4月30日")]
    [InlineData(43586, "令和1年5月1日")]
    public void EraBoundaries(double serial, string expected) => Assert.Equal(expected, Format("ggge\"年\"m\"月\"d\"日\"", serial));

    [Fact]
    public void TheFirstYearCanBeGannen() => Assert.Equal("令和元年5月", Format("[$-ja-JP-x-gannen]ggge\"年\"m\"月\";@", 43586));

    [Theory]
    [InlineData("[h]:mm", 1.5, "36:00")]
    [InlineData("[mm]:ss", 1.0 / 24, "60:00")]
    [InlineData("[h]:mm", 2.9999999999, "72:00")] // 計算の誤差で 1 分前にならない
    public void Elapsed(string code, double value, string expected) => Assert.Equal(expected, Format(code, value));

    [Theory]
    [InlineData(-1)]
    [InlineData(3e6)]
    public void DatesOutOfRangeFillTheCell(double value)
    {
        var cell = NumberFormat.Parse("yyyy/m/d").Format(value);
        Assert.Equal((0, '#'), (cell.FillIndex, cell.FillChar));
    }

    [Theory]
    [InlineData(0.1 + 0.2, 11, "0.3")]
    [InlineData(1.0 / 3, 11, "0.333333333")]
    [InlineData(1234567.891, 11, "1234567.891")]
    [InlineData(123456789012, 11, "1.23457E+11")]
    [InlineData(0.0000123456, 11, "1.23456E-05")]
    [InlineData(-1.5, 11, "-1.5")]
    [InlineData(1234.5678, 6, "1234.6")]
    [InlineData(12345678, 5, "1E+07")]
    [InlineData(12345678, 3, null)]
    public void GeneralFitsTheLength(double value, int length, string? expected) => Assert.Equal(expected, NumberFormat.FormatGeneral(value, length));

    [Theory]
    [InlineData("@\"様\"", "山田", "山田様")]
    [InlineData("0;-0;0;\"[\"@\"]\"", "x", "[x]")]
    [InlineData("#,##0", "x", "x")]
    [InlineData(";;;", "x", "")]
    public void Texts(string code, string value, string expected) => Assert.Equal(expected, NumberFormat.Parse(code).FormatText(value).Text);

    [Theory]
    [InlineData("[")]
    [InlineData("\"")]
    [InlineData("\\")]
    [InlineData("_")]
    [InlineData("*")]
    [InlineData("[$")]
    [InlineData("[$]")]
    [InlineData("[>x]0")]
    [InlineData("//??/")]
    [InlineData("E+E+0")]
    [InlineData("0E+")]
    [InlineData(";;;;;;")]
    [InlineData("[色99]0")]
    [InlineData("0/")]
    [InlineData("...0..0")]
    [InlineData("# ?/00000000000")]
    public void BrokenCodesDoNotThrow(string code)
    {
        var format = NumberFormat.Parse(code);
        foreach (var value in new[] { 0, 1.5, -1.5, 1e300, -1e-300, double.NaN, double.MaxValue }) _ = format.Format(value);
        _ = format.FormatText("a");
    }

    private static string Format(string code, double value) => NumberFormat.Parse(code).Format(value).Text;
}
