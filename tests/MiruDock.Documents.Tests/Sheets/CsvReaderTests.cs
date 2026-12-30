using System.Text;
using MiruDock.Documents.Sheets;

namespace MiruDock.Documents.Tests.Sheets;

public class CsvReaderTests : TempFolderTests
{
    static CsvReaderTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private Sheet Read(byte[] data, string name = "表.csv", SheetLimits? limits = null)
    {
        File.WriteAllBytes(PathOf(name), data);
        var workbook = SheetReader.Open(PathOf(name), limits ?? SheetLimits.Default, CancellationToken.None);
        return workbook.ReadSheet(0, CancellationToken.None);
    }

    private Sheet Read(string text, string name = "表.csv", SheetLimits? limits = null) => Read(Encoding.UTF8.GetBytes(text), name, limits);

    private static string[][] Texts(Sheet sheet) =>
        [.. Enumerable.Range(0, sheet.RowCount).Select(r => Enumerable.Range(0, sheet.ColumnCount).Select(c => sheet.DisplayText(r, c)).ToArray())];

    [Fact]
    public void QuotesNewlinesAndEmptyFields()
    {
        var sheet = Read("a,\"b, c\",\"d\"\"e\"\r\n,\"改\r\n行\",\n\nx\"y,,z");
        Assert.Equal([["a", "b, c", "d\"e"], ["", "改\n行", ""], ["", "", ""], ["x\"y", "", "z"]], Texts(sheet));
        Assert.Equal("表", sheet.Name);
    }

    [Fact]
    public void ATrailingNewlineIsNotARow() => Assert.Equal(2, Read("a\r\nb\r\n").RowCount);

    [Fact]
    public void AnEmptyFileIsAnEmptySheet() => Assert.Equal((0, 0), (Read("").RowCount, Read("").ColumnCount));

    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", true)]
    [InlineData("utf-16BE", true)]
    [InlineData("shift_jis", false)]
    public void DetectsTheEncoding(string encoding, bool bom)
    {
        var target = Encoding.GetEncoding(encoding);
        byte[] data = [.. bom ? target.GetPreamble() : [], .. target.GetBytes("品名,ｶﾅ\r\n表示,ﾀ")];
        Assert.Equal([["品名", "ｶﾅ"], ["表示", "ﾀ"]], Texts(Read(data)));
    }

    [Theory]
    [InlineData("a\tb", "x.tsv")]
    [InlineData("a\tb", "x.csv")]
    [InlineData("a;b", "x.csv")]
    public void ChoosesTheDelimiter(string text, string name) => Assert.Equal([["a", "b"]], Texts(Read(text, name)));

    [Theory]
    [InlineData("12", true)]
    [InlineData("-3.5", true)]
    [InlineData("1.5E-3", true)]
    [InlineData("0", true)]
    [InlineData("0.5", true)]
    [InlineData("0312345678", false)] // 電話番号・コードは先頭の 0 を残した文字
    [InlineData("2026/12/26", false)]
    [InlineData("1.2.3", false)]
    [InlineData("NaN", false)]
    [InlineData("-", false)]
    public void RecognizesNumbers(string text, bool number)
    {
        var sheet = Read(text);
        Assert.True(sheet.TryGetCell(0, 0, out var cell));
        Assert.Equal(number ? CellKind.Number : CellKind.Text, cell.Kind);
        Assert.Equal(text, sheet.DisplayText(0, 0));
    }

    [Theory]
    [InlineData("\"1,234.5\"", 1234.5)]
    [InlineData("\"1,2\"", null)]
    public void GroupedNumbers(string text, double? value)
    {
        Read(text).TryGetCell(0, 0, out var cell);
        Assert.Equal(value, cell.Kind == CellKind.Number ? cell.Number : null);
    }

    [Fact]
    public void ColumnsFitTheContent()
    {
        var widths = Read("a,ああああああああああ," + new string('x', 500)).Columns.Select(c => c.Width!.Value).ToArray();
        Assert.True(widths[0] < widths[1] && widths[1] >= 20 && widths[2] < 100);
    }

    [Fact]
    public void StopsAtTheLimits()
    {
        var text = string.Concat(Enumerable.Range(0, 50).Select(i => $"{i},x\n"));
        var sheet = Read(text, limits: new SheetLimits { MaxRows = 10 });
        Assert.Equal((10, true), (sheet.RowCount, sheet.Truncated));
        sheet = Read(text, limits: new SheetLimits { MaxCells = 21 });
        Assert.Equal((11, true), (sheet.RowCount, sheet.Truncated));
        Assert.False(Read(text, limits: new SheetLimits { MaxRows = 50 }).Truncated);
        Assert.Equal(8, Read(new string('x', 100), limits: new SheetLimits { MaxCellText = 8 }).DisplayText(0, 0).Length);
    }

    [Fact]
    public void CancellationStopsReading()
    {
        File.WriteAllText(PathOf("a.csv"), "a,b");
        Assert.ThrowsAny<OperationCanceledException>(() => SheetReader.Open(PathOf("a.csv"), new CancellationToken(true)));
    }

    [Fact]
    public void UnknownExtensionsAreRefused()
    {
        File.WriteAllText(PathOf("a.ods"), "");
        Assert.Throws<DocumentReadException>(() => SheetReader.Open(PathOf("a.ods"), CancellationToken.None));
    }
}
