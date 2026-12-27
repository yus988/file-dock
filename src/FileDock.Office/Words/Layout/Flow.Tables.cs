using System.Windows;
using FileDock.Office.Words.Figures;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>表を置く部分。</summary>
internal sealed partial class Flow
{
    private TableLayout Layout(TableBlock table)
    {
        if (table.Layout is { } known && Math.Abs(known.Available - Width) < 0.01 && (!table.HasFields || Equals(known.Fields, Fields))) return known;
        // 縦書きの本文でも、表の中は横書き
        var cells = IsVertical ? new Flow(document, new Frame()) { Geometry = Geometry, CharacterSpace = CharacterSpace, Fields = Fields } : this;
        return table.Layout = new TableLayout(document, table, Width, Fields, p => TableColumns.Extent(cells.Shape(p).Glyphs));
    }

    /// <summary>表の左端（段の左端から）。</summary>
    private double TableOffset(TableBlock table, TableLayout layout)
    {
        var edge = layout.Vertical(0, 0)?.Width ?? 0;
        var first = table.Rows[0].Cells.FirstOrDefault();
        // Word 2010 までの決まりでは、線ではなく文字が段の端に揃う
        var isOld = document.CompatibilityMode < 15 && first is not null;
        switch (table.Format.Alignment ?? table.Rows[0].Alignment)
        {
            case "center": return (Width - layout.Width) / 2 - edge / 2;
            case "right" or "end": return Width - layout.Width - edge + (isOld ? layout.Margin(first!).Right!.Value + edge / 2 : 0);
        }
        var shift = isOld ? layout.Margin(first!).Left!.Value + edge / 2 : 0;
        return (table.Format.Indent ?? 0) - shift;
    }

    private FlowOutcome PlaceTable(IReadOnlyList<Block> blocks, TableBlock table, Cursor cursor, out Cursor next)
    {
        next = cursor;
        var layout = Layout(table);
        var rows = table.Rows.Count;
        if (cursor.IsFresh && table.Format.Position is not null && !IsCell && PlaceFloatingTable(table, layout, cursor, out next) is { } outcome) return outcome;

        if (ToLines is not null && cursor.IsFresh) return PlaceUprightTable(table, layout, cursor, out next);

        var forced = IsForced;
        var y = _state.Y + _state.After;
        var left = X + TableOffset(table, layout);
        // 図をよけられないときは、図の下から始める
        if (Exclusions.Count > 0 && cursor.IsFresh)
            while (true)
            {
                // 図の横に入るなら横へ、入らなければ図の下へ
                var openings = Openings(X, Math.Max(X + Width, left + layout.Width), y, layout.TopLines[0] + layout.Heights[0], out var blocked);
                if (openings.FirstOrDefault(o => o.Right - o.Left >= layout.Width - 1) is { Right: > 0 } fits)
                {
                    left = Math.Max(left, fits.Left);
                    break;
                }
                if (!double.IsFinite(blocked) || blocked <= y || blocked > Bottom) break;
                y = blocked;
            }

        var placed = new List<TableRowItem>();
        var offsets = cursor.Offsets is null ? [] : new Dictionary<TableCell, double>(cursor.Offsets);
        var headers = 0;
        while (headers < rows && table.Rows[headers].IsHeader) headers++;
        if (headers == rows) headers = 0;
        var row = cursor.Position;
        if (!cursor.IsFresh && row >= headers && headers > 0 && forced)
        {
            var needed = Enumerable.Range(0, headers).Sum(i => layout.TopLines[i] + layout.Heights[i]);
            if (y + needed + 20 < Bottom)
                for (var h = 0; h < headers; h++) y = PlaceRow(table, layout, h, left, y, layout.TopLines[h] + layout.Heights[h], [], placed);
        }

        var firstOfPage = placed.Count;
        var full = false;
        for (; row < rows; row++)
        {
            document.Cancellation.ThrowIfCancellationRequested();
            var continuing = row == cursor.Position && cursor.Offsets is not null && table.Rows[row].Cells.Any(c => offsets.ContainsKey(c) && layout.LastRowOf(row, c) == row);
            var height = layout.TopLines[row] + (continuing ? RemainingHeight(layout, table.Rows[row], row, offsets) : layout.Heights[row]);
            var room = Bottom - y - layout.TopLines[row + 1];
            if (height <= room + 0.05)
            {
                y = PlaceRow(table, layout, row, left, y, height, offsets, placed);
                continue;
            }
            var atStart = forced && placed.Count == firstOfPage;
            // 行の途中で切れるか（どのセルも、少なくとも 1 行は入る）
            var cut = table.Rows[row] is { CannotSplit: true } or { IsExact: true } && !(atStart && height > Bottom - Top) ? null : Cut(layout, table.Rows[row], row, room - layout.TopLines[row], offsets);
            if (cut is null && atStart)
            {
                y = PlaceRow(table, layout, row, left, y, height, offsets, placed);
                row++;
                full = row < rows;
                break;
            }
            full = true;
            if (cut is null) break;
            y = PlaceRow(table, layout, row, left, y, Math.Max(room, 1), offsets, placed, cut);
            foreach (var (cell, position) in cut) offsets[cell] = position;
            FinishMerges(table, layout, placed, firstOfPage, offsets, row, isLastPart: false);
            Close(placed, y);
            next = new Cursor(cursor.Block, row, offsets);
            return FlowOutcome.Full;
        }
        if (placed.Count == firstOfPage && full) return FlowOutcome.Full;
        FinishMerges(table, layout, placed, firstOfPage, offsets, row, isLastPart: row >= rows);
        Close(placed, y + layout.TopLines[row]);
        next = full ? new Cursor(cursor.Block, row, offsets) : new Cursor(cursor.Block + 1);
        return full ? FlowOutcome.Full : FlowOutcome.Done;

        void Close(List<TableRowItem> items, double end)
        {
            target.Items.AddRange(items.Select((item, i) => i == items.Count - 1 ? item.Closed() : item));
            target.ContentRight = Math.Max(target.ContentRight, left + layout.Width);
            _state = new State { Y = end };
        }
    }

    private double PlaceRow(TableBlock table, TableLayout layout, int row, double left, double y, double height, Dictionary<TableCell, double> offsets, List<TableRowItem> placed, Dictionary<TableCell, double>? cut = null)
    {
        var item = new TableRowItem(table, layout, row, left, y, height, false, starts: placed.Count == 0 && row > 0);
        foreach (var cell in table.Rows[row].Cells)
        {
            // 縦に結合したセルは、このページに置く行が決まってから入れる
            if (cell.Continues || layout.LastRowOf(row, cell) > row) continue;
            var frame = layout.FrameOf(cell);
            item.Contents.Add((cell, offsets.GetValueOrDefault(cell), cut is not null && cut.TryGetValue(cell, out var to) ? to : frame.Height, height));
            if (Notes is not null) AddNotes(frame, offsets.GetValueOrDefault(cell), cut?.GetValueOrDefault(cell) ?? frame.Height);
        }
        placed.Add(item);
        return y + height;
    }

    private void AddNotes(Frame frame, double from, double to)
    {
        foreach (var line in frame.Items.OfType<LineItem>())
        {
            if (line.Top < from - 0.05 || line.Bottom > to + 0.05) continue;
            var notes = NotesIn(line.Line.Glyphs.ToArray(), line.Inlines, 0, line.Line.End - line.Line.Start);
            if (notes.Count > 0) Notes!.Add(notes);
        }
    }

    private static double RemainingHeight(TableLayout layout, TableRow row, int index, Dictionary<TableCell, double> offsets)
    {
        double height = 0;
        foreach (var cell in row.Cells)
            if (!cell.Continues && layout.LastRowOf(index, cell) == index) height = Math.Max(height, layout.FrameOf(cell).Height - offsets.GetValueOrDefault(cell));
        return height + layout.TopMargin(index) + layout.BottomMargin(index);
    }

    /// <summary>行を高さ room で切るときの、セルごとの切れ目。切れないなら null。</summary>
    private static Dictionary<TableCell, double>? Cut(TableLayout layout, TableRow row, int index, double room, Dictionary<TableCell, double> offsets)
    {
        var inner = room - layout.TopMargin(index) - layout.BottomMargin(index);
        if (inner < 8) return null;
        var result = new Dictionary<TableCell, double>();
        var moved = false;
        foreach (var cell in row.Cells)
        {
            if (cell.Continues || layout.LastRowOf(index, cell) > index) continue;
            if (TableLayout.IsSideways(cell)) return null;
            var frame = layout.FrameOf(cell);
            var from = offsets.GetValueOrDefault(cell);
            var to = frame.BreakAt(from, inner);
            if (to <= from + 0.05 && frame.Height > from + 0.05) return null;
            moved |= to < frame.Height - 0.05;
            result[cell] = to;
        }
        return moved ? result : null;
    }

    /// <summary>縦に結合したセルの中身を、このページに置いた行の分だけ入れる。続きは offsets に残す。</summary>
    private static void FinishMerges(TableBlock table, TableLayout layout, List<TableRowItem> placed, int firstOfPage, Dictionary<TableCell, double> offsets, int nextRow, bool isLastPart)
    {
        for (var i = firstOfPage; i < placed.Count; i++)
        {
            var row = placed[i].Row;
            foreach (var cell in table.Rows[row].Cells)
            {
                var (owner, start) = (cell, row);
                if (cell.Continues)
                {
                    // 前のページから続いている結合は、このページの最初の行で続きを描く
                    if (i != firstOfPage) continue;
                    while (start > 0 && owner.Continues) owner = table.Rows[--start].Cells.FirstOrDefault(c => c.Column == cell.Column) ?? cell;
                    if (owner.Continues) continue;
                }
                var last = layout.LastRowOf(start, owner);
                if (last <= start) continue;
                var end = i;
                while (end + 1 < placed.Count && placed[end + 1].Row <= last) end++;
                var height = placed[end].Bottom - placed[i].Top;
                var frame = layout.FrameOf(owner);
                var from = offsets.GetValueOrDefault(owner);
                var complete = isLastPart || placed[end].Row >= last && nextRow > last;
                var to = complete ? frame.Height : Math.Max(from, frame.BreakAt(from, height - placed[i].LineHeight - layout.TopMargin(row) - layout.BottomMargin(placed[end].Row)));
                offsets[owner] = to;
                if (to > from) placed[i].Contents.Add((owner, from, to, height));
            }
        }
    }

    /// <summary>浮いている表を置く。ページに入りきらないなど、浮かせられないときは null（ふつうの表として置く）。</summary>
    private FlowOutcome? PlaceFloatingTable(TableBlock table, TableLayout layout, Cursor cursor, out Cursor next)
    {
        next = new Cursor(cursor.Block + 1);
        var position = table.Format.Position!;
        var height = layout.TopLines.Sum() + layout.Heights.Sum();
        if (height > Geometry.Margin.Height || IsVertical) return null;
        string vertical = position.W("vertAnchor") ?? "margin", horizontal = position.W("horzAnchor") ?? "margin";
        var textTop = _state.Y + _state.After;
        var place = PlaceBox(horizontal, vertical, position.W("tblpXSpec"), position.W("tblpYSpec"), position.Length("tblpX") ?? 0, position.Length("tblpY") ?? 0, layout.Width, height, textTop);
        if (vertical == "text" && place.Bottom > Bottom + 0.5)
        {
            if (!IsForced) return FlowOutcome.Full;
            return null;
        }
        // 段の左端に置く表は、線ではなく文字が揃う（ふつうの表と同じ）
        if (position.W("tblpXSpec") is null && document.CompatibilityMode < 15) place.X -= layout.Margin(table.Rows[0].Cells[0]).Left!.Value;

        PaintAt(table, layout, place);
        var gap = new Thickness(position.Length("leftFromText") ?? 0, position.Length("topFromText") ?? 0, position.Length("rightFromText") ?? 0, position.Length("bottomFromText") ?? 0);
        Exclude(new Exclusion(Rects.Of(place.X - gap.Left, place.Y - gap.Top, place.Width + gap.Left + gap.Right, place.Height + gap.Top + gap.Bottom), "bothSides", false, table), textTop);
        return FlowOutcome.Done;
    }

    /// <summary>縦書きの本文の表。Word は表を回さず、紙に立てたまま行の頭に置き、本文がその下を流れる。</summary>
    private FlowOutcome PlaceUprightTable(TableBlock table, TableLayout layout, Cursor cursor, out Cursor next)
    {
        next = cursor;
        var top = _state.Y + _state.After;
        if (top + layout.Width > Bottom && !IsForced) return FlowOutcome.Full;
        next = new Cursor(cursor.Block + 1);
        var place = Rects.Of(Geometry.Page.Right - top - layout.Width, X, layout.Width, layout.TopLines.Sum() + layout.Heights.Sum());
        PaintAt(table, layout, place);
        Exclude(new Exclusion(place, "bothSides", false, table), top);
        return FlowOutcome.Done;
    }

    /// <summary>表の全部の行を、決まった場所に置く。</summary>
    private void PaintAt(TableBlock table, TableLayout layout, Rect place)
    {
        var inner = new Frame();
        var flow = new Flow(document, inner) { Geometry = new FlowGeometry(place, place, place), Fields = Fields, IsCell = true };
        flow.StartColumn(0, Width, 0, double.PositiveInfinity, keepsSpace: true);
        var placed = new List<TableRowItem>();
        var offsets = new Dictionary<TableCell, double>();
        double y = 0;
        for (var row = 0; row < table.Rows.Count; row++) y = flow.PlaceRow(table, layout, row, 0, y, layout.TopLines[row] + layout.Heights[row], offsets, placed);
        FinishMerges(table, layout, placed, 0, offsets, table.Rows.Count, isLastPart: true);
        inner.Items.AddRange(placed.Select((item, i) => i == placed.Count - 1 ? item.Closed() : item));
        Figures.Front.Add(new PlacedFigure(-1, dc => inner.Draw(dc, place.X, place.Y)));
    }
}
