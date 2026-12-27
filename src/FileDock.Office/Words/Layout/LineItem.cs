using System.Windows;
using System.Windows.Media;
using FileDock.Office.Drawings;
using FileDock.Office.Text;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>置いた 1 行（図で左右に分かれた行は、分かれた数だけある）。</summary>
internal sealed class LineItem(TextLine line, IReadOnlyList<Inline> inlines, double x, double top, LineSize size, bool isExact, ParagraphBlock paragraph) : PlacedItem(top, top + size.Height)
{
    public TextLine Line => line;

    public double X => x;

    public ParagraphBlock Paragraph => paragraph;

    public double Baseline => Top + size.Baseline;

    public IReadOnlyList<Inline> Inlines => inlines;

    public override void Draw(DrawingContext dc)
    {
        // 固定の行間より背の高い絵は、行の外が切れる
        var clip = isExact && line.ObjectExtent(inlines).Ascent > size.Height;
        if (clip) dc.PushClip(new RectangleGeometry(new Rect(x - 1000, Top, 10_000, size.Height)));
        double inkTop = isExact ? Top : Baseline - size.Ascent, inkBottom = isExact ? Bottom : Baseline + size.Descent;
        line.Draw(dc, inlines, x, Baseline, inkTop, inkBottom);
        DrawDecorations(dc, inkTop, inkBottom);
        if (clip) dc.Pop();
    }

    private void DrawDecorations(DrawingContext dc, double inkTop, double inkBottom)
    {
        var glyphs = line.Glyphs;
        var end = line.VisibleEnd - line.Start;
        for (var i = 0; i < end;)
        {
            if (inlines[glyphs[i].Inline].Tag is not RunDecoration decoration)
            {
                i++;
                continue;
            }
            var next = i + 1;
            while (next < end && inlines[glyphs[next].Inline].Tag is RunDecoration other && Equals(other, decoration)) next++;
            double left = x + line.PositionOf(i), right = x + line.PositionOf(next);
            if (decoration.Border is { } border)
            {
                var w = border.Width;
                border.Draw(dc, new Rect(left - w, inkTop, right - left + 2 * w, w), true);
                border.Draw(dc, new Rect(left - w, inkBottom - w, right - left + 2 * w, w), true);
                border.Draw(dc, new Rect(left - w, inkTop, w, inkBottom - inkTop), false);
                border.Draw(dc, new Rect(right, inkTop, w, inkBottom - inkTop), false);
            }
            if (decoration.Emphasis is { } mark)
                for (var k = i; k < next; k++)
                    if (glyphs[k].Kind == GlyphKind.Text) DrawEmphasis(dc, glyphs[k], x + line.PositionOf(k), mark);
            i = next;
        }
    }

    /// <summary>圏点（文字の上の点）。</summary>
    private void DrawEmphasis(DrawingContext dc, in Glyph glyph, double left, string kind)
    {
        var center = new Point(left + glyph.Advance / 2, kind == "underDot" ? Baseline + glyph.Size * 0.25 : Baseline - glyph.Size * 1.0);
        var radius = glyph.Size * 0.07;
        var brush = glyph.Style.Fill ?? ColorReader.Brush(Colors.Black);
        if (kind == "circle") dc.DrawEllipse(null, new Pen(brush, radius * 0.6), center, radius * 1.4, radius * 1.4);
        else if (kind == "comma") dc.DrawEllipse(brush, null, center, radius * 1.6, radius);
        else dc.DrawEllipse(brush, null, center, radius, radius);
    }
}
