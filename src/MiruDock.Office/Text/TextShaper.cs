using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MiruDock.Office.Text;

/// <summary>段落の組み方の決まり（Word と PowerPoint の違い）。</summary>
internal sealed record ShapingOptions
{
    public Kinsoku Kinsoku { get; init; } = Kinsoku.Normal;

    /// <summary>行末の句読点を余白にはみ出させる。</summary>
    public bool HangingPunctuation { get; init; }

    /// <summary>行末の閉じかっこ（）」』】］｝）も、はみ出させる（Word の両端揃え）。</summary>
    public bool HangingBrackets { get; init; }

    /// <summary>日本語と英数字の間を少し空ける（Word の autoSpaceDE・autoSpaceDN。日本語の後は文字の大きさの 1/4、英数字の後はその書体の平均の字幅の半分）。</summary>
    public bool AutoSpace { get; init; }

    /// <summary>AutoSpace のうち、数字との間は空けない（autoSpaceDN が無効）／英字との間は空けない（autoSpaceDE が無効）。</summary>
    public bool NoDigitSpace { get; init; }

    public bool NoLetterSpace { get; init; }

    /// <summary>続く約物の間を詰める（Word の compressPunctuation）。</summary>
    public bool CompressPunctuation { get; init; }

    /// <summary>縦書き（行を横に組んでから、呼ぶ側が全体を右に 90 度回す）。</summary>
    public bool Vertical { get; init; }

    /// <summary>縦書きで、英数字も 1 文字ずつ立てて並べる。</summary>
    public bool Stacked { get; init; }

    /// <summary>漢字・かなの 1 文字ごとに足す間隔（Word の文字グリッド）。</summary>
    public double EastAsianExtra { get; init; }
}

/// <summary>段落の中身（文字・タブ・絵）を、字形の並びにする。</summary>
internal static class TextShaper
{
    public static Glyph[] Shape(IReadOnlyList<Inline> inlines, ShapingOptions options)
    {
        var glyphs = new List<Glyph>();
        for (var i = 0; i < inlines.Count; i++)
        {
            var inline = inlines[i];
            switch (inline)
            {
                case TextInline text:
                    AddText(glyphs, text, i, options);
                    break;
                case TabInline:
                    glyphs.Add(new Glyph { Kind = GlyphKind.Tab, CanBreakAfter = true, Inline = i, Style = inline.Style, Size = inline.Style.GlyphSize, Face = LatinFace(inline.Style) });
                    break;
                case BreakInline:
                    glyphs.Add(new Glyph { Kind = GlyphKind.Break, CanBreakAfter = true, Inline = i, Style = inline.Style, Size = inline.Style.GlyphSize, Face = LatinFace(inline.Style) });
                    break;
                case ObjectInline o:
                    glyphs.Add(new Glyph { Kind = GlyphKind.Object, IsEastAsian = true, Advance = o.Object.Width, Inline = i, Style = inline.Style, Size = inline.Style.GlyphSize });
                    break;
                case AnchorInline:
                    glyphs.Add(new Glyph { Kind = GlyphKind.Anchor, Inline = i, Style = inline.Style, Size = inline.Style.GlyphSize });
                    break;
            }
        }
        var result = glyphs.ToArray();
        FindBreaks(result, options.Kinsoku);
        if (options.AutoSpace || options.CompressPunctuation || inlines.Any(i => i.Style.PairKerning)) AdjustSpacing(result, options);
        return result;
    }

    public static FontFace LatinFace(CharStyle style) => FontCatalog.Resolve(style.Latin, false, style.Bold, style.Italic);

    public static FontFace EastAsianFace(CharStyle style) => FontCatalog.Resolve(style.EastAsian, true, style.Bold, style.Italic);

    private static void AddText(List<Glyph> glyphs, TextInline inline, int index, ShapingOptions options)
    {
        var text = inline.Text;
        var style = inline.Style;
        var latin = LatinFace(style);
        FontFace? eastAsian = null;
        for (var i = 0; i < text.Length;)
        {
            int c = text[i];
            var length = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) (c, length) = (char.ConvertToUtf32(text[i], text[i + 1]), 2);
            var start = i;
            i += length;
            if (c == '\t')
            {
                glyphs.Add(new Glyph { Kind = GlyphKind.Tab, CanBreakAfter = true, Inline = index, Offset = start, Style = style, Size = style.GlyphSize, Face = latin });
                continue;
            }
            if (Scripts.IsIgnorable(c)) continue;
            var script = Scripts.Of(c);
            if (script == Script.Complex)
            {
                var end = i;
                while (end < text.Length && (Scripts.Of(text[end]) == Script.Complex || Scripts.IsIgnorable(text[end]))) end++;
                AddShaped(glyphs, text[start..end], style, index, start);
                i = end;
                continue;
            }

            var size = style.GlyphSize;
            var shown = c == '\\' && style.YenForBackslash ? 0xA5 : c;
            if (style.Caps != CapsKind.None && c < 0x10000 && char.IsLower((char)c))
            {
                shown = char.ToUpper((char)c, CultureInfo.InvariantCulture);
                if (style.Caps == CapsKind.Small) size *= 0.8;
            }

            var useEastAsian = script == Script.EastAsian || script == Script.Ambiguous && style.PreferEastAsian && shown != 0xA5;
            var face = useEastAsian ? eastAsian ??= EastAsianFace(style) : latin;
            if (style.Symbol is { } symbol && shown is >= 0xF000 and < 0xF100) face = FontCatalog.Resolve(symbol, false, style.Bold, style.Italic);
            if (!face.TryGetGlyph(shown, out var glyph))
            {
                // 指定の書体に無い: もう片方の書体 → この PC の書体のどれか
                var other = useEastAsian ? latin : eastAsian ??= EastAsianFace(style);
                if (other.TryGetGlyph(shown, out glyph)) face = other;
                else if (FontCatalog.FallbackFor(shown, style.Bold, style.Italic) is { } fallback && fallback.TryGetGlyph(shown, out glyph)) face = fallback;
                else if (shown is 0xA0 or 0x3000 or >= 0x2000 and <= 0x200B or 0x202F) glyph = 0;
                else if (shown is >= 0xE000 and < 0xF900) continue; // 記号の書体が無い: 四角を出しても意味がない
                else glyph = 0;
            }

            var isSpace = shown is ' ' or 0x3000 or >= 0x2000 and <= 0x200A;
            var upright = options.Vertical && (options.Stacked || Scripts.IsUpright(shown));
            var advance = shown switch
            {
                0x200B => 0,
                0x3000 when glyph == 0 => size,
                0xA0 or (>= 0x2000 and <= 0x200A) or 0x202F when glyph == 0 => size * 0.25,
                _ => upright ? options.Stacked ? size * 1.2 : size : face.Advance(glyph) * size,
            };
            var wide = Scripts.BreaksAnywhere(shown);
            glyphs.Add(new Glyph
            {
                Kind = isSpace ? GlyphKind.Space : GlyphKind.Text,
                IsEastAsian = wide,
                IsUpright = upright,
                CanHang = options.HangingPunctuation && (Kinsoku.CanHang(shown) || options.HangingBrackets && shown is '）' or '」' or '』' or '】' or '］' or '｝'),
                Index = glyph,
                CodePoint = shown,
                Inline = index,
                Offset = start,
                Advance = shown == 0x200B ? 0 : advance * style.HorizontalScale + style.Spacing + (wide ? options.EastAsianExtra : 0),
                Size = size,
                Face = face,
                Style = style,
            });
        }
    }

    private static void AddShaped(List<Glyph> glyphs, string text, CharStyle style, int index, int offset)
    {
        var face = LatinFace(style);
        var typeface = new Typeface(new FontFamily(face.Name + ", Segoe UI, Leelawadee UI, Nirmala UI"), style.Italic ? FontStyles.Italic : FontStyles.Normal, style.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var rightToLeft = text.Any(c => c is >= (char)0x590 and < (char)0x900 or >= (char)0xFB1D and < (char)0xFF00);
        var shaped = new FormattedText(text, CultureInfo.CurrentUICulture, rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, typeface, style.GlyphSize, style.Fill ?? Brushes.Transparent, 1)
        {
            TextAlignment = TextAlignment.Left,
        };
        glyphs.Add(new Glyph
        {
            Kind = GlyphKind.Text, Inline = index, Offset = offset, CodePoint = text[0], Advance = shaped.WidthIncludingTrailingWhitespace + style.Spacing, Size = style.GlyphSize, Face = face, Style = style, Shaped = shaped,
        });
    }

    /// <summary>折り返せる場所（UAX #14 のうち、日本語と英文で要る分）。</summary>
    private static void FindBreaks(Glyph[] glyphs, Kinsoku kinsoku)
    {
        for (var i = 0; i < glyphs.Length - 1; i++)
        {
            ref var a = ref glyphs[i];
            if (a.Kind is GlyphKind.Tab or GlyphKind.Break) continue; // いつでも
            var next = i + 1;
            while (next < glyphs.Length && glyphs[next].Kind == GlyphKind.Anchor) next++;
            if (next >= glyphs.Length) break;
            ref var b = ref glyphs[next];
            if (a.Kind == GlyphKind.Anchor) continue;
            if (b.Kind == GlyphKind.Space) continue; // 空白は前の語に付く
            if (b.Kind is GlyphKind.Break or GlyphKind.Tab)
            {
                a.CanBreakAfter = b.Kind == GlyphKind.Tab;
                continue;
            }
            if (a.Kind == GlyphKind.Space)
            {
                a.CanBreakAfter = !(b.Kind == GlyphKind.Text && a.CodePoint == 0x3000 && kinsoku.CannotStart(b.CodePoint));
                continue;
            }
            if (a.CodePoint is 0xA0 or 0x2060 or 0x202F || b.CodePoint is 0xA0 or 0x2060 or 0x202F) continue;
            if (a.CodePoint == 0x200B)
            {
                a.CanBreakAfter = true;
                continue;
            }
            if (a.IsEastAsian || b.IsEastAsian)
            {
                a.CanBreakAfter = !(kinsoku.CannotEnd(a.CodePoint) && !a.Style.IgnoresKinsoku) && !(kinsoku.CannotStart(b.CodePoint) && !b.Style.IgnoresKinsoku);
                continue;
            }
            // 英文の語の中のハイフン
            if (a.CodePoint is '-' or 0x2010 or 0x2013 or 0x2014)
                a.CanBreakAfter = i > 0 && glyphs[i - 1].Kind == GlyphKind.Text && b.CodePoint < 0x10000 && char.IsLetter((char)b.CodePoint) || a.CodePoint == 0x2014;
        }
        if (glyphs.Length > 0) glyphs[^1].CanBreakAfter = true;
    }

    private static void AdjustSpacing(Glyph[] glyphs, ShapingOptions options)
    {
        for (var i = 0; i + 1 < glyphs.Length; i++)
        {
            ref var a = ref glyphs[i];
            ref var b = ref glyphs[i + 1];
            if (a.Kind != GlyphKind.Text || b.Kind != GlyphKind.Text) continue;
            if (options.AutoSpace && a.IsEastAsian != b.IsEastAsian && !a.Style.NoAutoSpace && !b.Style.NoAutoSpace)
            {
                var wide = a.IsEastAsian ? a.CodePoint : b.CodePoint;
                var narrow = a.IsEastAsian ? b.CodePoint : a.CodePoint;
                if (IsIdeographOrKana(wide) && narrow < 0x10000 && char.IsLetterOrDigit((char)narrow) && !(char.IsAsciiDigit((char)narrow) ? options.NoDigitSpace : options.NoLetterSpace))
                {
                    a.AutoSpace = a.IsEastAsian ? a.Style.Size * 0.25 : a.Style.Size * (a.Face?.AverageWidth ?? 0.5) / 2;
                    a.Advance += a.AutoSpace;
                }
            }
            if ((options.CompressPunctuation || a.Style.PairKerning) && a.IsEastAsian && b.IsEastAsian && a.Advance >= a.Size * 0.9)
            {
                // 「」、」の」「（ などは、片側の空きが重ならないよう半分ずつ詰める
                if (IsClosing(a.CodePoint) && (IsClosing(b.CodePoint) || IsOpening(b.CodePoint))) a.Advance -= a.Size * 0.5;
                else if (IsOpening(a.CodePoint) && IsOpening(b.CodePoint)) a.Advance -= a.Size * 0.5;
            }
        }
    }

    private static bool IsIdeographOrKana(int c) => c is >= 0x3040 and < 0x3100 and not 0x30FB or >= 0x3400 and < 0xA000 or >= 0xF900 and < 0xFB00 or >= 0x20000 and < 0x40000 or '々' or '〆';

    public static bool IsClosing(int c) => c is '、' or '。' or '，' or '．' or '」' or '』' or '）' or '】' or '〕' or '〉' or '》' or '］' or '｝';

    public static bool IsOpening(int c) => c is '「' or '『' or '（' or '【' or '〔' or '〈' or '《' or '［' or '｛';
}
