using System.Windows;
using System.Windows.Media;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Figures;

/// <summary>文字と一緒に流れる図。margin は、影などのために空ける分。</summary>
internal sealed class InlineVisual(Visual visual, double width, double height, Thickness margin = default) : IInlineObject
{
    public Visual Visual => visual;

    public double Width => width + margin.Left + margin.Right;

    public double Ascent => height + margin.Top + margin.Bottom;

    public double Descent => 0;

    public void Draw(DrawingContext dc, Point origin) => visual.Paint(dc, new Rect(origin.X + margin.Left, origin.Y - height - margin.Bottom, width, height));
}

/// <summary>1 行に組んだ小さな文字の並び（番号・ルビ用）。</summary>
internal sealed class SmallLine
{
    private readonly IReadOnlyList<Inline> _inlines;
    private readonly TextLine _line;

    public SmallLine(IReadOnlyList<Inline> inlines)
    {
        _inlines = inlines;
        _line = new LineBreaker(TextShaper.Shape(inlines, new ShapingOptions()), TabStops.Default).Next(0, 100_000);
        foreach (var run in _line.Runs())
        {
            if (run.UsesEastAsian) Include(TextShaper.EastAsianFace(run.Style), run.Style);
            if (run.UsesLatin) Include(TextShaper.LatinFace(run.Style), run.Style);
        }

        void Include(FontFace face, CharStyle style) => (Ascent, Descent) = (Math.Max(Ascent, face.Ascent * style.GlyphSize), Math.Max(Descent, face.Descent * style.GlyphSize));
    }

    public double Width => _line.Width;

    public double Ascent { get; private set; }

    public double Descent { get; private set; }

    public void Spread(double width) => _line.Justify(width, everywhere: true);

    public void Draw(DrawingContext dc, double x, double baseline) => _line.Draw(dc, _inlines, x, baseline, baseline - Ascent, baseline + Descent);
}

/// <summary>字下げの位置に右端（shift = 1）か中央（0.5）を揃える番号。幅は持たない。</summary>
internal sealed class ShiftedLabel(IReadOnlyList<Inline> label, double shift) : IInlineObject
{
    private readonly SmallLine _line = new(label);

    public double Width => _line.Width * (1 - shift);

    public double Ascent => _line.Ascent;

    public double Descent => _line.Descent;

    public void Draw(DrawingContext dc, Point origin) => _line.Draw(dc, origin.X - _line.Width * shift, origin.Y);
}

/// <summary>本文と脚注の間の線（2 インチ）。</summary>
internal sealed class NoteSeparator : IInlineObject
{
    public double Width => 192;

    public double Ascent => 4;

    public double Descent => 0;

    public void Draw(DrawingContext dc, Point origin) => dc.DrawRectangle(Brushes.Black, null, new Rect(origin.X, origin.Y - 3.73, Width, 0.67));
}

/// <summary>ルビ（ふりがな）付きの文字。</summary>
internal sealed class RubyObject : IInlineObject
{
    private readonly SmallLine _base;
    private readonly SmallLine? _ruby;
    private readonly double _raise;

    public RubyObject(IReadOnlyList<Inline> below, IReadOnlyList<Inline> above, double raise, string? align)
    {
        _base = new SmallLine(below);
        _ruby = above.Count > 0 ? new SmallLine(above) : null;
        _raise = raise > 0 ? raise : _base.Ascent;
        if (_ruby is null) return;
        Width = Math.Max(_base.Width, _ruby.Width);
        if (align is not ("center" or "left" or "right") && _ruby.Width < _base.Width)
        {
            // 均等割り付け: 両端に、字間の半分の空きを残す
            var count = above.OfType<TextInline>().Sum(t => t.Text.Length);
            if (count > 1) _ruby.Spread(_base.Width - (_base.Width - _ruby.Width) / count);
        }
    }

    public double Width { get; }

    public double Ascent => Math.Max(_base.Ascent, _ruby is null ? 0 : _raise + _ruby.Ascent);

    public double Descent => _base.Descent;

    public void Draw(DrawingContext dc, Point origin)
    {
        _base.Draw(dc, origin.X + (Width - _base.Width) / 2, origin.Y);
        _ruby?.Draw(dc, origin.X + (Width - _ruby.Width) / 2, origin.Y - _raise);
    }
}
