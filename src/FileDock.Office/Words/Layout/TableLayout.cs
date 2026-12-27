using System.Windows;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>組み終えた表の寸法。Edges は列の境目（表の左端から）。行の高さは、上の罫線の分を含まない。</summary>
internal sealed class TableLayout
{
    private readonly TableBlock _table;
    private readonly CellMargins _margins;
    private readonly Dictionary<TableCell, Frame> _frames = [];
    private readonly Dictionary<(int Row, int Column), int> _merges = [];
    private readonly BorderLine?[,] _horizontal;
    private readonly BorderLine?[,] _vertical;

    public TableLayout(WordDocument document, TableBlock table, double available, FieldValues fields, Func<ParagraphBlock, (double Word, double Line)> measure)
    {
        _table = table;
        Available = available;
        Fields = fields;
        _margins = CellMargins.Over(new CellMargins(0, Units.Twip(108), 0, Units.Twip(108)), table.Format.Margins);
        var widths = TableColumns.Resolve(table, available, document.CompatibilityMode < 15 ? _margins.Left!.Value + _margins.Right!.Value : 0, c => (Margin(c).Left!.Value, Margin(c).Right!.Value), (c, margin) => Extent(c, margin, measure));
        Edges = new double[widths.Length + 1];
        // セルの間を空けた表は、外側の線の内側に、空きとセルが交互に並ぶ
        if (Spacing > 0) Edges[0] = table.Format.Borders?.Left?.Width ?? 0;
        for (var i = 0; i < widths.Length; i++) Edges[i + 1] = Edges[i] + widths[i] + Spacing;

        FindMerges();
        (_horizontal, _vertical) = ResolveBorders();
        TopLines = new double[table.Rows.Count + 1];
        for (var r = 0; r <= table.Rows.Count; r++)
            for (var c = 0; c < table.Columns && (Spacing <= 0 || r == 0 || r == table.Rows.Count); c++) TopLines[r] = Math.Max(TopLines[r], _horizontal[r, c]?.Width ?? 0);
        Heights = new double[table.Rows.Count];
        MeasureRows(document);
    }

    public double Available { get; }

    public FieldValues Fields { get; }

    public double[] Edges { get; }

    public double Width => Edges[^1] + (Spacing > 0 ? Spacing + (_table.Format.Borders?.Right?.Width ?? 0) : 0);

    /// <summary>行の上の罫線の太さ（最後の 1 つは、表の下の線）。</summary>
    public double[] TopLines { get; }

    public double[] Heights { get; }

    public Frame FrameOf(TableCell cell) => _frames[cell];

    /// <summary>縦の結合の終わりの行。結合していなければ、その行。</summary>
    public int LastRowOf(int row, TableCell cell) => _merges.GetValueOrDefault((row, cell.Column), row);

    public BorderLine? Horizontal(int row, int column) => _horizontal[row, column];

    public BorderLine? Vertical(int row, int edge) => _vertical[row, edge];

    /// <summary>セルの余白。上下は、行の中でいちばん大きいものに揃う。</summary>
    public CellMargins Margin(TableCell cell) => CellMargins.Over(_margins, cell.Format.Margins);

    public double TopMargin(int row) => _table.Rows[row].Cells.Select(c => Margin(c).Top!.Value).DefaultIfEmpty().Max();

    public double BottomMargin(int row) => _table.Rows[row].Cells.Select(c => Margin(c).Bottom!.Value).DefaultIfEmpty().Max();

    public double CellWidth(TableCell cell) => Edges[Math.Min(cell.Column + cell.Span, Edges.Length - 1)] - Edges[cell.Column] - Spacing;

    public double InnerWidth(TableCell cell) => Math.Max(4, CellWidth(cell) - Margin(cell).Left!.Value - Margin(cell).Right!.Value - (Spacing > 0 ? OwnLines(cell).Left + OwnLines(cell).Right : 0));

    /// <summary>セルの間の空き（両側のセルの指定を合わせた、実際の幅）。</summary>
    public double Spacing => (_table.Format.CellSpacing ?? 0) * 2;

    /// <summary>セルの間を空けた表の、セルを囲む線の太さ。</summary>
    public Thickness OwnLines(TableCell cell)
    {
        var own = OwnBorders(cell);
        return new Thickness(own.Left?.Width ?? 0, own.Top?.Width ?? 0, own.Right?.Width ?? 0, own.Bottom?.Width ?? 0);
    }

    public Borders OwnBorders(TableCell cell)
    {
        Borders? own = cell.Format.Borders, table = _table.Format.Borders;
        return new Borders(own?.Top ?? table?.InsideH, own?.Left ?? table?.InsideV, own?.Bottom ?? table?.InsideH, own?.Right ?? table?.InsideV);
    }

    /// <summary>縦に結合したセルの途中でページが替わるときに引く線。</summary>
    public BorderLine? MergeBreak(int index, int column)
    {
        if (index <= 0 || index >= _table.Rows.Count || _table.Rows[index].Cells.FirstOrDefault(c => c.Column <= column && column < c.Column + c.Span) is not { Continues: true } cell) return null;
        return cell.Format.Borders?.Bottom ?? _table.Format.Borders?.Bottom;
    }

    public static bool IsSideways(TableCell cell) => cell.Format.TextDirection is "tbRl" or "btLr" or "tbRlV" or "rl" or "lr";

    private static (double, double) Extent(TableCell cell, double margin, Func<ParagraphBlock, (double Word, double Line)> measure)
    {
        double word = 0, line = 0;
        if (IsSideways(cell)) return (margin + 16, margin + 16);
        foreach (var block in cell.Blocks)
        {
            if (block is ParagraphBlock paragraph)
            {
                var (w, l) = measure(paragraph);
                if (l <= 0) continue; // 空の段落は、字下げがあっても列を広げない
                var indent = Math.Max(0, paragraph.Left) + Math.Max(0, paragraph.Right);
                word = Math.Max(word, w + indent);
                line = Math.Max(line, l + indent + Math.Max(0, paragraph.FirstLine));
            }
            else if (block is TableBlock inner)
            {
                var width = inner.Format.Width is { Kind: WidthKind.Fixed } fixedWidth ? fixedWidth.Value : inner.Grid.Sum();
                (word, line) = (Math.Max(word, width), Math.Max(line, width));
            }
        }
        return (word + margin, line + margin);
    }

    private void FindMerges()
    {
        for (var r = 0; r < _table.Rows.Count; r++)
        {
            foreach (var cell in _table.Rows[r].Cells)
            {
                if (cell.Continues) continue;
                var last = r;
                while (last + 1 < _table.Rows.Count && _table.Rows[last + 1].Cells.Any(c => c.Continues && c.Column == cell.Column)) last++;
                if (last > r) _merges[(r, cell.Column)] = last;
            }
        }
    }

    // ---- 行の高さ ----

    private void MeasureRows(WordDocument document)
    {
        var merged = new List<(int Row, int Last, double Height)>();
        for (var r = 0; r < _table.Rows.Count; r++)
        {
            document.Cancellation.ThrowIfCancellationRequested();
            var row = _table.Rows[r];
            double top = TopMargin(r), bottom = BottomMargin(r), height = 0;
            foreach (var cell in row.Cells)
            {
                if (cell.Continues) continue;
                // 縦書きのセルは行を高くしない（1 行分だけ）。中の行の長さは、行の高さが決まってから決まる
                var needed = IsSideways(cell)
                    ? cell.Blocks.OfType<ParagraphBlock>().FirstOrDefault() is { } first ? LineMetrics.Measure([], first, [], 0).Height : 0
                    : (_frames[cell] = FrameLayout.Create(document, cell.Blocks, InnerWidth(cell), fields: Fields, isCell: true)).Height;
                var last = LastRowOf(r, cell);
                if (last == r) height = Math.Max(height, needed);
                else merged.Add((r, last, needed));
            }
            // 結合したセルだけの行にも、空の 1 行分の高さがある
            height += top + bottom + Frame(r);
            // 「最小」の高さは、上下の余白を含まない。「固定」は、上の罫線まで含む
            Heights[r] = row.Height is not { } specified ? height : row.IsExact ? Math.Max(0.5, specified - TopLines[r]) : Math.Max(height, specified + top + bottom);
        }
        // 結合したセルの中身が長ければ、最後の行を伸ばす
        foreach (var (row, last, needed) in merged)
        {
            var have = -TopMargin(row) - BottomMargin(last);
            for (var i = row; i <= last; i++) have += Heights[i] + (i > row ? TopLines[i] : 0);
            if (needed > have && !_table.Rows[last].IsExact) Heights[last] += needed - have;
        }
        for (var r = 0; r < _table.Rows.Count; r++)
        {
            foreach (var cell in _table.Rows[r].Cells.Where(c => !c.Continues && IsSideways(c)))
            {
                var last = LastRowOf(r, cell);
                var length = -TopMargin(r) - BottomMargin(last);
                for (var i = r; i <= last; i++) length += Heights[i] + (i > r ? TopLines[i] : 0);
                _frames[cell] = FrameLayout.Create(document, cell.Blocks, Math.Max(8, length), cell.Format.TextDirection == "tbRlV", fields: Fields, isCell: true);
            }
        }
    }

    /// <summary>セルの間を空けた表の行の、空きと、セルを囲む線の分。</summary>
    private double Frame(int row)
    {
        if (Spacing <= 0) return 0;
        var lines = _table.Rows[row].Cells.Select(c => OwnLines(c)).ToList();
        return Spacing * (row == _table.Rows.Count - 1 ? 2 : 1) + lines.Select(l => l.Top).DefaultIfEmpty().Max() + lines.Select(l => l.Bottom).DefaultIfEmpty().Max();
    }

    // ---- 罫線 ----

    private (BorderLine?[,], BorderLine?[,]) ResolveBorders()
    {
        int rows = _table.Rows.Count, columns = _table.Columns;
        var horizontal = new BorderLine?[rows + 1, columns];
        var vertical = new BorderLine?[rows, columns + 1];
        var owners = new TableCell?[rows, columns];
        for (var r = 0; r < rows; r++)
            foreach (var cell in _table.Rows[r].Cells)
                for (var c = cell.Column; c < Math.Min(columns, cell.Column + cell.Span); c++) owners[r, c] = cell;

        for (var r = 0; r <= rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                TableCell? above = r > 0 ? owners[r - 1, c] : null, below = r < rows ? owners[r, c] : null;
                if (below is { Continues: true }) continue; // 結合の中には線が無い
                var table = Lines(Math.Min(r, rows - 1));
                var outer = above is null || below is null;
                horizontal[r, c] = above is null && below is null ? null
                    : Choose(above?.Format.Borders?.Bottom, below?.Format.Borders?.Top, outer ? above is null ? table?.Top : table?.Bottom : table?.InsideH);
            }
        }
        for (var r = 0; r < rows; r++)
        {
            var table = Lines(r);
            for (var c = 0; c <= columns; c++)
            {
                TableCell? left = c > 0 ? owners[r, c - 1] : null, right = c < columns ? owners[r, c] : null;
                if (left is not null && ReferenceEquals(left, right) || left is null && right is null) continue;
                vertical[r, c] = Choose(left?.Format.Borders?.Right, right?.Format.Borders?.Left, left is null ? table?.Left : right is null ? table?.Right : table?.InsideV);
            }
        }
        return (horizontal, vertical);

        Borders? Lines(int row) => Borders.Over(_table.Format.Borders, _table.Rows[row].Borders);

        // セルに書いてある線が、表の線より優先。両方のセルに書いてあれば太い方
        static BorderLine? Choose(BorderLine? a, BorderLine? b, BorderLine? table) => a is null && b is null ? table : BorderLine.Stronger(a, b);
    }
}
