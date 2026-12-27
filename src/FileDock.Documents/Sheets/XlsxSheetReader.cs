using System.Diagnostics;
using System.Globalization;
using System.Xml;
using FileDock.Documents.Ooxml;

namespace FileDock.Documents.Sheets;

/// <summary>シート 1 枚（xl/worksheets/sheetN.xml と、そこから指す図）を読む。</summary>
internal sealed class XlsxSheetReader(OoxmlPackage package, XlsxStyles styles, List<object> strings, bool date1904, SheetLimits limits, CancellationToken cancellationToken)
{
    // 上限を超えた後も、結合・図の指定（セルの後ろにある）を探してここまでは読み進める
    private static readonly TimeSpan TailBudget = TimeSpan.FromSeconds(2);

    private readonly bool[] _visibleWhenEmpty = [.. styles.Styles.Select(s => s.IsVisibleWhenEmpty)];
    private readonly Dictionary<string, SharedFormula> _shared = [];
    private readonly List<SheetColumns> _columns = [];
    private readonly List<CellRange> _merges = [];
    private readonly List<SheetCell> _cells = [];
    private SheetRow?[] _rows = [];
    private int _lastRow = -1;
    private int _cellCount;
    private int _rowCount;
    private int _columnCount;
    private bool _full;
    private bool _truncated;
    private bool _uncalculated;

    private double? _defaultColumnWidth;
    private int _baseColumnWidth = 8;
    private double? _defaultRowHeight;
    private bool _defaultRowHidden;
    private bool _showGridLines = true;
    private bool _showZeros = true;
    private int _frozenRows;
    private int _frozenColumns;

    public Sheet Read(string name, string part)
    {
        string? drawingId = null;
        using (var reader = package.OpenXml(part) ?? throw new InvalidDataException(part + " が無い"))
        {
            var sawView = false;
            Stopwatch? tail = null;
            while (reader.Read())
            {
                if (_full)
                {
                    tail ??= Stopwatch.StartNew();
                    if (tail.Elapsed > TailBudget) break;
                }
                if (reader.NodeType != XmlNodeType.Element) continue;
                switch (reader.LocalName)
                {
                    case "sheetView" when !sawView:
                        sawView = true;
                        ReadView(reader);
                        break;
                    case "sheetFormatPr":
                        _defaultColumnWidth = Number(reader.GetAttribute("defaultColWidth"));
                        _baseColumnWidth = Math.Clamp(Int(reader.GetAttribute("baseColWidth")) ?? 8, 0, 255);
                        _defaultRowHeight = Number(reader.GetAttribute("defaultRowHeight"));
                        _defaultRowHidden = XmlNames.IsTrue(reader.GetAttribute("zeroHeight"));
                        break;
                    case "col":
                        ReadColumns(reader);
                        break;
                    case "row":
                        ReadRow(reader);
                        break;
                    case "mergeCell":
                        if (_merges.Count < limits.MaxMerges && CellAddress.TryParseRange(reader.GetAttribute("ref"), out var range) && !range.IsSingle) _merges.Add(range);
                        break;
                    case "drawing":
                        drawingId = RelationId(reader);
                        break;
                }
            }
        }

        var relations = package.Relations(part);
        var sheetStyles = ApplyTables(relations.Values.Where(r => r.Type == "table").Select(r => r.Part));
        var images = new List<SheetImage>();
        var hasChart = false;
        if (drawingId is not null && relations.TryGetValue(drawingId, out var drawing))
            hasChart = new XlsxDrawingReader(package, limits, cancellationToken).Read(drawing.Part, images);

        foreach (var image in images)
        {
            // 大きさだけの指定の画像がどのセルまで届くかは描く側で分かる。ここでは角のあるセルまで
            var corner = image.To ?? image.From;
            if (corner is not { } c) continue;
            _rowCount = Math.Max(_rowCount, Math.Min(CellAddress.MaxRows, c.Row + 1));
            _columnCount = Math.Max(_columnCount, Math.Min(CellAddress.MaxColumns, c.Column + 1));
        }
        foreach (var merge in _merges)
        {
            // 列・行の全体の結合で表が端まで広がらないように、左上に中身のあるものだけ数える
            if (merge.Top >= _rowCount || merge.Left >= _columnCount) continue;
            if (merge.Bottom - merge.Top < 1000) _rowCount = Math.Max(_rowCount, merge.Bottom + 1);
            if (merge.Right - merge.Left < 1000) _columnCount = Math.Max(_columnCount, merge.Right + 1);
        }

        Array.Resize(ref _rows, _lastRow + 1);
        return new Sheet(name, sheetStyles, styles.NormalFont, _rows)
        {
            RowCount = _rowCount,
            ColumnCount = _columnCount,
            Columns = _columns,
            DefaultColumnWidth = _defaultColumnWidth,
            BaseColumnWidth = _baseColumnWidth,
            DefaultRowHeight = _defaultRowHeight,
            DefaultRowHidden = _defaultRowHidden,
            Merges = _merges,
            FrozenRows = _frozenRows,
            FrozenColumns = _frozenColumns,
            ShowGridLines = _showGridLines,
            ShowZeros = _showZeros,
            Date1904 = date1904,
            Images = images,
            HasChart = hasChart,
            Truncated = _truncated,
            HasUncalculatedFormula = _uncalculated,
        };
    }

    /// <summary>テーブルの書式（縞・見出しの色など）をセルの書式に重ねる。増えた書式を含む、このシートの書式の表を返す。</summary>
    private IReadOnlyList<CellStyle> ApplyTables(IEnumerable<string> parts)
    {
        List<CellStyle>? result = null;
        foreach (var part in parts)
        {
            if (package.LoadXml(part) is not { } root || !CellAddress.TryParseRange(root.Attr("ref"), out var range)) continue;
            var info = root.Child("tableStyleInfo");
            if (info.Attr("name") is not { } name) continue;
            var style = styles.TableStyles.GetValueOrDefault(name) ?? TableStyle.BuiltIn(name, styles.Palette);
            if (style is null) continue;
            var table = new SheetTable(range, Math.Clamp(Int(root.Attr("headerRowCount")) ?? 1, 0, 1), Math.Clamp(Int(root.Attr("totalsRowCount")) ?? 0, 0, 1), style,
                XmlNames.IsTrue(info.Attr("showFirstColumn")), XmlNames.IsTrue(info.Attr("showLastColumn")),
                XmlNames.IsTrue(info.Attr("showRowStripes")), XmlNames.IsTrue(info.Attr("showColumnStripes")));
            ApplyTable(table, result ??= [.. styles.Styles]);
        }
        return result ?? styles.Styles;
    }

    private void ApplyTable(SheetTable table, List<CellStyle> sheetStyles)
    {
        var known = new Dictionary<(int Style, TableFormat Format), int>();
        // 空の行が下まで続くテーブルで、セルを作り過ぎない
        var last = Math.Min(table.Range.Bottom, _lastRow);
        for (var row = table.Range.Top; row <= last; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = _rows[row];
            var cells = new List<SheetCell>(data?.CellArray ?? []);
            var at = data?.IndexFrom(table.Range.Left) ?? 0;
            for (var column = table.Range.Left; column <= table.Range.Right; column++, at++)
            {
                if (at >= cells.Count || cells[at].Column != column)
                {
                    if (_cellCount >= limits.MaxCells) return;
                    _cellCount++;
                    cells.Insert(at, new SheetCell(column, data is { Style: >= 0 } ? data.Style : 0, CellKind.Empty));
                }
                var cell = cells[at];
                var key = ((uint)cell.Style < (uint)styles.Styles.Count ? cell.Style : 0, table.FormatAt(row, column));
                if (!known.TryGetValue(key, out var index))
                {
                    known[key] = index = sheetStyles.Count;
                    sheetStyles.Add(SheetTable.Apply(styles.Styles[key.Item1], key.Item2));
                }
                cells[at] = cell.WithStyle(index);
            }
            _rows[row] = new SheetRow(data?.Height, data?.Hidden ?? _defaultRowHidden, data?.Style ?? -1, [.. cells]);
        }
        _rowCount = Math.Max(_rowCount, last + 1);
        _columnCount = Math.Max(_columnCount, table.Range.Right + 1);
    }

    private void ReadView(XmlReader reader)
    {
        _showGridLines = reader.GetAttribute("showGridLines") is not ("0" or "false");
        _showZeros = reader.GetAttribute("showZeros") is not ("0" or "false");
        CellAddress.TryParse(reader.GetAttribute("topLeftCell"), out var top, out var left);
        if (reader.IsEmptyElement) return;
        var depth = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "pane") continue;
            if (reader.GetAttribute("state") is not ("frozen" or "frozenSplit")) continue;
            // 途中まで送ってから固定した表では、固定の数は画面の左上の行・列から数える
            if (Number(reader.GetAttribute("ySplit")) is > 0 and < CellAddress.MaxRows and var y) _frozenRows = Math.Max(0, top) + (int)y;
            if (Number(reader.GetAttribute("xSplit")) is > 0 and < CellAddress.MaxColumns and var x) _frozenColumns = Math.Max(0, left) + (int)x;
        }
    }

    private void ReadColumns(XmlReader reader)
    {
        if (_columns.Count >= CellAddress.MaxColumns) return;
        if (Int(reader.GetAttribute("min")) is not (>= 1 and <= CellAddress.MaxColumns and var min)) return;
        var max = Math.Clamp(Int(reader.GetAttribute("max")) ?? min, min, CellAddress.MaxColumns);
        _columns.Add(new SheetColumns(min - 1, max - 1, Number(reader.GetAttribute("width")), XmlNames.IsTrue(reader.GetAttribute("hidden")), Int(reader.GetAttribute("style")) ?? -1));
    }

    private void ReadRow(XmlReader reader)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var row = Int(reader.GetAttribute("r")) is >= 1 and <= CellAddress.MaxRows and var r ? r - 1 : _lastRow + 1;
        if (row >= limits.MaxRows || _cellCount >= limits.MaxCells) _full = true;
        var height = Number(reader.GetAttribute("ht"));
        var hidden = XmlNames.IsTrue(reader.GetAttribute("hidden"));
        var style = XmlNames.IsTrue(reader.GetAttribute("customFormat")) ? Int(reader.GetAttribute("s")) ?? -1 : -1;

        _cells.Clear();
        var ordered = true;
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            var next = 0;
            while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "c") continue;
                var cell = ReadCell(reader, row, next);
                next = cell.Column + 1;
                if (_full)
                {
                    // 書式だけの行が下まで続くファイルは、途中までとは言わない
                    if (cell.Kind != CellKind.Empty) _truncated = true;
                    continue;
                }
                if (cell.Column >= CellAddress.MaxColumns) continue;
                if (_cells.Count > 0 && cell.Column <= _cells[^1].Column) ordered = false;
                _cells.Add(cell);
                if (++_cellCount >= limits.MaxCells) _full = true;
                if (cell.Kind != CellKind.Empty || ((uint)cell.Style < (uint)_visibleWhenEmpty.Length && _visibleWhenEmpty[cell.Style]))
                {
                    _rowCount = Math.Max(_rowCount, row + 1);
                    _columnCount = Math.Max(_columnCount, cell.Column + 1);
                }
            }
        }
        if (row >= limits.MaxRows || (_full && _cells.Count == 0)) return;

        if (row >= _rows.Length) Array.Resize(ref _rows, Math.Max(row + 1, Math.Min(limits.MaxRows, _rows.Length * 2 + 64)));
        if (_rows[row] is { } existing)
        {
            _cells.InsertRange(0, existing.CellArray);
            ordered = false;
        }
        var cells = ordered ? [.. _cells] : _cells.GroupBy(c => c.Column).Select(g => g.Last()).OrderBy(c => c.Column).ToArray();
        _rows[row] = new SheetRow(height, hidden, style, cells);
        _lastRow = Math.Max(_lastRow, row);
    }

    private SheetCell ReadCell(XmlReader reader, int row, int fallbackColumn)
    {
        var column = CellAddress.TryParse(reader.GetAttribute("r"), out _, out var c) ? c : fallbackColumn;
        var style = Int(reader.GetAttribute("s")) ?? 0;
        var type = reader.GetAttribute("t");
        if (reader.IsEmptyElement) return new SheetCell(column, style, CellKind.Empty);

        string? value = null;
        object? inline = null;
        object? formula = null;
        var depth = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            switch (reader.LocalName)
            {
                case "v":
                    value = XlsxReader.ReadText(reader, limits.MaxCellText);
                    break;
                case "is":
                    inline = XlsxReader.ReadStringItem(reader, styles.Palette, limits.MaxCellText);
                    break;
                case "f":
                    formula = ReadFormula(reader, row, column);
                    break;
            }
        }
        if (value is null && inline is null)
        {
            if (formula is not null) _uncalculated = true;
            return new SheetCell(column, style, CellKind.Empty, formula: formula);
        }
        switch (type)
        {
            case "s":
                var text = Int(value) is >= 0 and var i && i < strings.Count ? strings[i] : string.Empty;
                return new SheetCell(column, style, CellKind.Text, content: text, formula: formula);
            case "inlineStr":
                return new SheetCell(column, style, CellKind.Text, content: inline ?? value, formula: formula);
            case "str":
                return new SheetCell(column, style, CellKind.Text, content: XlsxReader.Unescape(value ?? ""), formula: formula);
            case "b":
                return new SheetCell(column, style, CellKind.Boolean, XmlNames.IsTrue(value) ? 1 : 0, formula: formula);
            case "e":
                return new SheetCell(column, style, CellKind.Error, content: value, formula: formula);
            case "d":
                if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    return new SheetCell(column, style, CellKind.Number, date.ToOADate() - (date1904 ? 1462 : 0), formula: formula);
                break;
            default:
                if (Number(value) is { } number) return new SheetCell(column, style, CellKind.Number, number, formula: formula);
                break;
        }
        return string.IsNullOrEmpty(value) ? new SheetCell(column, style, CellKind.Empty, formula: formula) : new SheetCell(column, style, CellKind.Text, content: value, formula: formula);
    }

    private object? ReadFormula(XmlReader reader, int row, int column)
    {
        var shared = reader.GetAttribute("t") == "shared" ? reader.GetAttribute("si") : null;
        var text = XlsxReader.ReadText(reader, limits.MaxCellText);
        if (shared is null) return text.Length == 0 ? null : text;
        if (text.Length > 0) _shared[shared] = new SharedFormula(text, row, column);
        return _shared.GetValueOrDefault(shared);
    }

    private static string? RelationId(XmlReader reader)
    {
        while (reader.MoveToNextAttribute())
        {
            if (reader.LocalName == "id" && reader.NamespaceURI.Length > 0) return reader.Value;
        }
        return null;
    }

    private static int? Int(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
