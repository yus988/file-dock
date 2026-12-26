using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace FileDock.App.Views.Extras;

/// <summary>
/// 指定の書体の字形だけで文字を描く（幅で折り返す）。TextBlock と違って別のフォントで補わないので、
/// その書体に無い字は出ない。
/// </summary>
internal sealed class GlyphSample : FrameworkElement
{
    private readonly GlyphTypeface _typeface;
    private readonly double _size;
    private readonly List<(ushort Glyph, double Advance)> _glyphs = [];
    private readonly List<(int Start, int Count, double Width)> _lines = [];

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(GlyphSample),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public GlyphSample(GlyphTypeface typeface, string text, double size)
    {
        _typeface = typeface;
        _size = size;
        Text = text;
        foreach (var rune in text.EnumerateRunes())
        {
            // 字の表が、無い字形の番号を指すフォントもある
            if (typeface.CharacterToGlyphMap.TryGetValue(rune.Value, out var glyph) && typeface.AdvanceWidths.TryGetValue(glyph, out var advance))
                _glyphs.Add((glyph, advance * size));
        }
    }

    public string Text { get; }

    private double LineHeight => Math.Ceiling(_size * Math.Clamp(_typeface.Height, 1.0, 2.0));

    protected override Size MeasureOverride(Size availableSize)
    {
        _lines.Clear();
        var limit = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        var start = 0;
        var width = 0.0;
        var widest = 0.0;
        for (var i = 0; i < _glyphs.Count; i++)
        {
            if (i > start && width + _glyphs[i].Advance > limit)
            {
                _lines.Add((start, i - start, width));
                start = i;
                width = 0;
            }
            width += _glyphs[i].Advance;
            widest = Math.Max(widest, width);
        }
        if (start < _glyphs.Count) _lines.Add((start, _glyphs.Count - start, width));
        return new Size(Math.Min(widest, limit), _lines.Count * LineHeight);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var brush = (Brush)GetValue(ForegroundProperty);
        var pixelsPerDip = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var baseline = Math.Clamp(_typeface.Baseline, 0.5, 1.5) * _size;
        for (var line = 0; line < _lines.Count; line++)
        {
            var (start, count, _) = _lines[line];
            var run = new GlyphRun(_typeface, 0, false, _size, pixelsPerDip,
                _glyphs.GetRange(start, count).Select(g => g.Glyph).ToArray(),
                new Point(0, Math.Round(line * LineHeight + baseline)),
                _glyphs.GetRange(start, count).Select(g => g.Advance).ToArray(),
                null, null, null, null, null, null);
            drawingContext.DrawGlyphRun(brush, run);
        }
    }

    /// <summary>書体にある字を先頭から count 個（記号だけの書体の見本）。</summary>
    public static string FirstCharacters(GlyphTypeface typeface, int count)
    {
        var text = new StringBuilder();
        foreach (var code in typeface.CharacterToGlyphMap.Keys.Where(c => c > 0x20 && Rune.IsValid(c)).Order().Take(count))
            text.Append(new Rune(code).ToString());
        return text.ToString();
    }
}
