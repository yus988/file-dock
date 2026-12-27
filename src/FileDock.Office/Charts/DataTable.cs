using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Documents.Sheets;

namespace FileDock.Office.Charts;

/// <summary>軸の下に付く、値の表（c:dTable）。項目の軸の文字の代わりになる。</summary>
internal sealed class DataTable
{
    private const int MaxCells = 5000;

    private readonly ChartContext _context;
    private readonly XElement _xml;
    private readonly List<(ChartText Name, LegendKey? Key, List<ChartText> Values)> _rows = [];
    private readonly IReadOnlyList<string> _names;
    private readonly Text.CharStyle _style;
    private readonly double _rowHeight, _keyWidth;
    private Rect _area;

    public DataTable(ChartContext context, XElement xml, IReadOnlyList<ChartSeries> series, IReadOnlyList<string> names, IReadOnlyList<(string Name, LegendKey Key)> entries)
    {
        (_context, _xml, _names) = (context, xml, names);
        _style = context.TextStyle(false, 1, xml);
        _rowHeight = ChartText.LineHeight(_style) + 0.41 * _style.Size;
        _keyWidth = ChartReader.Flag(xml, "showKeys", false) ? 1.15 * _style.Size : 0.35 * _style.Size;
        var rows = Math.Min(series.Count, MaxCells / Math.Max(1, names.Count));
        for (var i = 0; i < rows; i++)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var format = NumberFormat.Parse(series[i].Format);
            var key = entries.FirstOrDefault(e => e.Name == series[i].Name).Key;
            _rows.Add((ChartText.Create(series[i].Name, _style, context.Size.Width * 0.25), key,
                [.. Enumerable.Range(0, names.Count).Select(k => ChartText.Create(double.IsFinite(series[i].Value(k)) ? format.Format(series[i].Value(k), context.Data.Date1904).Text.Trim() : "", _style))]));
        }
    }

    public double Height => (_rows.Count + 1) * _rowHeight;

    public double HeaderWidth => _rows.Select(r => r.Name.Width).DefaultIfEmpty(0).Max() + _keyWidth + 0.25 * _style.Size;

    public void Arrange(Rect inner) => _area = inner;

    public void Draw(DrawingContext dc)
    {
        var pen = _context.Pen([_xml.Child("spPr")], _context.SoftLine);
        double left = _area.X - HeaderWidth, top = _area.Bottom, slot = _area.Width / Math.Max(1, _names.Count);
        bool horizontal = ChartReader.Flag(_xml, "showHorzBorder", false), vertical = ChartReader.Flag(_xml, "showVertBorder", false), outline = ChartReader.Flag(_xml, "showOutline", false);
        void Line(double x1, double y1, double x2, double y2)
        {
            if (pen is not null) dc.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
        }
        for (var row = 0; row <= _rows.Count + 1; row++)
        {
            var last = row == _rows.Count + 1;
            if (row == 0 ? outline : last ? outline : horizontal) Line(row == 0 ? _area.X : left, top + row * _rowHeight, _area.Right, top + row * _rowHeight);
        }
        for (var column = 0; column <= _names.Count; column++)
            if (column == 0 || column == _names.Count ? outline : vertical) Line(_area.X + column * slot, top, _area.X + column * slot, top + Height);
        if (outline) Line(left, top + _rowHeight, left, top + Height);
        for (var column = 0; column < _names.Count; column++)
            ChartText.Create(_names[column], _style, Math.Max(_style.Size, slot)).DrawCentered(dc, new Point(_area.X + (column + 0.5) * slot, top + _rowHeight / 2));
        for (var row = 0; row < _rows.Count; row++)
        {
            var (name, key, values) = _rows[row];
            var middle = top + (row + 1.5) * _rowHeight;
            var size = 0.55 * _style.Size;
            if (_keyWidth > _style.Size) key?.Draw(dc, new Rect(left + 0.35 * _style.Size, middle - size / 2, size, size));
            name.DrawLeft(dc, new Point(left + _keyWidth, middle - name.Height / 2));
            for (var column = 0; column < values.Count; column++) values[column].DrawCentered(dc, new Point(_area.X + (column + 0.5) * slot, middle));
        }
    }
}
