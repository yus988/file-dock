using System.Windows;
using System.Windows.Input;
using MiruDock.Documents.Sheets;

namespace MiruDock.App.Views.Sheets;

// セルの選択（クリック・ドラッグ、見出しで行・列、左上の角で全体）
internal sealed partial class SheetGrid
{
    private enum DragKind { None, Cells, Rows, Columns }

    private DragKind _dragging;
    private (int Row, int Column) _anchor;
    private CellRange _selection;

    /// <summary>選んでいる範囲（行・列の全体は、Excel の端まで）。</summary>
    public CellRange Selection => _selection;

    /// <summary>選び始めたセル（上端の帯に中身を出す）。</summary>
    public (int Row, int Column) ActiveCell => _anchor;

    private void ResetSelection()
    {
        _anchor = default;
        _selection = _layout is null ? default : SheetSelection.ExpandToMerges(_layout.Sheet.Merges, default);
    }

    public void SelectAll()
    {
        if (_layout is null) return;
        Select((0, 0), new CellRange(0, 0, CellAddress.MaxRows - 1, CellAddress.MaxColumns - 1));
    }

    public void Select((int Row, int Column) anchor, CellRange range)
    {
        if (_layout is null || (anchor == _anchor && range == _selection)) return;
        _anchor = anchor;
        _selection = range;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    /// <summary>anchor から row・column までの範囲を選ぶ（結合したセルは丸ごと）。</summary>
    public void SelectCells((int Row, int Column) anchor, int row, int column)
    {
        if (_layout is null) return;
        var range = SheetSelection.ExpandToMerges(_layout.Sheet.Merges, CellRange.Between(anchor.Row, anchor.Column, row, column));
        // 結合したセルの中を押した時は、中身を持つ左上のセルを選んだことにする
        foreach (var merge in _layout.Sheet.Merges)
        {
            if (!merge.Contains(anchor.Row, anchor.Column)) continue;
            anchor = (merge.Top, merge.Left);
            break;
        }
        Select(anchor, range);
    }

    public void SelectRows(int from, int to) => Select((from, 0), new CellRange(Math.Min(from, to), 0, Math.Max(from, to), CellAddress.MaxColumns - 1));

    public void SelectColumns(int from, int to) => Select((0, from), new CellRange(0, Math.Min(from, to), CellAddress.MaxRows - 1, Math.Max(from, to)));

    /// <summary>この位置（この要素の座標）の行と列。見出しの上なら、その向きの番号は見えている先頭。</summary>
    internal (int Row, int Column) HitTest(Point point)
    {
        if (_layout is null) return default;
        var frozen = FrozenSize;
        var x = Math.Max(0, point.X - PaperLeft);
        var y = Math.Max(0, point.Y - PaperTop);
        if (x >= frozen.Width) x += _offset.X;
        if (y >= frozen.Height) y += _offset.Y;
        return (_layout.Rows.IndexAt(y / _zoom), _layout.Columns.IndexAt(x / _zoom));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_layout is null) return;
        var extend = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var point = e.GetPosition(this);
        var (row, column) = HitTest(point);
        var onColumnHeader = point.Y < PaperTop;
        var onRowHeader = point.X < PaperLeft;
        if (onColumnHeader && onRowHeader)
        {
            SelectAll();
        }
        else if (onColumnHeader)
        {
            SelectColumns(extend ? _anchor.Column : column, column);
            _dragging = DragKind.Columns;
        }
        else if (onRowHeader)
        {
            SelectRows(extend ? _anchor.Row : row, row);
            _dragging = DragKind.Rows;
        }
        else
        {
            SelectCells(extend ? _anchor : (row, column), row, column);
            _dragging = DragKind.Cells;
        }
        if (_dragging != DragKind.None && !CaptureMouse()) _dragging = DragKind.None;
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Focus();
        if (_layout is null) return;
        // 選んだ範囲の外を右クリックしたら、そのセルを選び直す（メニューの「コピー」の対象が見た目と合うように）
        var point = e.GetPosition(this);
        var (row, column) = HitTest(point);
        if (point.X >= PaperLeft && point.Y >= PaperTop && !_selection.Contains(row, column)) SelectCells((row, column), row, column);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging == DragKind.None || _layout is null) return;
        var point = e.GetPosition(this);
        // 外へ出たらその方向へ送る
        var next = _offset;
        var frozen = FrozenSize;
        if (_dragging != DragKind.Columns)
        {
            if (point.Y > ActualHeight) next.Y += 20 * _zoom;
            else if (point.Y < PaperTop + frozen.Height && _offset.Y > 0 && _anchor.Row >= EffectiveFrozen.Rows) next.Y -= 20 * _zoom;
        }
        if (_dragging != DragKind.Rows)
        {
            if (point.X > ActualWidth) next.X += 40 * _zoom;
            else if (point.X < PaperLeft + frozen.Width && _offset.X > 0 && _anchor.Column >= EffectiveFrozen.Columns) next.X -= 40 * _zoom;
        }
        Offset = next;
        var (row, column) = HitTest(new Point(Math.Min(point.X, ActualWidth - 1), Math.Min(point.Y, ActualHeight - 1)));
        switch (_dragging)
        {
            case DragKind.Cells:
                SelectCells(_anchor, row, column);
                break;
            case DragKind.Rows:
                SelectRows(_anchor.Row, row);
                break;
            case DragKind.Columns:
                SelectColumns(_anchor.Column, column);
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging == DragKind.None) return;
        _dragging = DragKind.None;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = DragKind.None;
    }
}
