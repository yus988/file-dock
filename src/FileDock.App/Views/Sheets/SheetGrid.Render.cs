using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FileDock.Documents.Sheets;

namespace FileDock.App.Views.Sheets;

// 描画。固定した行・列があれば、紙を最大 4 つの区画に分けて同じ手順で描く
internal sealed partial class SheetGrid
{
    // 白い紙の上の線の色（紙と同じく、テーマで変えない）
    private static readonly Brush GridLineBrush = Frozen(0xD9, 0xD9, 0xD9);
    private static readonly Brush FreezeLineBrush = Frozen(0x9A, 0x9A, 0x9A);
    private const int MaxVisibleMerges = 4_000;
    private static readonly Typeface HeaderTypeface = new(new FontFamily("Segoe UI, Yu Gothic UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly Dictionary<(bool Column, int Index), FormattedText> _headerTexts = [];
    private readonly Dictionary<(BorderEdge Edge, double Thickness), Pen> _pens = [];
    private Slot[] _slots = [];

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>紙の区画。セルの端の位置は Dx・Dy + （表の中の位置 × 拡大率）。</summary>
    private readonly record struct Pane(Rect Clip, int FirstRow, int LastRow, int FirstColumn, int LastColumn, double Dx, double Dy);

    /// <summary>見えているセル 1 つの、描くための情報。</summary>
    private struct Slot
    {
        public SheetCell Cell;
        public CellStyle? Style;
        /// <summary>結合の番号 + 1（0 = 結合していない）。</summary>
        public int Merge;
        /// <summary>左のセルからの文字が右の境目を越える（目盛線を引かない）。</summary>
        public bool TextCrossesRight;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = new Size(ActualWidth, ActualHeight);
        dc.DrawRectangle(Outside ?? Brushes.Transparent, null, new Rect(size));
        if (_layout is null || size.Width < PaperLeft || size.Height < PaperTop) return;

        var panes = Panes();
        foreach (var pane in panes) DrawPane(dc, pane);
        DrawFreezeLines(dc);
        DrawHeaders(dc, panes);
    }

    private List<Pane> Panes()
    {
        var (frozenRows, frozenColumns) = EffectiveFrozen;
        var frozen = FrozenSize;
        double left = PaperLeft, top = PaperTop;
        double right = ActualWidth, bottom = ActualHeight;
        var midX = left + frozen.Width;
        var midY = top + frozen.Height;
        var scrollX = Snap(_offset.X);
        var scrollY = Snap(_offset.Y);
        var result = new List<Pane>(4);
        // 紙の左上の 1 ピクセル（1 行目の上の罫線など）も区画に含める
        var edgeX = left - PaperInset;
        var edgeY = top - PaperInset;
        Add(new Rect(new Point(frozenColumns > 0 ? midX : edgeX, frozenRows > 0 ? midY : edgeY), new Point(Math.Max(midX, right), Math.Max(midY, bottom))), scrollX, scrollY);
        if (frozenRows > 0) Add(new Rect(new Point(frozenColumns > 0 ? midX : edgeX, edgeY), new Point(Math.Max(midX, right), midY)), scrollX, 0);
        if (frozenColumns > 0) Add(new Rect(new Point(edgeX, frozenRows > 0 ? midY : edgeY), new Point(midX, Math.Max(midY, bottom))), 0, scrollY);
        if (frozenRows > 0 && frozenColumns > 0) Add(new Rect(new Point(edgeX, edgeY), new Point(midX, midY)), 0, 0);
        return result;

        void Add(Rect clip, double dx, double dy)
        {
            if (clip.Width <= 0 || clip.Height <= 0) return;
            var rows = _layout!.Rows;
            var columns = _layout.Columns;
            result.Add(new Pane(clip,
                rows.IndexAt((clip.Top - top + dy) / _zoom), rows.IndexAt((clip.Bottom - top + dy) / _zoom),
                columns.IndexAt((clip.Left - left + dx) / _zoom), columns.IndexAt((clip.Right - left + dx) / _zoom),
                left - dx, top - dy));
        }
    }

    private double X(in Pane pane, int column) => pane.Dx + Snap(_layout!.Columns.PositionOf(column) * _zoom);

    private double Y(in Pane pane, int row) => pane.Dy + Snap(_layout!.Rows.PositionOf(row) * _zoom);

    private Rect RectOf(in Pane pane, in CellRange range) =>
        new(new Point(X(pane, range.Left), Y(pane, range.Top)), new Point(X(pane, range.Right + 1), Y(pane, range.Bottom + 1)));

    private static List<int> Visible(SheetAxis axis, int first, int last)
    {
        var result = new List<int>();
        for (var i = first; i <= last; i++)
        {
            if (!axis.IsHidden(i)) result.Add(i);
        }
        return result;
    }

    private void DrawPane(DrawingContext dc, in Pane pane)
    {
        var layout = _layout!;
        var sheet = layout.Sheet;
        var rows = Visible(layout.Rows, pane.FirstRow, pane.LastRow);
        var columns = Visible(layout.Columns, pane.FirstColumn, pane.LastColumn);
        if (rows.Count == 0 || columns.Count == 0) return;
        var px = 1 / PixelsPerDip;

        dc.PushClip(new RectangleGeometry(pane.Clip));
        var paper = new Rect(pane.Clip.TopLeft, new Point(Math.Min(pane.Clip.Right, X(pane, columns[^1] + 1)), Math.Min(pane.Clip.Bottom, Y(pane, rows[^1] + 1))));
        dc.DrawRectangle(Brushes.White, null, paper);

        FillSlots(rows, columns);
        var merges = MarkMerges(pane, rows, columns);
        var texts = PlaceTexts(pane, rows, columns, merges);
        if (sheet.ShowGridLines) DrawGridLines(dc, pane, rows, columns, px);
        DrawFills(dc, pane, rows, columns, merges, px);
        DrawBorders(dc, pane, rows, columns, merges, px);
        foreach (var (text, style, rect, clip) in texts) DrawCellText(dc, text, style, rect, clip);

        foreach (var (bounds, image) in layout.Images)
        {
            var rect = new Rect(
                new Point(pane.Dx + Snap(bounds.Left * _zoom), pane.Dy + Snap(bounds.Top * _zoom)),
                new Point(pane.Dx + Snap(bounds.Right * _zoom), pane.Dy + Snap(bounds.Bottom * _zoom)));
            if (rect.IntersectsWith(pane.Clip)) dc.DrawImage(image, rect);
        }
        DrawSelection(dc, pane);
        dc.Pop();
    }

    /// <summary>見えているセルの中身と書式を _slots に並べる（行 × 列）。</summary>
    private void FillSlots(List<int> rows, List<int> columns)
    {
        var sheet = _layout!.Sheet;
        var needed = rows.Count * columns.Count;
        if (_slots.Length < needed) _slots = new Slot[needed];
        else Array.Clear(_slots, 0, needed);

        var columnStyles = new CellStyle?[columns.Count];
        foreach (var definition in sheet.Columns)
        {
            if (definition.Style < 0 || definition.Style >= sheet.Styles.Count) continue;
            for (var c = 0; c < columns.Count; c++)
            {
                if (columns[c] >= definition.First && columns[c] <= definition.Last) columnStyles[c] = sheet.Styles[definition.Style];
            }
        }
        for (var r = 0; r < rows.Count; r++)
        {
            var row = sheet.RowAt(rows[r]);
            var rowStyle = row is { Style: >= 0 } && row.Style < sheet.Styles.Count ? sheet.Styles[row.Style] : null;
            var cells = row is null ? default : row.Cells;
            var next = row?.IndexFrom(columns[0]) ?? 0;
            for (var c = 0; c < columns.Count; c++)
            {
                ref var slot = ref _slots[r * columns.Count + c];
                while (next < cells.Length && cells[next].Column < columns[c]) next++;
                if (next < cells.Length && cells[next].Column == columns[c])
                {
                    slot.Cell = cells[next];
                    slot.Style = sheet.StyleOf(slot.Cell);
                }
                else
                {
                    slot.Style = rowStyle ?? columnStyles[c];
                }
            }
        }
    }

    /// <summary>この区画に掛かる結合を集め、覆われるセルに印を付ける。</summary>
    private List<CellRange> MarkMerges(in Pane pane, List<int> rows, List<int> columns)
    {
        var result = new List<CellRange>();
        var area = new CellRange(pane.FirstRow, pane.FirstColumn, pane.LastRow, pane.LastColumn);
        foreach (var merge in _layout!.Sheet.Merges)
        {
            if (!merge.Intersects(area)) continue;
            // 重なり合う結合を大量に書いた壊れたファイルで、描画が終わらなくならないように
            if (result.Count >= MaxVisibleMerges) break;
            result.Add(merge);
            for (var r = 0; r < rows.Count; r++)
            {
                if (rows[r] < merge.Top || rows[r] > merge.Bottom) continue;
                for (var c = 0; c < columns.Count; c++)
                {
                    if (columns[c] >= merge.Left && columns[c] <= merge.Right) _slots[r * columns.Count + c].Merge = result.Count;
                }
            }
        }
        return result;
    }

    private List<(CellText Text, CellStyle Style, Rect Rect, Rect Clip)> PlaceTexts(in Pane pane, List<int> rows, List<int> columns, List<CellRange> merges)
    {
        var sheet = _layout!.Sheet;
        var texts = new List<(CellText, CellStyle, Rect, Rect)>();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            if (sheet.RowAt(row) is not { } data) continue;
            var cells = data.Cells;
            // 見えている範囲の外の、いちばん近い中身のあるセルの文字がはみ出して入ってくることがある
            var first = data.IndexFrom(columns[0]);
            var start = first;
            for (var i = first - 1; i >= 0 && i >= first - 256; i--)
            {
                if (cells[i].Kind == CellKind.Empty) continue;
                start = i;
                break;
            }
            for (var i = start; i < cells.Length; i++)
            {
                ref readonly var cell = ref cells[i];
                if (cell.Kind == CellKind.Empty) continue;
                var isOutside = cell.Column < columns[0] || cell.Column > columns[^1];
                if (_layout.Columns.IsHidden(cell.Column) || IsMerged(row, cell.Column, merges))
                {
                    if (cell.Column > columns[^1]) break;
                    continue;
                }
                var style = sheet.StyleOf(cell);
                var rect = RectOf(pane, new CellRange(row, cell.Column, row, cell.Column));
                var text = TextOf(row, cell, style, rect.Size);
                if (text is not null)
                {
                    var clip = text.CanOverflow ? OverflowOf(pane, row, i, data, text, style, ref rect, merges) : rect;
                    if (!isOutside || clip.IntersectsWith(pane.Clip))
                    {
                        texts.Add((text, style, rect, clip));
                        if (clip != rect) MarkCrossings(pane, r, columns, text, style, rect, clip);
                    }
                }
                if (cell.Column > columns[^1]) break;
            }
        }
        // 結合したセルは、左上が見えていなくても描く
        foreach (var merge in merges)
        {
            if (!sheet.TryGetCell(merge.Top, merge.Left, out var cell) || cell.Kind == CellKind.Empty) continue;
            var style = sheet.StyleOf(cell);
            var rect = RectOf(pane, merge);
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            if (TextOf(merge.Top, cell, style, rect.Size) is { } text) texts.Add((text, style, rect, rect));
        }
        return texts;
    }

    private static bool IsMerged(int row, int column, List<CellRange> merges)
    {
        foreach (var merge in merges)
        {
            if (merge.Contains(row, column)) return true;
        }
        return false;
    }

    /// <summary>
    /// 文字がはみ出してよい範囲（中身のある隣のセルと結合の手前まで）。
    /// 「選択範囲内で中央」のセルは、続く空のセルまで広げた中央に置くので rect も広げる。
    /// </summary>
    private Rect OverflowOf(in Pane pane, int row, int index, SheetRow data, CellText text, CellStyle style, ref Rect rect, List<CellRange> merges)
    {
        var sheet = _layout!.Sheet;
        var cells = data.Cells;
        var column = cells[index].Column;
        if (text.Align == CellHorizontalAlignment.CenterContinuous)
        {
            var end = column;
            for (var i = index + 1; i < cells.Length && cells[i].Column == end + 1 && cells[i].Kind == CellKind.Empty
                && sheet.StyleOf(cells[i]).Horizontal == CellHorizontalAlignment.CenterContinuous; i++) end++;
            rect = RectOf(pane, new CellRange(row, column, row, end));
        }
        if (text.Text.WidthIncludingTrailingWhitespace + CellPadding + Indent(style, text.Align) <= rect.Width) return rect;

        int left = 0, right = CellAddress.MaxColumns - 1;
        for (var i = index - 1; i >= 0; i--)
        {
            if (cells[i].Kind == CellKind.Empty) continue;
            left = cells[i].Column + 1;
            break;
        }
        for (var i = index + 1; i < cells.Length; i++)
        {
            if (cells[i].Kind == CellKind.Empty) continue;
            right = cells[i].Column - 1;
            break;
        }
        foreach (var merge in merges)
        {
            if (row < merge.Top || row > merge.Bottom) continue;
            if (merge.Right < column) left = Math.Max(left, merge.Right + 1);
            else if (merge.Left > column) right = Math.Min(right, merge.Left - 1);
        }
        var clip = rect;
        if (text.Align != CellHorizontalAlignment.Left && text.Align != CellHorizontalAlignment.Justify)
        {
            var x = X(pane, left);
            clip = new Rect(new Point(Math.Min(x, clip.Left), clip.Top), clip.BottomRight);
        }
        if (text.Align != CellHorizontalAlignment.Right)
        {
            var x = X(pane, right + 1);
            clip = new Rect(clip.TopLeft, new Point(Math.Max(x, clip.Right), clip.Bottom));
        }
        return clip;
    }

    /// <summary>文字が越える列の境目に印を付ける。</summary>
    private void MarkCrossings(in Pane pane, int rowIndex, List<int> columns, CellText text, CellStyle style, Rect rect, Rect clip)
    {
        var width = text.Text.WidthIncludingTrailingWhitespace;
        var start = text.Align switch
        {
            CellHorizontalAlignment.Right => rect.Right - CellPadding - Indent(style, text.Align) - width,
            CellHorizontalAlignment.Center or CellHorizontalAlignment.CenterContinuous => rect.Left + (rect.Width - width) / 2,
            _ => rect.Left + CellPadding + Indent(style, text.Align),
        };
        var from = Math.Max(clip.Left, start);
        var to = Math.Min(clip.Right, start + width);
        for (var c = 0; c < columns.Count; c++)
        {
            var edge = X(pane, columns[c] + 1);
            if (edge > from && edge < to) _slots[rowIndex * columns.Count + c].TextCrossesRight = true;
        }
    }

    /// <summary>目盛線。セルの右端・下端の 1 ピクセルに、続く所をまとめて引く。</summary>
    private void DrawGridLines(DrawingContext dc, in Pane pane, List<int> rows, List<int> columns, double px)
    {
        var width = columns.Count;
        for (var c = 0; c < width; c++)
        {
            var x = X(pane, columns[c] + 1) - px;
            var from = -1;
            for (var r = 0; r <= rows.Count; r++)
            {
                var drawn = false;
                if (r < rows.Count)
                {
                    ref var slot = ref _slots[r * width + c];
                    drawn = !slot.TextCrossesRight && !(slot.Merge > 0 && c + 1 < width && _slots[r * width + c + 1].Merge == slot.Merge);
                }
                if (drawn && from < 0) from = r;
                if (drawn || from < 0) continue;
                dc.DrawRectangle(GridLineBrush, null, new Rect(new Point(x, Y(pane, rows[from])), new Point(x + px, Y(pane, rows[r - 1] + 1))));
                from = -1;
            }
        }
        for (var r = 0; r < rows.Count; r++)
        {
            var y = Y(pane, rows[r] + 1) - px;
            var from = -1;
            for (var c = 0; c <= width; c++)
            {
                var drawn = false;
                if (c < width)
                {
                    ref var slot = ref _slots[r * width + c];
                    drawn = !(slot.Merge > 0 && r + 1 < rows.Count && _slots[(r + 1) * width + c].Merge == slot.Merge);
                }
                if (drawn && from < 0) from = c;
                if (drawn || from < 0) continue;
                dc.DrawRectangle(GridLineBrush, null, new Rect(new Point(X(pane, columns[from]), y), new Point(X(pane, columns[c - 1] + 1), y + px)));
                from = -1;
            }
        }
    }

    private void DrawFills(DrawingContext dc, in Pane pane, List<int> rows, List<int> columns, List<CellRange> merges, double px)
    {
        var width = columns.Count;
        for (var r = 0; r < rows.Count; r++)
        {
            double top = Y(pane, rows[r]) - px, bottom = Y(pane, rows[r] + 1);
            for (var c = 0; c < width; c++)
            {
                ref var slot = ref _slots[r * width + c];
                if (slot.Merge > 0 || slot.Style?.Fill is not { } fill) continue;
                // 同じ色が続く所は 1 つの四角にまとめる（継ぎ目の線を出さず、描く数も減らす）
                var end = c;
                while (end + 1 < width && _slots[r * width + end + 1] is { Merge: 0 } next && next.Style?.Fill == fill) end++;
                dc.DrawRectangle(BrushOf(fill), null, new Rect(new Point(X(pane, columns[c]) - px, top), new Point(X(pane, columns[end] + 1), bottom)));
                c = end;
            }
        }
        var sheet = _layout!.Sheet;
        foreach (var merge in merges)
        {
            if (sheet.StyleAt(merge.Top, merge.Left).Fill is not { } fill) continue;
            var rect = RectOf(pane, merge);
            if (rect.Width > 0 && rect.Height > 0) dc.DrawRectangle(BrushOf(fill), null, new Rect(new Point(rect.Left - px, rect.Top - px), rect.BottomRight));
        }
    }

    private void DrawBorders(DrawingContext dc, in Pane pane, List<int> rows, List<int> columns, List<CellRange> merges, double px)
    {
        var width = columns.Count;
        var lines = new List<(BorderEdge Edge, Point From, Point To)>();
        for (var r = 0; r < rows.Count; r++)
        {
            double top = Y(pane, rows[r]), bottom = Y(pane, rows[r] + 1);
            for (var c = 0; c < width; c++)
            {
                ref var slot = ref _slots[r * width + c];
                if (slot.Style?.Borders is not { IsVisible: true } borders) continue;
                double left = X(pane, columns[c]), right = X(pane, columns[c] + 1);
                // 結合の中の線は引かない（結合の外側の辺は、辺に接するセルそれぞれが持っている）
                var merge = slot.Merge > 0 ? merges[slot.Merge - 1] : new CellRange(rows[r], columns[c], rows[r], columns[c]);
                if (borders.Left.IsVisible && columns[c] == merge.Left) lines.Add((borders.Left, new Point(left, top), new Point(left, bottom)));
                if (borders.Right.IsVisible && columns[c] == merge.Right) lines.Add((borders.Right, new Point(right, top), new Point(right, bottom)));
                if (borders.Top.IsVisible && rows[r] == merge.Top) lines.Add((borders.Top, new Point(left, top), new Point(right, top)));
                if (borders.Bottom.IsVisible && rows[r] == merge.Bottom) lines.Add((borders.Bottom, new Point(left, bottom), new Point(right, bottom)));
                if (borders.Diagonal.IsVisible && slot.Merge == 0) DrawDiagonals(dc, borders, new Rect(new Point(left, top), new Point(right, bottom)), px);
            }
        }
        foreach (var merge in merges)
        {
            if (_layout!.Sheet.StyleAt(merge.Top, merge.Left).Borders is { Diagonal.IsVisible: true } borders) DrawDiagonals(dc, borders, RectOf(pane, merge), px);
        }
        // 隣り合うセルの線が重なる所は、強い線を上にする
        foreach (var (edge, from, to) in lines.OrderBy(l => l.Edge.Line)) DrawBorder(dc, edge, from, to, px);
    }

    private void DrawDiagonals(DrawingContext dc, CellBorders borders, Rect rect, double px)
    {
        var pen = PenOf(borders.Diagonal, Thickness(borders.Diagonal.Line, px));
        if (borders.DiagonalDown) dc.DrawLine(pen, rect.TopLeft, rect.BottomRight);
        if (borders.DiagonalUp) dc.DrawLine(pen, rect.BottomLeft, rect.TopRight);
    }

    private double Thickness(BorderLine line, double px) => Math.Max(1, Math.Round((line switch
    {
        BorderLine.Thick or BorderLine.Double => 3,
        BorderLine.Medium or BorderLine.MediumDashed or BorderLine.MediumDashDot or BorderLine.MediumDashDotDot or BorderLine.SlantDashDot => 2,
        _ => 1,
    }) * _zoom / px)) * px;

    /// <summary>境目の線。目盛線と同じ、境目の手前の 1 ピクセルを中心に太らせる。</summary>
    private void DrawBorder(DrawingContext dc, BorderEdge edge, Point from, Point to, double px)
    {
        var vertical = from.X == to.X;
        var thickness = Thickness(edge.Line, px);
        var pixels = (int)Math.Round(thickness / px);
        var before = (pixels / 2 + (pixels % 2 == 0 ? 0 : 1)) * px;
        // 角がつながるように、手前へ 1 ピクセル伸ばす
        var rect = vertical
            ? new Rect(new Point(from.X - before, from.Y - px), new Point(from.X - before + thickness, to.Y))
            : new Rect(new Point(from.X - px, from.Y - before), new Point(to.X, from.Y - before + thickness));
        switch (edge.Line)
        {
            case BorderLine.Thin or BorderLine.Medium or BorderLine.Thick:
                dc.DrawRectangle(BrushOf(edge.Color), null, rect);
                break;
            case BorderLine.Double:
                var line = Math.Max(px, Snap(thickness / 3));
                var brush = BrushOf(edge.Color);
                if (vertical)
                {
                    dc.DrawRectangle(brush, null, new Rect(rect.Left, rect.Top, line, rect.Height));
                    dc.DrawRectangle(brush, null, new Rect(rect.Right - line, rect.Top, line, rect.Height));
                }
                else
                {
                    dc.DrawRectangle(brush, null, new Rect(rect.Left, rect.Top, rect.Width, line));
                    dc.DrawRectangle(brush, null, new Rect(rect.Left, rect.Bottom - line, rect.Width, line));
                }
                break;
            default:
                var pen = PenOf(edge, thickness);
                if (vertical) dc.DrawLine(pen, new Point(rect.Left + thickness / 2, rect.Top), new Point(rect.Left + thickness / 2, rect.Bottom));
                else dc.DrawLine(pen, new Point(rect.Left, rect.Top + thickness / 2), new Point(rect.Right, rect.Top + thickness / 2));
                break;
        }
    }

    private Pen PenOf(BorderEdge edge, double thickness)
    {
        if (_pens.TryGetValue((edge, thickness), out var pen)) return pen;
        if (_pens.Count > 500) _pens.Clear();
        double[]? dashes = edge.Line switch
        {
            BorderLine.Hair => [1, 1],
            BorderLine.Dotted => [2, 2],
            BorderLine.Dashed => [3, 1],
            BorderLine.MediumDashed => [4, 2],
            BorderLine.DashDot => [6, 2, 2, 2],
            BorderLine.MediumDashDot or BorderLine.SlantDashDot => [5, 2, 1, 2],
            BorderLine.DashDotDot => [6, 2, 2, 2, 2, 2],
            BorderLine.MediumDashDotDot => [5, 2, 1, 2, 1, 2],
            _ => null,
        };
        pen = new Pen(BrushOf(edge.Color), thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, DashCap = PenLineCap.Flat };
        if (dashes is not null) pen.DashStyle = new DashStyle(dashes, 0);
        pen.Freeze();
        return _pens[(edge, thickness)] = pen;
    }

    private void DrawSelection(DrawingContext dc, in Pane pane)
    {
        if (Accent is not { } accent) return;
        // 行・列の全体の選択は何百万 DIP にもなるので、区画の少し外までに切り詰める
        var bounds = pane.Clip;
        bounds.Inflate(20, 20);
        var rect = Rect.Intersect(RectOf(pane, _selection), bounds);
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return;

        var active = new CellRange(_anchor.Row, _anchor.Column, _anchor.Row, _anchor.Column);
        if (!_selection.IsSingle)
        {
            foreach (var merge in _layout!.Sheet.Merges)
            {
                if (!merge.Contains(_anchor.Row, _anchor.Column)) continue;
                active = merge;
                break;
            }
        }
        if (active != _selection && !_selection.IsSingle)
        {
            var shape = new GeometryGroup { FillRule = FillRule.EvenOdd };
            shape.Children.Add(new RectangleGeometry(rect));
            var hole = Rect.Intersect(RectOf(pane, active), rect);
            if (!hole.IsEmpty) shape.Children.Add(new RectangleGeometry(hole));
            dc.PushOpacity(0.14);
            dc.DrawGeometry(accent, null, shape);
            dc.Pop();
        }
        // 枠は境目の線に重ねる（内側 1、外側 1 ピクセル）
        var px = 1 / PixelsPerDip;
        rect = new Rect(new Point(rect.Left - px, rect.Top - px), new Point(rect.Right, rect.Bottom));
        dc.DrawRectangle(null, new Pen(accent, 2), rect);
    }

    private void DrawFreezeLines(DrawingContext dc)
    {
        var (rows, columns) = EffectiveFrozen;
        var frozen = FrozenSize;
        var px = 1 / PixelsPerDip;
        if (rows > 0) dc.DrawRectangle(FreezeLineBrush, null, new Rect(PaperLeft, PaperTop + frozen.Height - px, PaperSize.Width, px));
        if (columns > 0) dc.DrawRectangle(FreezeLineBrush, null, new Rect(PaperLeft + frozen.Width - px, PaperTop, px, PaperSize.Height));
    }

    // ---- 見出し ----

    private void DrawHeaders(DrawingContext dc, List<Pane> panes)
    {
        var layout = _layout!;
        var px = 1 / PixelsPerDip;
        var left = PaperLeft - PaperInset;
        var line = HeaderLine ?? Brushes.Gray;
        dc.DrawRectangle(HeaderBackground, null, new Rect(0, 0, ActualWidth, HeaderHeight));
        dc.DrawRectangle(HeaderBackground, null, new Rect(0, 0, left, ActualHeight));

        // 区画は同じ列（行）を 2 回ずつ含むので、見出しは上端・左端の区画だけで描く
        var top = panes.Min(p => p.Clip.Top);
        var start = panes.Min(p => p.Clip.Left);
        foreach (var pane in panes)
        {
            if (pane.Clip.Top == top)
            {
                dc.PushClip(new RectangleGeometry(new Rect(pane.Clip.Left, 0, pane.Clip.Width, HeaderHeight)));
                foreach (var c in Visible(layout.Columns, pane.FirstColumn, pane.LastColumn))
                {
                    double x = X(pane, c), right = X(pane, c + 1);
                    if (c >= _selection.Left && c <= _selection.Right) dc.DrawRectangle(HeaderSelected, null, new Rect(new Point(x, 0), new Point(right, HeaderHeight)));
                    dc.DrawRectangle(line, null, new Rect(right - px, 0, px, HeaderHeight));
                    var text = HeaderText(column: true, c);
                    if (text.Width <= right - x) dc.DrawText(text, new Point((x + right - text.Width) / 2, (HeaderHeight - text.Height) / 2));
                }
                dc.Pop();
            }
            if (pane.Clip.Left == start)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, pane.Clip.Top, left, pane.Clip.Height)));
                foreach (var r in Visible(layout.Rows, pane.FirstRow, pane.LastRow))
                {
                    double y = Y(pane, r), bottom = Y(pane, r + 1);
                    if (r >= _selection.Top && r <= _selection.Bottom) dc.DrawRectangle(HeaderSelected, null, new Rect(new Point(0, y), new Point(left, bottom)));
                    dc.DrawRectangle(line, null, new Rect(0, bottom - px, left, px));
                    var text = HeaderText(column: false, r);
                    // 低い行では数字の上下の空きが切れるだけなので、文字の高さの 7 割までは描く
                    if (text.Height * 0.7 <= bottom - y) dc.DrawText(text, new Point((left - text.Width) / 2, (y + bottom - text.Height) / 2));
                }
                dc.Pop();
            }
        }
        dc.DrawRectangle(line, null, new Rect(0, HeaderHeight - px, ActualWidth, px));
        dc.DrawRectangle(line, null, new Rect(left - px, 0, px, ActualHeight));

        // 左上の角の三角（全体の選択）
        var corner = new StreamGeometry();
        using (var context = corner.Open())
        {
            context.BeginFigure(new Point(left - 4, HeaderHeight - 13), isFilled: true, isClosed: true);
            context.LineTo(new Point(left - 4, HeaderHeight - 4), isStroked: false, isSmoothJoin: false);
            context.LineTo(new Point(left - 13, HeaderHeight - 4), isStroked: false, isSmoothJoin: false);
        }
        corner.Freeze();
        dc.DrawGeometry(line, null, corner);
    }

    private FormattedText HeaderText(bool column, int index)
    {
        if (_headerTexts.TryGetValue((column, index), out var text)) return text;
        if (_headerTexts.Count > 2000) _headerTexts.Clear();
        text = new FormattedText(column ? CellAddress.ColumnName(index) : (index + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, HeaderTypeface, 11.5, HeaderForeground ?? Brushes.Black, PixelsPerDip);
        return _headerTexts[(column, index)] = text;
    }
}
