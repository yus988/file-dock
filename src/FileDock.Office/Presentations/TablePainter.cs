using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings;
using FileDock.Office.Drawings.Texts;

namespace FileDock.Office.Presentations;

/// <summary>スライドの表。行の高さは、書いてある高さと、文字を組んだ高さの大きい方。</summary>
internal sealed class TablePainter(DrawingContext dc, SlideContext context, DrawingScope scope)
{
    private const int MaxCells = 20_000;

    private sealed record Cell(XElement Element, int Row, int Column, int RowSpan, int ColumnSpan, IReadOnlyList<XElement> Parts, TextBody Text, Thickness Margin);

    public void Paint(XElement table, Rect bounds)
    {
        var properties = table.Child("tblPr");
        var style = properties?.Child("tableStyle") ?? context.Pages.TableStyles[properties?.Child("tableStyleId")?.Value];
        var widths = table.Child("tblGrid").Children("gridCol").Take(500).Select(c => Math.Clamp(Units.Emu(c.Attr("w")), 0, 100_000)).ToArray();
        var rows = table.Children("tr").Take(2000).ToList();
        if (widths.Length == 0 || rows.Count == 0) return;
        var cells = ReadCells(rows, widths.Length, properties, style);

        var heights = rows.Select(r => Math.Clamp(Units.Emu(r.Attr("h")), 0, 100_000)).ToArray();
        foreach (var cell in cells.OrderBy(c => c.RowSpan))
        {
            context.Pages.Cancellation.ThrowIfCancellationRequested();
            if (cell.Text.IsEmpty && cell.RowSpan > 1) continue;
            var width = widths.Skip(cell.Column).Take(cell.ColumnSpan).Sum() - cell.Margin.Left - cell.Margin.Right;
            var needed = (cell.Text.Direction == 0 ? cell.Text.MeasureHeight(Math.Max(1, width)) : 0) + cell.Margin.Top + cell.Margin.Bottom;
            var last = Math.Min(heights.Length, cell.Row + cell.RowSpan) - 1;
            var shortage = needed - heights[cell.Row..(last + 1)].Sum();
            if (shortage > 0) heights[last] += shortage;
        }

        double[] x = Positions(bounds.X, widths), y = Positions(bounds.Y, heights);
        Rect Area(Cell c) => new(x[c.Column], y[c.Row], x[Math.Min(widths.Length, c.Column + c.ColumnSpan)] - x[c.Column], y[Math.Min(heights.Length, c.Row + c.RowSpan)] - y[c.Row]);

        var all = new Rect(bounds.X, bounds.Y, x[^1] - x[0], y[^1] - y[0]);
        if (style?.Child("tblBg") is { } background && FillOf(background, all) is { } backgroundBrush) dc.DrawRectangle(backgroundBrush, null, all);
        foreach (var cell in cells)
        {
            var area = Area(cell);
            var own = FillReader.Find(cell.Element.Child("tcPr"));
            var brush = own is not null ? FillReader.Create(own, scope, area) : cell.Parts.Select(p => p.Child("tcStyle")).Where(p => p is not null && (p.Child("fill") ?? p.Child("fillRef")) is not null).Select(p => FillOf(p!, area)).FirstOrDefault();
            if (brush is not null) dc.DrawRectangle(brush, null, area);
        }
        PaintBorders(cells, x, y, rows.Count, widths.Length);
        foreach (var cell in cells)
        {
            var area = Area(cell);
            foreach (var (name, from, to) in new[] { ("lnTlToBr", area.TopLeft, area.BottomRight), ("lnBlToTr", area.BottomLeft, area.TopRight) })
                if (LineReader.Create([cell.Element.Child("tcPr")?.Child(name)], scope, area) is { } diagonal) dc.DrawLine(diagonal.Pen, from, to);
            cell.Text.Draw(dc, area, cell.Margin, cell.Element.Child("tcPr").Attr("anchor") ?? "t");
        }
    }

    private static double[] Positions(double start, double[] sizes)
    {
        var result = new double[sizes.Length + 1];
        result[0] = start;
        for (var i = 0; i < sizes.Length; i++) result[i + 1] = result[i] + sizes[i];
        return result;
    }

    private Brush? FillOf(XElement style, Rect area)
    {
        if (style.Child("fill") is { } fill) return FillReader.Create(FillReader.Find(fill), scope, area);
        var reference = style.Child("fillRef");
        return FillReader.Create(scope.Theme.Fill(Units.Int(reference.Attr("idx"))), scope, area, scope.Color(reference));
    }

    private List<Cell> ReadCells(List<XElement> rows, int columns, XElement? properties, XElement? style)
    {
        var cells = new List<Cell>();
        for (var r = 0; r < rows.Count; r++)
        {
            var c = 0;
            foreach (var element in rows[r].Children("tc"))
            {
                if (c >= columns || cells.Count >= MaxCells) break;
                // 結合された側のセルは、書いてあるが出さない
                if (!XmlNames.IsTrue(element.Attr("hMerge")) && !XmlNames.IsTrue(element.Attr("vMerge")))
                {
                    var parts = Parts(style, properties, r, c, rows.Count, columns);
                    var cell = element.Child("tcPr");
                    var margin = new Thickness(Units.Emu(cell.Attr("marL"), 9.6), Units.Emu(cell.Attr("marT"), 4.8), Units.Emu(cell.Attr("marR"), 9.6), Units.Emu(cell.Attr("marB"), 4.8));
                    cells.Add(new Cell(element, r, c, Math.Clamp(Units.Int(element.Attr("rowSpan"), 1), 1, rows.Count - r), Math.Clamp(Units.Int(element.Attr("gridSpan"), 1), 1, columns - c), parts, Text(element, parts), margin));
                }
                c++;
            }
        }
        return cells;
    }

    private TextBody Text(XElement cell, IReadOnlyList<XElement> parts)
    {
        var text = cell.Child("txBody");
        var lists = new List<XElement>();
        if (text?.Child("lstStyle") is { } own) lists.Add(own);
        var count = lists.Count;
        // スタイルの文字の書式（太字・色）を、段落の書式と同じ形にする。先に書いてあるもの（見出しなど）が優先
        var run = new XElement("defRPr");
        foreach (var part in parts)
        {
            if (part.Child("tcTxStyle") is not { } style) continue;
            foreach (var name in new[] { "b", "i" })
                if (style.Attr(name) is "on" or "off" && run.Attribute(name) is null) run.SetAttributeValue(name, style.Attr(name) == "on" ? "1" : "0");
            if (run.Element("solidFill") is null && style.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("Clr", StringComparison.Ordinal)) is { } color) run.Add(new XElement("solidFill", new XElement(color)));
        }
        lists.Add(new XElement("lstStyle", Enumerable.Range(1, 9).Select(level => new XElement($"lvl{level}pPr", new XElement(run)))));
        if (context.Master?.Child("txStyles")?.Child("otherStyle") is { } other) lists.Add(other);
        if (context.Pages.DefaultTextStyle is { } defaults) lists.Add(defaults);
        var body = new List<XElement>();
        if (cell.Child("tcPr").Attr("vert") is { } vertical) body.Add(new XElement("bodyPr", new XAttribute("vert", vertical)));
        if (text?.Child("bodyPr") is { } bodyProperties) body.Add(bodyProperties);
        return new TextBody(text, new TextStyles(lists, body, null, count), scope, context.FieldText, context.Pages.Kinsoku);
    }

    /// <summary>セルに当たるスタイルの部分（優先の順）。</summary>
    private static List<XElement> Parts(XElement? style, XElement? properties, int row, int column, int rows, int columns)
    {
        var result = new List<XElement>();
        if (style is null) return result;
        bool On(string name) => XmlNames.IsTrue(properties.Attr(name));
        bool firstRow = On("firstRow") && row == 0, lastRow = On("lastRow") && row == rows - 1 && rows > 1, firstCol = On("firstCol") && column == 0, lastCol = On("lastCol") && column == columns - 1 && columns > 1;
        void Add(bool condition, string name)
        {
            if (condition && style.Child(name) is { } part) result.Add(part);
        }
        Add(firstRow && firstCol, "nwCell");
        Add(firstRow && lastCol, "neCell");
        Add(lastRow && firstCol, "swCell");
        Add(lastRow && lastCol, "seCell");
        Add(firstRow, "firstRow");
        Add(lastRow, "lastRow");
        Add(firstCol, "firstCol");
        Add(lastCol, "lastCol");
        if (!firstRow && !lastRow && On("bandRow")) Add(true, (row - (On("firstRow") ? 1 : 0)) % 2 == 0 ? "band1H" : "band2H");
        if (!firstCol && !lastCol && On("bandCol")) Add(true, (column - (On("firstCol") ? 1 : 0)) % 2 == 0 ? "band1V" : "band2V");
        Add(true, "wholeTbl");
        return result;
    }

    // ---- 罫線 ----

    private void PaintBorders(List<Cell> cells, double[] x, double[] y, int rows, int columns)
    {
        // 隣り合うセルの境目は 1 本。セルに直接書いた線（左右・上下のどちらのセルでも）が、スタイルの線より優先
        var horizontal = new Dictionary<(int Row, int Column), (Pen? Pen, bool Direct)>();
        var vertical = new Dictionary<(int Row, int Column), (Pen? Pen, bool Direct)>();
        foreach (var cell in cells)
        {
            int bottom = cell.Row + cell.RowSpan, right = cell.Column + cell.ColumnSpan;
            for (var c = cell.Column; c < right; c++)
            {
                Set(horizontal, (cell.Row, c), Border(cell, "lnT", "top", cell.Row == 0));
                Set(horizontal, (bottom, c), Border(cell, "lnB", "bottom", bottom >= rows));
            }
            for (var r = cell.Row; r < bottom; r++)
            {
                Set(vertical, (r, cell.Column), Border(cell, "lnL", "left", cell.Column == 0));
                Set(vertical, (r, right), Border(cell, "lnR", "right", right >= columns));
            }
        }
        foreach (var ((row, column), (pen, _)) in horizontal.OrderBy(h => h.Key))
            if (pen is not null) dc.DrawLine(pen, new Point(x[column], y[row]), new Point(x[column + 1], y[row]));
        foreach (var ((row, column), (pen, _)) in vertical.OrderBy(v => v.Key))
            if (pen is not null) dc.DrawLine(pen, new Point(x[column], y[row]), new Point(x[column], y[row + 1]));

        static void Set(Dictionary<(int, int), (Pen? Pen, bool Direct)> borders, (int, int) key, (Pen? Pen, bool Direct)? value)
        {
            if (value is not { } border) return;
            if (borders.TryGetValue(key, out var before) && (before.Direct && !border.Direct || before.Direct == border.Direct && before.Pen is not null && border.Pen is null)) return;
            borders[key] = border;
        }
    }

    private (Pen? Pen, bool Direct)? Border(Cell cell, string direct, string edge, bool outer)
    {
        var area = new Rect(0, 0, 100, 100);
        if (cell.Element.Child("tcPr")?.Child(direct) is { } own && FillReader.Find(own) is not null) return (LineReader.Create([own], scope, area)?.Pen, true);
        foreach (var part in cell.Parts)
        {
            // 表全体の線は、外側と内側で別に書いてある。見出し行などの線は、その部分の外側の線
            var isHorizontal = edge is "top" or "bottom";
            var inside = part.Name.LocalName switch
            {
                "firstRow" or "lastRow" or "band1H" or "band2H" => !isHorizontal,
                "firstCol" or "lastCol" or "band1V" or "band2V" => isHorizontal,
                "wholeTbl" => true,
                _ => false,
            };
            var name = outer || !inside ? edge : isHorizontal ? "insideH" : "insideV";
            if (part.Child("tcStyle")?.Child("tcBdr")?.Child(name) is not { } border) continue;
            var reference = border.Child("lnRef");
            return (LineReader.Create([border.Child("ln"), scope.Theme.Line(Units.Int(reference.Attr("idx")))], scope, area, scope.Color(reference))?.Pen, false);
        }
        return null;
    }
}
