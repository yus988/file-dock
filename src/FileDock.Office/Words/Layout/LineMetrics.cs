using FileDock.Office.Text;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>1 行の高さ。Baseline は行の上端から基準線まで、Ascent・Descent は文字・絵が占める分（蛍光ペンの塗り）。</summary>
internal readonly record struct LineSize(double Height, double Baseline, double Ascent, double Descent);

/// <summary>
/// 行の高さと基準線。すべて Word の出力を測って合わせてある（DESIGN 4.14.7）:
/// 1 行 = usWinAscent + usWinDescent。英字の書体は、その上に ExternalLeading が付く。日本語の書体は、上下に 15% ずつ付く。
/// </summary>
internal static class LineMetrics
{
    private const double EastAsianMargin = 0.15;

    private const double EmphasisHeight = 0.325;

    // 固定の行間では、基準線は上から 8 割のところ
    private const double ExactBaseline = 0.8;

    /// <param name="line">null は、段落記号だけの行。</param>
    /// <param name="pitch">文書グリッドの 1 行。使わないなら 0。</param>
    public static LineSize Measure(IReadOnlyList<TextLine> lines, ParagraphBlock paragraph, IReadOnlyList<Inline> inlines, double pitch)
    {
        double ascent = 0, descent = 0, objectAscent = 0, objectDescent = 0;
        FontFace? face = null;
        CharStyle? style = null;
        var inline = -1;
        var hasText = false;
        foreach (var line in lines)
        {
            foreach (ref readonly var glyph in line.Glyphs)
            {
                if (glyph.Kind == GlyphKind.Object)
                {
                    if (inlines[glyph.Inline] is not ObjectInline o) continue;
                    var rise = glyph.Style.Rise * glyph.Style.Size;
                    objectAscent = Math.Max(objectAscent, o.Object.Ascent + rise);
                    objectDescent = Math.Max(objectDescent, o.Object.Descent - rise);
                    continue;
                }
                if (glyph.Kind == GlyphKind.Anchor || glyph.Kind == GlyphKind.Break && hasText || glyph.Face is null || ReferenceEquals(glyph.Face, face) && ReferenceEquals(glyph.Style, style) && glyph.Inline == inline) continue;
                (face, style, inline, hasText) = (glyph.Face, glyph.Style, glyph.Inline, true);
                Include(face, style, inlines[glyph.Inline].Tag as RunDecoration);
            }
        }
        // 絵だけの行の高さは、絵の高さそのもの。行間を広げる分だけは、段落記号の高さで決まる
        if (!hasText) Include(paragraph.HasEastAsianMark ? TextShaper.EastAsianFace(paragraph.Mark) : TextShaper.LatinFace(paragraph.Mark), paragraph.Mark);
        var text = ascent + descent;
        if (!hasText && objectAscent > 0) (ascent, descent) = (0, 0);
        ascent = Math.Max(ascent, objectAscent);
        descent = Math.Max(descent, objectDescent);
        var natural = ascent + descent;
        var format = paragraph.Format;
        var rule = format.LineRule ?? LineRule.Auto;
        var spacing = format.Line ?? 1;
        if (rule == LineRule.Exact) return new LineSize(spacing, spacing * ExactBaseline, ascent, descent);

        double height, baseline;
        if (pitch > 0 && format.SnapToGrid != false)
        {
            // グリッドの整数倍の高さの、真ん中に置く。行間の倍率は、グリッドの 1 行に掛かる
            height = Math.Ceiling(natural / pitch - 0.01) * pitch;
            if (rule == LineRule.Auto) height = Math.Max(height, pitch * spacing);
            baseline = ascent + (height - natural) / 2;
            if (rule == LineRule.AtLeast && spacing > height) (height, baseline) = (spacing, baseline + spacing - height);
        }
        else if (rule == LineRule.AtLeast)
        {
            height = Math.Max(natural, spacing);
            baseline = ascent + height - natural;
        }
        else if (spacing >= 1)
        {
            height = natural + text * (spacing - 1);
            baseline = ascent;
        }
        else
        {
            (height, baseline) = (natural * spacing, ascent * spacing);
        }
        return new LineSize(height, baseline, ascent, descent);

        void Include(FontFace f, CharStyle s, RunDecoration? decoration = null)
        {
            var size = s.GlyphSize;
            var margin = f.IsEastAsian ? (f.Ascent + f.Descent) * EastAsianMargin : 0;
            var rise = s.Rise * s.Size;
            // 圏点と囲み線は、その分だけ行を高くする
            var dots = decoration?.Emphasis is null ? 0 : size * EmphasisHeight;
            var under = decoration?.Emphasis == "underDot";
            var frame = decoration?.Border?.Width ?? 0;
            ascent = Math.Max(ascent, (f.Ascent + margin + (f.IsEastAsian ? 0 : f.ExternalLeading)) * size + rise + (under ? 0 : dots) + frame);
            descent = Math.Max(descent, (f.Descent + margin) * size - rise + (under ? dots : 0) + frame);
        }
    }
}
