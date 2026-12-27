using System.Windows;
using System.Windows.Media;
using FileDock.Office.Drawings;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>
/// 置いた表の行。Parts は、途中で切った行のときの、セルごとの始まりと終わり（セルの中身の座標）。
/// </summary>
internal sealed class TableRowItem(TableBlock table, TableLayout layout, int row, double x, double top, double height, bool closes) : PlacedItem(top, top + height)
{
    /// <summary>この行に描くセルの中身と、その範囲（結合したセルは、同じページの行の分をまとめた高さになる）。</summary>
    public List<(TableCell Cell, double From, double To, double Height)> Contents { get; } = [];

    public int Row => row;

    /// <summary>下の線も引くもの（表かページの最後の行）。</summary>
    public TableRowItem Closed()
    {
        var result = new TableRowItem(table, layout, row, x, Top, height, true);
        result.Contents.AddRange(Contents);
        return result;
    }

    public double LineHeight => layout.TopLines[row];

    public override void Draw(DrawingContext dc)
    {
        var spacing = layout.Spacing;
        foreach (var cell in table.Rows[row].Cells)
        {
            if (cell.Format.Shade is not { A: > 0 } shade) continue;
            double left = x + layout.Edges[cell.Column] + spacing, right = x + layout.Edges[Math.Min(cell.Column + cell.Span, layout.Edges.Length - 1)] - spacing;
            dc.DrawRectangle(ColorReader.Brush(shade), null, new Rect(left, Top + spacing, Math.Max(0, right - left), Math.Max(0, Bottom - Top - spacing * 2)));
        }
        foreach (var (cell, from, to, height) in Contents) DrawContent(dc, cell, from, to, height);
        DrawBorders(dc);
    }

    /// <summary>セルの中身の左上（横書きのセルだけ。割り付けを調べる用）。</summary>
    internal IEnumerable<(Frame Frame, double X, double Y, double From, double To)> Placements()
    {
        foreach (var (cell, from, to, height) in Contents)
        {
            if (TableLayout.IsSideways(cell)) continue;
            var (left, y, _) = Origin(cell, from, to, height);
            yield return (layout.FrameOf(cell), left, y - from, from, to);
        }
    }

    /// <summary>セルの中身を描き始める位置と、中身に使える高さ。</summary>
    private (double Left, double Top, double Inner) Origin(TableCell cell, double from, double to, double height)
    {
        // 文字は、左の線の太さの半分だけ右に寄る
        var line = layout.Vertical(row, cell.Column)?.Width ?? 0;
        double left = x + layout.Edges[cell.Column] + layout.Margin(cell).Left!.Value + line / 2 + layout.Spacing, y = Top + LineHeight + layout.TopMargin(row) + layout.Spacing;
        var inner = height - LineHeight - layout.TopMargin(row) - layout.BottomMargin(row) - layout.Spacing * 2;
        var shown = to - from;
        if (from <= 0 && to >= layout.FrameOf(cell).Height && inner > shown && !TableLayout.IsSideways(cell)) y += cell.Format.VerticalAlignment switch { "center" => (inner - shown) / 2, "bottom" => inner - shown, _ => 0 };
        return (left, y, inner);
    }

    private void DrawContent(DrawingContext dc, TableCell cell, double from, double to, double height)
    {
        var frame = layout.FrameOf(cell);
        var (left, y, inner) = Origin(cell, from, to, height);
        if (TableLayout.IsSideways(cell))
        {
            var up = cell.Format.TextDirection is "btLr" or "lr";
            var width = layout.InnerWidth(cell);
            var slack = cell.Format.VerticalAlignment switch { "center" => (width - frame.Height) / 2, "bottom" => width - frame.Height, _ => 0 };
            var transform = new TransformGroup();
            transform.Children.Add(new RotateTransform(up ? -90 : 90));
            transform.Children.Add(up ? new TranslateTransform(left, y + inner) : new TranslateTransform(left + width, y));
            dc.PushTransform(transform);
            frame.Draw(dc, 0, slack);
            dc.Pop();
            return;
        }
        // 高さを固定した行では、入りきらない分が切れる
        var clip = table.Rows[row].IsExact && to - from > inner + 0.5;
        if (clip) dc.PushClip(new RectangleGeometry(new Rect(x + layout.Edges[cell.Column], Top, layout.CellWidth(cell), height)));
        frame.DrawPart(dc, left, y, from, to, layout.InnerWidth(cell));
        if (clip) dc.Pop();
    }

    private void DrawBorders(DrawingContext dc)
    {
        if (layout.Spacing > 0)
        {
            DrawSeparated(dc);
            return;
        }
        for (var c = 0; c <= table.Columns; c++)
        {
            if (layout.Vertical(row, c) is not { IsVisible: true } line) continue;
            line.Draw(dc, new Rect(x + layout.Edges[c], Top, line.Width, Bottom - Top), false);
        }
        DrawRowLine(dc, row, Top);
        if (closes) DrawRowLine(dc, row + 1, Bottom);
    }

    private void DrawRowLine(DrawingContext dc, int index, double y)
    {
        for (var c = 0; c < table.Columns;)
        {
            var line = layout.Horizontal(index, c);
            var end = c + 1;
            while (end < table.Columns && Equals(layout.Horizontal(index, end), line)) end++;
            if (line is { IsVisible: true })
            {
                // 角がつながるように、右の縦線の太さまで伸ばす
                var last = layout.Vertical(Math.Min(index, table.Rows.Count - 1), end)?.Width ?? layout.Vertical(row, end)?.Width ?? 0;
                line.Draw(dc, new Rect(x + layout.Edges[c], y, layout.Edges[end] - layout.Edges[c] + last, line.Width), true);
            }
            c = end;
        }
    }

    /// <summary>セルの間を空けた表は、セルごとに四角で囲み、外側にもう 1 周引く。</summary>
    private void DrawSeparated(DrawingContext dc)
    {
        var lines = table.Format.Borders;
        foreach (var cell in table.Rows[row].Cells)
        {
            double left = x + layout.Edges[cell.Column] + layout.Spacing, right = x + layout.Edges[Math.Min(cell.Column + cell.Span, table.Columns)] - layout.Spacing;
            double top = Top + layout.Spacing, bottom = Bottom - layout.Spacing;
            var own = cell.Format.Borders;
            if ((own?.Top ?? lines?.InsideH) is { IsVisible: true } a) a.Draw(dc, new Rect(left, top, right - left, a.Width), true);
            if ((own?.Bottom ?? lines?.InsideH) is { IsVisible: true } b) b.Draw(dc, new Rect(left, bottom - b.Width, right - left, b.Width), true);
            if ((own?.Left ?? lines?.InsideV) is { IsVisible: true } l) l.Draw(dc, new Rect(left, top, l.Width, bottom - top), false);
            if ((own?.Right ?? lines?.InsideV) is { IsVisible: true } r) r.Draw(dc, new Rect(right - r.Width, top, r.Width, bottom - top), false);
        }
        if (row == 0 && lines?.Top is { IsVisible: true } outerTop) outerTop.Draw(dc, new Rect(x, Top, layout.Width, outerTop.Width), true);
        if (row == table.Rows.Count - 1 && lines?.Bottom is { IsVisible: true } outerBottom) outerBottom.Draw(dc, new Rect(x, Bottom, layout.Width, outerBottom.Width), true);
        if (lines?.Left is { IsVisible: true } outerLeft) outerLeft.Draw(dc, new Rect(x, Top, outerLeft.Width, Bottom - Top), false);
        if (lines?.Right is { IsVisible: true } outerRight) outerRight.Draw(dc, new Rect(x + layout.Width - outerRight.Width, Top, outerRight.Width, Bottom - Top), false);
    }
}
