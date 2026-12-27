using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Charts;

/// <summary>凡例の印。塗りの四角か、線（マーカー付き）。</summary>
internal sealed record LegendKey(Brush? Fill, Pen? Line, bool IsLine, MarkerStyle? Marker = null, bool Round = false)
{
    /// <summary>bounds は印の場所（四角なら正方形、線なら横長）。</summary>
    public void Draw(DrawingContext dc, Rect bounds)
    {
        if (!IsLine)
        {
            if (Round) dc.DrawEllipse(Fill, Line, new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), bounds.Height / 2, bounds.Height / 2);
            else dc.DrawRectangle(Fill, Line, bounds);
            return;
        }
        var middle = bounds.Y + bounds.Height / 2;
        if (Line is not null) dc.DrawLine(Line, new Point(bounds.X, middle), new Point(bounds.Right, middle));
        Marker?.Draw(dc, new Point(bounds.X + bounds.Width / 2, middle), Units.Point(7));
    }
}

/// <summary>凡例。場所を決めて、残りの範囲を返す。大きさの割合は PowerPoint の出力から読んだ値で、文字の大きさに比例する。</summary>
internal sealed class LegendPainter
{
    private const double KeySize = 0.55, LineKey = 1.92, KeyOffset = 0.8, LineOffset = 2.13;

    private readonly List<(LegendKey Key, ChartText Text)> _entries = [];
    private readonly List<Point> _places = [];
    private readonly ChartContext _context;
    private readonly XElement _legend;
    private readonly double _font, _lineHeight, _keyWidth, _offset;
    private Rect _box;

    private LegendPainter(ChartContext context, XElement legend, IEnumerable<(string Name, LegendKey Key)> entries)
    {
        (_context, _legend) = (context, legend);
        var style = context.TextStyle(false, 1, legend);
        _font = style.Size;
        _lineHeight = ChartText.LineHeight(style);
        var list = entries.Take(500).ToList();
        // 線の印が 1 つでもあれば、四角の印も同じ幅にする
        var wide = list.Any(e => e.Key is { IsLine: true, Line: not null });
        (_keyWidth, _offset) = wide ? (LineKey * _font, LineOffset * _font) : (KeySize * _font, KeyOffset * _font);
        var width = context.Size.Width * (Position is "t" or "b" ? 0.85 : 0.3);
        foreach (var (name, key) in list) _entries.Add((key, ChartText.Create(name, style, width)));
    }

    private string Position => _legend.Child("legendPos").Attr("val") ?? "r";

    /// <summary>場所を決める。凡例が無ければ null。area は表題を除いた範囲で、凡例の分だけ狭める。</summary>
    public static LegendPainter? Arrange(ChartContext context, IReadOnlyList<(string Name, LegendKey Key)> entries, ref Rect area)
    {
        if (context.Data.Chart.Child("legend") is not { } legend || entries.Count == 0) return null;
        var painter = new LegendPainter(context, legend, entries);
        var rest = area;
        painter.Place(ref rest);
        // 重ねる指定なら、描く場所は狭めない
        if (!ChartReader.Flag(legend, "overlay", false)) area = rest;
        return painter;
    }

    private void Place(ref Rect area)
    {
        double text = _entries.Max(e => e.Text.Width), pitch = _entries.Max(e => e.Text.LineCount) * 1.22 * _font + Units.Point(5.85);
        double cell = _offset + text * 1.193 + 0.35 * _font, width = _offset + text;
        var manual = ChartContext.Manual(_legend);
        if (manual is { X: { } x, Y: { } y })
        {
            var size = _context.Size;
            double w = (manual.Value.W ?? 0) * size.Width, h = (manual.Value.H ?? 0) * size.Height;
            if (w <= 0) w = width + _font;
            if (h <= 0) h = pitch * _entries.Count;
            _box = new Rect(x * size.Width, y * size.Height, w, h);
            Fill(_box, Math.Max(1, (int)((w + 0.2 * text) / cell)), cell, null);
            return;
        }
        var edge = Units.Point(6.5);
        switch (Position)
        {
            case "t" or "b":
            {
                var columns = Math.Clamp((int)(_context.Size.Width * 0.95 / cell), 1, _entries.Count);
                if (columns == 1) cell = width;
                var rows = (_entries.Count + columns - 1) / columns;
                // 縦は、グラフの半分まで
                rows = Math.Clamp((int)(_context.Size.Height * 0.5 / pitch), 1, rows);
                var height = rows == 1 ? _lineHeight : rows * pitch;
                var used = height + Units.Point(8.1);
                var top = Position == "t" ? area.Y + edge : area.Bottom - edge - height;
                _box = new Rect((_context.Size.Width - columns * cell) / 2, top, columns * cell, height);
                Fill(_box, columns, cell, height / rows);
                area = Position == "t" ? new Rect(area.X, area.Y + used, area.Width, Math.Max(0, area.Height - used)) : area with { Height = Math.Max(0, area.Height - used) };
                break;
            }
            default:
            {
                var rows = Math.Clamp((int)((area.Height - Units.Point(22)) / pitch), 1, _entries.Count);
                var left = Position == "l" ? Units.Point(11) : _context.Size.Width - Units.Point(10.2) - width;
                var middle = area.Y + area.Height / 2 + (area.Y > 0 ? Units.Point(0.8) : 0);
                var top = Position == "tr" ? area.Y + Units.Point(11) : middle - rows * pitch / 2;
                _box = new Rect(left, top, width, rows * pitch);
                Fill(_box, 1, cell, pitch);
                if (Position == "l") area = new Rect(left + width + Units.Point(4.2), area.Y, Math.Max(0, area.Right - left - width - Units.Point(4.2)), area.Height);
                else area = area with { Width = Math.Max(0, left - Units.Point(5) - area.X) };
                break;
            }
        }
    }

    /// <summary>box の中に columns 列で並べる。入らない分は出さない（PowerPoint と同じ）。</summary>
    private void Fill(Rect box, int columns, double cell, double? pitch)
    {
        columns = Math.Clamp(columns, 1, _entries.Count);
        var rows = (_entries.Count + columns - 1) / columns;
        var step = pitch ?? Math.Max(_lineHeight * 0.8, box.Height / rows);
        var visible = Math.Max(1, (int)(box.Height / step + 0.01));
        var column = pitch is null && columns > 1 ? box.Width / columns : cell;
        for (var i = 0; i < _entries.Count && i / columns < visible; i++)
            _places.Add(new Point(box.X + i % columns * column + (columns > 1 ? 0.64 * _font : 0), box.Y + (i / columns + 0.5) * step));
    }

    public void Draw(DrawingContext dc)
    {
        _context.Box(dc, _legend.Child("spPr"), null, null, _box);
        for (var i = 0; i < _places.Count; i++)
        {
            var (key, text) = _entries[i];
            var at = _places[i];
            // 折り返した名前では、印は 1 行目に付ける
            var first = at.Y - text.Height / 2 + text.Height / text.LineCount / 2;
            var size = KeySize * _font;
            key.Draw(dc, new Rect(at.X, first - size / 2, _keyWidth, size));
            text.DrawLeft(dc, new Point(at.X + _offset, at.Y - text.Height / 2));
        }
    }
}
