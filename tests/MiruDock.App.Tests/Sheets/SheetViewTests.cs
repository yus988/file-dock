using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MiruDock.App.Views.Sheets;
using MiruDock.Documents.Sheets;

namespace MiruDock.App.Tests.Sheets;

public sealed class SheetViewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "MiruDockTests", Guid.NewGuid().ToString("N"));

    public SheetViewTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
    }

    private string Csv(string text)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>worksheet の中身だけを渡して最小の .xlsx を作る。</summary>
    private string Xlsx(params string[] sheets)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".xlsx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Write(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        var numbers = Enumerable.Range(1, sheets.Length).ToList();
        foreach (var i in numbers) Write($"xl/worksheets/sheet{i}.xml", $"<worksheet xmlns=\"{main}\">{sheets[i - 1]}</worksheet>");
        Write("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"{rel}\"><sheets>{string.Concat(numbers.Select(i => $"<sheet name=\"表{i}\" sheetId=\"{i}\" r:id=\"rId{i}\"/>"))}</sheets></workbook>");
        Write("xl/_rels/workbook.xml.rels", $"<Relationships>{string.Concat(numbers.Select(i => $"<Relationship Id=\"rId{i}\" Type=\"{rel}/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>"))}</Relationships>");
        return path;
    }

    private static string Table(int rows, int columns) => "<sheetData>" + string.Concat(Enumerable.Range(1, rows).Select(r =>
        $"<row r=\"{r}\" ht=\"15\">" + string.Concat(Enumerable.Range(1, columns).Select(_ => $"<c><v>{r}</v></c>")) + "</row>")) + "</sheetData>";

    private static SheetLayout Layout(string path) => SheetLayout.Create(SheetReader.Open(path, default).ReadSheet(0, default), default);

    private static SheetView Shown(string path, double width = 600, double height = 400)
    {
        var workbook = SheetReader.Open(path, default);
        var view = new SheetView { Width = width, Height = height };
        view.Show(workbook, SheetLayout.Create(workbook.ReadSheet(0, default), default));
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        return view;
    }

    // ---- 配置の計算 ----

    [Fact]
    public void AxisConvertsBetweenIndexAndPosition()
    {
        var axis = new SheetAxis([10, 0, 20], 5, 100);
        Assert.Equal([0, 10, 10, 30, 35, 515], new[] { 0, 1, 2, 3, 4, 100 }.Select(axis.PositionOf));
        Assert.Equal([0, 0, 2, 2, 3, 4, 99, 0], new[] { 0, 9.9, 10, 29.9, 30, 35, 9999, -5 }.Select(axis.IndexAt));
        Assert.True(axis.IsHidden(1));
        Assert.False(axis.IsHidden(50));
    }

    [Fact]
    public void AxisWithHiddenRestEndsAtTheLastVisible()
    {
        var axis = new SheetAxis([10, 20, 0], 0, 1000);
        Assert.Equal(30, axis.PositionOf(1000));
        Assert.Equal(1, axis.IndexAt(500));
    }

    [Theory]
    [InlineData(8.43, 7, 59)]
    [InlineData(9.140625, 7, 64)]
    [InlineData(8.875, 8, 71)]
    [InlineData(0, 7, 0)]
    public void ColumnWidthInPixels(double width, double digit, double expected) => Assert.Equal(expected, SheetLayout.ColumnPixels(width, digit));

    [Fact]
    public void RowHeightsComeFromTheFile()
    {
        var path = Xlsx("<cols><col min=\"1\" max=\"1\" width=\"10\"/></cols><sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c></row><row r=\"2\" ht=\"30\"/><row r=\"3\" hidden=\"1\"/></sheetData>");
        var layout = Layout(path);
        Assert.Equal(layout.Rows.DefaultSize, layout.Rows.SizeOf(0));
        Assert.Equal(40, layout.Rows.SizeOf(1));
        Assert.Equal(0, layout.Rows.SizeOf(2));
    }

    // ---- 選択・コピー ----

    [Fact]
    public void CopyIsTabSeparatedAndQuotesLikeExcel()
    {
        var layout = Layout(Csv("a,\"b\"\"c\"\n\"x\ny\",2\n"));
        Assert.Equal("a\t\"b\"\"c\"\r\n\"x\ny\"\t2", SheetSelection.ToText(layout, new CellRange(0, 0, 1, 1)));
        Assert.Equal("b\"c", SheetSelection.ToText(layout, new CellRange(0, 1, 0, 1)));
        // 行・列・全体の選択は、中身のある所まで
        Assert.Equal("a\r\n\"x\ny\"", SheetSelection.ToText(layout, new CellRange(0, 0, CellAddress.MaxRows - 1, 0)));
        Assert.Equal(SheetSelection.ToText(layout, new CellRange(0, 0, 1, 1)), SheetSelection.ToText(layout, new CellRange(0, 0, CellAddress.MaxRows - 1, CellAddress.MaxColumns - 1)));
        Assert.Equal("", SheetSelection.ToText(layout, new CellRange(50, 50, 50, 50)));
    }

    [Fact]
    public void CopyAndSummarySkipHiddenRows()
    {
        var layout = Layout(Xlsx("<sheetData><row r=\"1\"><c><v>1</v></c></row><row r=\"2\" hidden=\"1\"><c><v>10</v></c></row><row r=\"3\"><c><v>3</v></c></row></sheetData>"));
        Assert.Equal("1\r\n3", SheetSelection.ToText(layout, new CellRange(0, 0, 2, 0)));
        Assert.Equal("平均: 2　個数: 2　合計: 4", SheetSelection.Summarize(layout, new CellRange(0, 0, 2, 0)).Describe());
    }

    [Fact]
    public void SummaryCountsTextButAddsOnlyNumbers()
    {
        var layout = Layout(Csv("a,1.5,\"1,000\"\n,,"));
        Assert.Equal("平均: 500.75　個数: 3　合計: 1,001.5", SheetSelection.Summarize(layout, new CellRange(0, 0, 9, 9)).Describe());
        Assert.Equal("個数: 1", SheetSelection.Summarize(layout, new CellRange(0, 0, 0, 0)).Describe());
        Assert.Equal("", SheetSelection.Summarize(layout, new CellRange(5, 5, 6, 6)).Describe());
    }

    [Fact]
    public void SelectionGrowsToWholeMerges()
    {
        CellRange[] merges = [new(0, 0, 1, 1), new(1, 2, 3, 2), new(9, 9, 10, 10)];
        Assert.Equal(new CellRange(0, 0, 3, 2), SheetSelection.ExpandToMerges(merges, new CellRange(1, 1, 1, 2)));
        Assert.Equal(new CellRange(5, 5, 5, 5), SheetSelection.ExpandToMerges(merges, new CellRange(5, 5, 5, 5)));
    }

    // ---- 部品 ----

    [Fact]
    public void KeysCopyAndSelectButLeaveArrowsAndSpace() => RunSta(() =>
    {
        var view = Shown(Csv("1,2\n3,4\n"));
        string? copied = null;
        view.CopyText = text => copied = text;
        Assert.True(view.HandleKey(Key.C, ModifierKeys.Control));
        Assert.Equal("1", copied);
        Assert.True(view.HandleKey(Key.A, ModifierKeys.Control));
        view.HandleKey(Key.C, ModifierKeys.Control);
        Assert.Equal("1\t2\r\n3\t4", copied);
        Assert.Equal("平均: 2.5　個数: 4　合計: 10", view.SummaryText);
        foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down, Key.Space }) Assert.False(view.HandleKey(key, ModifierKeys.None));
    });

    [Fact]
    public void TheBarShowsTheValueAndTheFormula() => RunSta(() =>
    {
        var view = Shown(Xlsx("<sheetData><row r=\"1\"><c r=\"A1\"><f>1/3</f><v>0.33333333333333331</v></c></row></sheetData>"));
        Assert.Equal("0.333333333333333　=1/3", view.ContentText);
        Assert.Equal("", view.SummaryText);
        Assert.False(view.HasTabs);
    });

    [Fact]
    public void HitTestFollowsScrollZoomAndFrozenPanes() => RunSta(() =>
    {
        var view = Shown(Xlsx("<sheetViews><sheetView><pane xSplit=\"1\" ySplit=\"2\" state=\"frozen\"/></sheetView></sheetViews>" + Table(200, 30)));
        var grid = view.Cells;
        Assert.Equal((2, 1), grid.EffectiveFrozen);
        var origin = new Point(grid.ActualWidth - grid.Viewport.Width, grid.ActualHeight - grid.Viewport.Height); // 送れる部分の左上
        Assert.Equal((2, 1), grid.HitTest(origin + new Vector(1, 1)));
        grid.Offset = new Vector(0, 20 * 50);
        Assert.Equal((52, 1), grid.HitTest(origin + new Vector(1, 1)));
        Assert.Equal((1, 0), grid.HitTest(origin - new Vector(2, 2))); // 固定した行・列は動かない
        // 拡大しても、カーソルの下のセルは同じ
        var cursor = origin + new Vector(150, 100);
        var before = grid.HitTest(cursor);
        grid.SetZoom(2, cursor);
        Assert.Equal(before, grid.HitTest(cursor));
        grid.SetZoom(99);
        Assert.Equal(SheetGrid.MaxZoom, grid.Zoom);
    });

    [Fact]
    public void LargeFrozenAreasAreReleasedInSmallPanels() => RunSta(() =>
    {
        var path = Xlsx("<sheetViews><sheetView><pane ySplit=\"17\" state=\"frozen\"/></sheetView></sheetViews>" + Table(100, 3));
        Assert.Equal(0, Shown(path, 600, 400).Cells.EffectiveFrozen.Rows);
        Assert.Equal(17, Shown(path, 600, 900).Cells.EffectiveFrozen.Rows);
    });

    [Fact]
    public void ScrollStopsAtTheEnds() => RunSta(() =>
    {
        var grid = Shown(Xlsx(Table(200, 3))).Cells;
        grid.Offset = new Vector(-10, 1e9);
        Assert.Equal(0, grid.Offset.X);
        Assert.Equal(grid.Extent.Height - grid.Viewport.Height, grid.Offset.Y, 3);
        grid.ScrollIntoView(0, 0);
        Assert.Equal(0, grid.Offset.Y);
    });

    [Fact]
    public void LoadSwitchesSheetsAndClears() => RunSta(() =>
    {
        var view = new SheetView();
        var path = Xlsx(Table(3, 2), Table(5, 1));
        Assert.True(Wait(view.LoadAsync(path, default)).Success);
        Assert.True(view.HasTabs);
        Assert.Contains("表1", view.StateDescription);
        Assert.False(view.MoveSheet(-1));
        Assert.True(view.MoveSheet(1));
        PumpUntil(() => view.InfoText.StartsWith("5 行", StringComparison.Ordinal));
        Assert.Contains("「表2」（2/2） 5 行 × 1 列", view.StateDescription);
        Assert.False(view.MoveSheet(1));
        view.Clear();
        Assert.Equal("表: なし", view.StateDescription);
        Assert.False(view.MoveSheet(1));
    });

    [Fact]
    public void LoadReportsFailureAndCancellation() => RunSta(() =>
    {
        var view = new SheetView();
        var broken = Path.Combine(_dir, "broken.xlsx");
        File.WriteAllText(broken, "x");
        var result = Wait(view.LoadAsync(broken, default));
        Assert.False(result.Success);
        Assert.NotNull(result.Message);
        Assert.True(Wait(view.LoadAsync(Csv("a"), new CancellationToken(true))).Canceled);
        // 後から頼んだ方だけが残る
        var first = view.LoadAsync(Csv("a"), default);
        var second = view.LoadAsync(Csv("b"), default);
        Assert.True(Wait(first).Canceled);
        Assert.True(Wait(second).Success);
        Assert.Equal("b", view.ContentText);
    });

    [Fact]
    public void CapturePaintsTheCells() => RunSta(() =>
    {
        var bitmap = SheetView.Capture(Csv("####,a\n"), 300, 200, selection: new CellRange(0, 1, 0, 1), scale: 1.5);
        Assert.Equal((450, 300), (bitmap.PixelWidth, bitmap.PixelHeight));
        var pixels = new uint[450 * 300];
        bitmap.CopyPixels(pixels, 450 * 4, 0);
        Assert.Contains(0xFFFFFFFFu, pixels); // 紙
        Assert.Contains(pixels, p => (p & 0xFF) < 0x40 && p >> 24 == 0xFF); // 文字
    });

    private static T Wait<T>(Task<T> task)
    {
        PumpUntil(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> done)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < limit, "時間切れ");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException("STA のテストが失敗: " + failure);
    }
}
