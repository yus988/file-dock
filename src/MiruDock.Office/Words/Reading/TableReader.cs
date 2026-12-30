using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Words.Formats;

namespace MiruDock.Office.Words.Reading;

/// <summary>表を読む部分。スタイルの条件付きの書式（見出し行・縞）は、セルの位置が分かるここで決める。</summary>
internal sealed partial class BodyReader
{
    private const int MaxColumns = 200;
    private const int MaxRows = 100_000;

    private TableBlock? ReadTable(XElement tbl, BlockContext context, int depth)
    {
        var properties = tbl.Child("tblPr");
        var style = _styles.TableStyle(properties.Val("tblStyle"));
        var format = TableFormat.Over(style.Table, TableFormat.Read(properties, document.Colors));
        var look = TableLook.Read(properties?.Child("tblLook"));
        var rows = Unwrap(tbl, "tr", depth).Where(r => r.Child("trPr")?.Child("del") is null && r.Child("trPr").Flag("hidden") != true).Take(MaxRows).ToList();

        // 列の位置を先に決める（最後の列かどうかで書式が変わるため）
        var places = new List<List<(XElement Cell, int Column, int Span)>>(rows.Count);
        var columns = 0;
        foreach (var row in rows)
        {
            var column = Math.Clamp(row.Child("trPr")?.Child("gridBefore").Int("val") ?? 0, 0, MaxColumns - 1);
            var cells = new List<(XElement, int, int)>();
            foreach (var cell in Unwrap(row, "tc", depth))
            {
                if (column >= MaxColumns) break;
                var span = Math.Clamp(cell.Child("tcPr")?.Child("gridSpan").Int("val") ?? 1, 1, MaxColumns - column);
                cells.Add((cell, column, span));
                column += span;
            }
            columns = Math.Max(columns, column);
            places.Add(cells);
        }
        if (columns == 0) return null;

        var result = new List<TableRow>(rows.Count);
        for (var r = 0; r < rows.Count; r++)
        {
            var rowProperties = rows[r].Child("trPr");
            var height = rowProperties?.Child("trHeight");
            var last = places[r].Count - 1;
            result.Add(new TableRow
            {
                Cells = [.. places[r].Select((place, i) => ReadCell(place.Cell, new CellPlace(r, rows.Count, place.Column, place.Span, i == last), style, format, look, context, depth))],
                Height = height is not null && height.W("hRule") != "auto" ? height.Length("val") : null, IsExact = height.W("hRule") == "exact", CannotSplit = rowProperties.Flag("cantSplit") == true,
                IsHeader = rowProperties.Flag("tblHeader") == true, Alignment = rowProperties.Val("jc"), Borders = Borders.Read(rows[r].Child("tblPrEx")?.Child("tblBorders"), document.Colors),
            });
        }
        var grid = new double[columns];
        foreach (var (column, i) in tbl.Child("tblGrid").Children("gridCol").Take(columns).Select((c, i) => (c, i))) grid[i] = Math.Max(0, column.Length("w") ?? 0);
        return new TableBlock { Format = format, Grid = grid, Rows = result };
    }

    /// <summary>name の要素を、間に挟まった構造化タグなどを外して並べる。</summary>
    private static IEnumerable<XElement> Unwrap(XElement container, string name, int depth)
    {
        if (depth > MaxDepth) yield break;
        foreach (var item in container.Elements())
        {
            if (item.Name.LocalName == name) yield return item;
            else if (item.Name.LocalName is "sdt" or "sdtContent" or "customXml" or "ins" or "moveTo")
                foreach (var inner in Unwrap(item, name, depth + 1)) yield return inner;
        }
    }

    private readonly record struct CellPlace(int Row, int Rows, int Column, int Span, bool IsLast);

    private TableCell ReadCell(XElement tc, CellPlace place, TableStyle style, TableFormat table, TableLook look, BlockContext context, int depth)
    {
        var properties = tc.Child("tcPr");
        var part = Conditional(style, table, look, place);
        var format = CellFormat.Over(part.Cell, CellFormat.Read(properties, document.Colors));
        var shade = format.Shade ?? table.Shade;
        var inner = new BlockContext(ParagraphFormat.Over(context.Paragraph, part.Paragraph), RunFormat.Over(context.Run, part.Run), shade is { A: > 0 } ? WordColors.IsDark(shade) : context.OnDark, context.TableDepth + 1);
        // vMerge は、val が無ければ「上の続き」
        var continues = properties?.Child("vMerge") is { } merge && merge.W("val") != "restart" && place.Row > 0;
        return new TableCell { Format = format with { Shade = shade }, Column = place.Column, Span = place.Span, Continues = continues, Blocks = continues ? [] : ReadBlocks(tc, inner, depth + 1) };
    }

    /// <summary>スタイルの、このセルに当てはまる部分を弱い順に重ねる。</summary>
    private static TablePart Conditional(TableStyle style, TableFormat table, TableLook look, CellPlace place)
    {
        var result = style.Whole;
        if (style.Parts.Count == 0) return result;
        bool top = place.Row == 0, bottom = place.Row == place.Rows - 1, start = place.Column == 0;
        bool first = look.FirstRow && top, last = look.LastRow && bottom && !top, left = look.FirstColumn && start, right = look.LastColumn && place.IsLast;
        if (look.ColumnBands && !left && !right)
        {
            var size = Math.Max(1, table.ColumnBand ?? 1);
            var index = place.Column - (look.FirstColumn ? 1 : 0);
            Apply(index / size % 2 == 0 ? "band1Vert" : "band2Vert", top, bottom, index % size == 0, index % size == size - 1);
        }
        if (look.RowBands && !first && !last)
        {
            var size = Math.Max(1, table.RowBand ?? 1);
            var index = place.Row - (look.FirstRow ? 1 : 0);
            Apply(index / size % 2 == 0 ? "band1Horz" : "band2Horz", index % size == 0, index % size == size - 1, start, place.IsLast);
        }
        if (left) Apply("firstCol", top, bottom, true, true);
        if (right) Apply("lastCol", top, bottom, true, true);
        if (first) Apply("firstRow", true, true, start, place.IsLast);
        if (last) Apply("lastRow", true, true, start, place.IsLast);
        if (first && left) Apply("nwCell", true, true, true, true);
        if (first && right) Apply("neCell", true, true, true, true);
        if (last && left) Apply("swCell", true, true, true, true);
        if (last && right) Apply("seCell", true, true, true, true);
        return result;

        void Apply(string name, bool atTop, bool atBottom, bool atLeft, bool atRight)
        {
            if (!style.Parts.TryGetValue(name, out var part)) return;
            // 部分の中の内側の線は、隣のセルとの境目に使う
            if (part.Cell.Borders is { } b)
                part = part with { Cell = part.Cell with { Borders = new Borders(atTop ? b.Top : b.InsideH, atLeft ? b.Left : b.InsideV, atBottom ? b.Bottom : b.InsideH, atRight ? b.Right : b.InsideV) } };
            result = TablePart.Over(result, part);
        }
    }
}
