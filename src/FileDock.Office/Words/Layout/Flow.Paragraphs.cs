using System.Windows;
using System.Windows.Media;
using FileDock.Office.Drawings;
using FileDock.Office.Text;
using FileDock.Office.Words.Figures;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>段落を置く部分。</summary>
internal sealed partial class Flow
{
    // 段落の囲み・網かけは、文字の範囲より左右に少し広い（Word の出力を測った値）
    private static readonly double BoxMargin = Units.Point(1.4);

    /// <summary>1 行（図で分かれていれば、左右の部分ごとに 1 つ）。</summary>
    private sealed record Row(int Start, int End, double Top, LineSize Size, List<(TextLine Line, double X)> Parts, int BreakKind, IReadOnlyList<string> Notes);

    private FlowOutcome PlaceParagraph(IReadOnlyList<Block> blocks, ParagraphBlock paragraph, Cursor cursor, out Cursor next)
    {
        next = cursor;
        var format = paragraph.Format;
        var isStart = cursor.Position == 0;
        if (isStart && format.PageBreakBefore == true && !_state.AtTop && !IsCell) return FlowOutcome.NeedsPage;

        var forced = IsForced;
        var (inlines, glyphs) = Shape(paragraph);
        // セルの最後の、入れ子の表の後の空の段落は、高さが無い
        if (IsCell && isStart && cursor.Block == blocks.Count - 1 && cursor.Block > 0 && blocks[cursor.Block - 1] is TableBlock && glyphs.Length == 0)
        {
            next = new Cursor(cursor.Block + 1);
            _state.After = _state.Covered = 0;
            return FlowOutcome.Done;
        }
        // セクションの終わりの印だけの段落も、高さが無い。前の段落の後ろの空きは残り、次の段落の前の空きは、この段落の後ろの空きの分だけ減る
        if (paragraph.EndsSection && isStart && cursor.Block > 0 && glyphs.Length == 0)
        {
            next = new Cursor(cursor.Block + 1);
            _state.Y += _state.After;
            (_state.After, _state.Covered) = (0, SpaceAfter(paragraph));
            return FlowOutcome.Done;
        }
        var following = cursor.Block + 1 < blocks.Count ? blocks[cursor.Block + 1] as ParagraphBlock : null;
        bool joinsPrevious = isStart && !_state.AtTop && _state.Last is { } last && SharesBox(last, paragraph), joinsNext = following is not null && SharesBox(paragraph, following);
        var borders = format.Borders;
        var topInset = isStart && !joinsPrevious && borders?.Top is { IsVisible: true } top ? top.Width + top.Space : joinsPrevious && borders?.InsideH is { IsVisible: true } between ? between.Width + between.Space : 0;
        var bottomInset = !joinsNext && borders?.Bottom is { IsVisible: true } bottom ? bottom.Width + bottom.Space : 0;

        var start = _state.Y + (isStart ? SpaceBefore(paragraph) : 0);
        var pitch = IsCell && !document.AdjustLineHeightInTable ? 0 : LinePitch;
        // 図の位置の基準は、段落の前の空きの上
        AddFigures(paragraph, glyphs, inlines, cursor.Position, isStart ? start - _state.OwnSpace : start);

        var breaker = new LineBreaker(glyphs, Tabs(paragraph)) { CompressPunctuation = document.CompressPunctuation && IsJustified(paragraph), ShrinksSpaces = document.CompatibilityMode >= 15 && IsJustified(paragraph) };
        breaker.Rewind(cursor.Position);
        var rows = new List<Row>();
        var notes = new List<string>();
        var y = start + topInset;
        // 段落の頭が図にふさがれて下がるときは、図の下に、段落の前の空きをもう一度取る
        if (isStart && Exclusions.Count > 0 && _state.OwnSpace > 0) {
            start = SkipBlocked(paragraph, start - _state.OwnSpace) + _state.OwnSpace;
            y = start + topInset;
        }
        var full = false;
        var breakKind = 0;
        while (true)
        {
            var row = BuildRow(paragraph, inlines, breaker, glyphs, y, pitch, isStart && rows.Count == 0);
            var reserved = Notes?.HeightFor([.. notes, .. row.Notes]) ?? 0;
            if (row.Top + row.Size.Height + reserved > Bottom + 0.05 && !(forced && rows.Count == 0))
            {
                full = true;
                break;
            }
            rows.Add(row);
            notes.AddRange(row.Notes);
            y = row.Top + row.Size.Height;
            breakKind = row.BreakKind;
            if (breakKind is BodyReader.PageBreak or BodyReader.ColumnBreak) break;
            if (!breaker.AtEnd) continue;
            // 改行で終わる段落には、空の行がもう 1 つある
            if (breakKind != 0 || rows[^1].Start == breaker.Position || !EndsWithBreak(glyphs)) break;
        }

        if (full)
        {
            // rows の後ろに、入らなかった行が 1 行だけなら、2 行にして次へ送る。頭の 1 行だけを残すこともしない
            var count = rows.Count;
            if (format.KeepLines == true && isStart && !forced) count = 0;
            else if (format.WidowControl != false)
            {
                if (breaker.AtEnd && count > 0) count--;
                if (count == 1 && isStart) count = 0;
            }
            if (count == 0 && forced) count = Math.Max(1, rows.Count);
            if (count == 0) return FlowOutcome.Full;
            if (count < rows.Count)
            {
                next = cursor with { Position = rows[count].Start };
                rows.RemoveRange(count, rows.Count - count);
            }
            else
            {
                next = cursor with { Position = rows[^1].End };
            }
        }
        else if (breakKind is BodyReader.PageBreak or BodyReader.ColumnBreak && (!breaker.AtEnd || document.CompatibilityMode < 15))
        {
            next = cursor with { Position = breaker.Position };
        }
        else
        {
            next = new Cursor(cursor.Block + 1);
        }

        var finished = next.Block > cursor.Block;
        Commit(paragraph, inlines, rows, isStart, finished, start, topInset, bottomInset, joinsPrevious, joinsNext, following);
        if (full) return FlowOutcome.Full;
        return breakKind switch { BodyReader.PageBreak => FlowOutcome.PageBreak, BodyReader.ColumnBreak => FlowOutcome.ColumnBreak, _ => FlowOutcome.Done };
    }

    /// <summary>段落を始められる高さ（y が図にすっかりふさがれていれば、その下）。</summary>
    private double SkipBlocked(ParagraphBlock paragraph, double y)
    {
        double left = X + paragraph.Left + Math.Min(0, paragraph.FirstLine), right = Math.Max(left + 1, X + Width - paragraph.Right);
        while (Openings(left, right, y, _state.OwnSpace + paragraph.Mark.Size, out var blocked).Count == 0 && double.IsFinite(blocked) && blocked > y) y = blocked;
        return y;
    }

    private static bool EndsWithBreak(Glyph[] glyphs)
    {
        for (var i = glyphs.Length - 1; i >= 0; i--)
            if (glyphs[i].Kind != GlyphKind.Anchor) return glyphs[i].Kind == GlyphKind.Break;
        return false;
    }

    private Row BuildRow(ParagraphBlock paragraph, IReadOnlyList<Inline> inlines, LineBreaker breaker, Glyph[] glyphs, double y, double pitch, bool isFirst)
    {
        double left = X + paragraph.Left, right = Math.Max(left + 1, X + Width - paragraph.Right);
        if (paragraph.FirstLine < 0) left = Math.Min(left, X + Width);
        var position = breaker.Position;
        var height = 0.0;
        // 行の高さは組んでみないと分からず、高さで使える幅が変わるので、落ち着くまで繰り返す
        for (var attempt = 0; ; attempt++)
        {
            breaker.Rewind(position);
            var openings = Exclusions.Count == 0 ? [(left, right)] : Openings(Math.Min(left, left + (isFirst ? paragraph.FirstLine : 0)), right, y, Math.Max(height, paragraph.Mark.Size), out var blocked);
            if (Exclusions.Count > 0)
            {
                if (openings.Count == 0)
                {
                    Openings(left, right, y, Math.Max(height, paragraph.Mark.Size), out blocked);
                    if (double.IsFinite(blocked) && blocked > y)
                    {
                        (y, height, attempt) = (blocked, 0, Math.Min(attempt, 1));
                        continue;
                    }
                    openings = [(left, right)];
                }
            }
            var parts = new List<(TextLine, double)>();
            var breakKind = 0;
            for (var i = 0; i < openings.Count; i++)
            {
                // 1 行目の字下げは、図をよけた位置からも取る。ぶら下げの分は、図があれば左へ出さない
                var x = openings[i].Item1;
                if (isFirst && i == 0) x = Exclusions.Count == 0 || x < left ? left + paragraph.FirstLine : x + Math.Max(0, paragraph.FirstLine);
                var available = Math.Max(1, openings[i].Item2 - x);
                var line = breaker.Next(x - X, available);
                var ended = breaker.AtEnd || line.BreakIndex >= 0;
                if (line.BreakIndex >= 0) breakKind = inlines[glyphs[line.BreakIndex].Inline] is BreakInline b ? b.Kind : 0;
                parts.Add((line, x + Align(paragraph, line, available, breaker.AtEnd, line.BreakIndex >= 0)));
                if (ended) break;
            }
            var size = LineMetrics.Measure([.. parts.Select(p => p.Item1)], paragraph, inlines, pitch);
            if (Exclusions.Count > 0 && size.Height > height + 0.05 && attempt < 4)
            {
                height = size.Height;
                continue;
            }
            return new Row(position, breaker.Position, y, size, parts, breakKind, NotesIn(glyphs, inlines, position, breaker.Position));
        }
    }

    /// <summary>行の揃え。右・中央なら左からのずれを返し、両端揃えなら行の幅を広げる。</summary>
    private double Align(ParagraphBlock paragraph, TextLine line, double available, bool isLast, bool endsWithBreak)
    {
        switch (paragraph.Format.Alignment)
        {
            case "center":
                return (available - line.Width) / 2;
            case "right" or "end":
                return available - line.Width;
            case "distribute" or "thaiDistribute":
                line.Justify(available, everywhere: true);
                return 0;
            case "both" or "lowKashida" or "mediumKashida" or "highKashida":
                if (isLast || endsWithBreak && !document.ExpandShiftReturn || line.IsEmpty) return 0;
                // ぶら下げた句読点は、幅に数えない
                var final = line.Glyphs[line.VisibleEnd - line.Start - 1];
                var hanging = final.CanHang && line.Width > available + 0.05 ? final.Advance : 0;
                line.JustifyMixed(available + hanging);
                return 0;
            default:
                return 0;
        }
    }

    private static List<string> NotesIn(Glyph[] glyphs, IReadOnlyList<Inline> inlines, int from, int to)
    {
        var result = new List<string>();
        for (var i = from; i < to; i++)
            if (glyphs[i].Kind == GlyphKind.Anchor && inlines[glyphs[i].Inline].Tag is NoteReference note) result.Add(note.Id);
        return result;
    }

    private static bool HasBox(ParagraphBlock p) => p.Format.Shade is { A: > 0 } || HasBorders(p);

    private static bool HasBorders(ParagraphBlock p) => p.Format.Borders is { } b && (b.Top is { IsVisible: true } || b.Left is { IsVisible: true } || b.Bottom is { IsVisible: true } || b.Right is { IsVisible: true });

    /// <summary>同じ囲みの中に、続けて入る段落か。</summary>
    private static bool SharesBox(ParagraphBlock a, ParagraphBlock b) =>
        HasBox(a) && HasBox(b) && HasBorders(a) == HasBorders(b) && (!HasBorders(a) || Equals(a.Format.Borders, b.Format.Borders)) && Math.Abs(a.Left - b.Left) < 0.1 && Math.Abs(a.Right - b.Right) < 0.1;

    private void Commit(ParagraphBlock paragraph, IReadOnlyList<Inline> inlines, List<Row> rows, bool isStart, bool finished, double start, double topInset, double bottomInset, bool joinsPrevious, bool joinsNext, ParagraphBlock? following)
    {
        var end = rows[^1].Top + rows[^1].Size.Height;
        if (HasBox(paragraph)) AddBox(paragraph, start, end + (finished ? bottomInset : 0), rows, isStart && !joinsPrevious, finished && !joinsNext, joinsPrevious && topInset > 0);
        var isExact = paragraph.Format.LineRule == LineRule.Exact;
        foreach (var row in rows)
        {
            foreach (var (line, x) in row.Parts)
            {
                target.Items.Add(new LineItem(line, inlines, x, row.Top, row.Size, isExact, paragraph));
                target.ContentRight = Math.Max(target.ContentRight, x + line.Width);
            }
            if (row.Notes.Count > 0) Notes?.Add(row.Notes);
        }
        _state.Y = end + (finished ? bottomInset : 0);
        _state.AtTop = false;
        _state.Last = paragraph;
        _state.After = _state.Covered = finished ? SpaceAfter(paragraph) : 0;
        // 囲みの中で続く段落の間の空きは、上の段落の側の地の色で塗る
        if (finished && joinsNext && following is not null && HasBox(paragraph))
        {
            var gap = MeasureSpaceBefore(following);
            if (gap > 0) AddBoxSides(paragraph, _state.Y, _state.Y + gap);
        }
    }

    private (double Left, double Right) BoxRange(ParagraphBlock paragraph)
    {
        var borders = paragraph.Format.Borders;
        double left = X + paragraph.Left + Math.Min(0, paragraph.FirstLine) - BoxMargin, right = X + Width - paragraph.Right + BoxMargin;
        if (borders?.Left is { IsVisible: true } l) left -= l.Space;
        if (borders?.Right is { IsVisible: true } r) right += r.Space;
        return (left, right);
    }

    private void AddBox(ParagraphBlock paragraph, double top, double bottom, List<Row> rows, bool closesTop, bool closesBottom, bool divided)
    {
        // 図をよけて行が始まるときは、囲みも行に合わせて下げる
        if (rows[0].Top > top + 40) top = rows[0].Top;
        var (left, right) = BoxRange(paragraph);
        var borders = paragraph.Format.Borders;
        AddBoxSides(paragraph, top, bottom);
        double outerLeft = left - (borders?.Left?.Width ?? 0), outerRight = right + (borders?.Right?.Width ?? 0);
        if (closesTop && borders?.Top is { IsVisible: true } above) AddLine(above, Rects.Of(outerLeft, top, outerRight - outerLeft, above.Width));
        else if (divided && borders?.InsideH is { IsVisible: true } between) AddLine(between, Rects.Of(outerLeft, top, outerRight - outerLeft, between.Width));
        if (closesBottom && borders?.Bottom is { IsVisible: true } below) AddLine(below, Rects.Of(outerLeft, bottom - below.Width, outerRight - outerLeft, below.Width));

        void AddLine(BorderLine line, Rect area) => target.Items.Add(new DrawnItem(area.Top, area.Bottom, dc => line.Draw(dc, area, true)));
    }

    /// <summary>網かけと、左右の線。</summary>
    private void AddBoxSides(ParagraphBlock paragraph, double top, double bottom)
    {
        if (bottom <= top) return;
        var (left, right) = BoxRange(paragraph);
        if (right <= left) return;
        if (paragraph.Format.Shade is { A: > 0 } shade)
        {
            var brush = ColorReader.Brush(shade);
            target.Items.Add(new DrawnItem(top, bottom, dc => dc.DrawRectangle(brush, null, Rects.Of(left, top, right - left, bottom - top))));
        }
        var borders = paragraph.Format.Borders;
        if (borders?.Left is { IsVisible: true } l) target.Items.Add(new DrawnItem(top, bottom, dc => l.Draw(dc, Rects.Of(left - l.Width, top, l.Width, bottom - top), false)));
        if (borders?.Right is { IsVisible: true } r) target.Items.Add(new DrawnItem(top, bottom, dc => r.Draw(dc, Rects.Of(right, top, r.Width, bottom - top), false)));
    }
}
