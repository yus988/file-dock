using System.Windows;
using System.Windows.Media;

namespace FileDock.Office.Text;

/// <summary>行の中の、同じ書式の部分（行の高さを決めるために使う）。</summary>
internal readonly record struct LineRun(CharStyle Style, bool UsesLatin, bool UsesEastAsian);

/// <summary>組み終えた 1 行。位置は行の左端からの距離。</summary>
internal sealed class TextLine
{
    private readonly Glyph[] _glyphs;
    private readonly double[] _advances;
    private readonly List<(int Index, TabStop Stop)>? _leaders;

    public TextLine(Glyph[] glyphs, int start, int end, List<double> advances, List<(int, TabStop)>? leaders, int breakIndex)
    {
        _glyphs = glyphs;
        Start = start;
        End = end;
        _leaders = leaders;
        _advances = new double[end - start];
        for (var i = 0; i < _advances.Length; i++) _advances[i] = i < advances.Count ? advances[i] : glyphs[start + i].Advance;
        BreakIndex = breakIndex;
        VisibleEnd = end;
        while (VisibleEnd > start && glyphs[VisibleEnd - 1].Kind is GlyphKind.Space or GlyphKind.Break or GlyphKind.Anchor) VisibleEnd--;
        Measure();
    }

    public int Start { get; }

    public int End { get; }

    /// <summary>行末の空白・改行を除いた終わり。</summary>
    public int VisibleEnd { get; }

    /// <summary>行を終えた BreakInline の字形の番号（折り返し・段落の終わりなら -1）。</summary>
    public int BreakIndex { get; }

    /// <summary>行末の空白を除いた幅。</summary>
    public double Width { get; private set; }

    public bool IsEmpty => VisibleEnd == Start;

    public ReadOnlySpan<Glyph> Glyphs => _glyphs.AsSpan(Start, End - Start);

    /// <summary>行の左端から、字形 i（行の中の番号）までの距離。</summary>
    public double PositionOf(int i)
    {
        double x = 0;
        for (var k = 0; k < i && k < _advances.Length; k++) x += _advances[k];
        return x;
    }

    /// <summary>書式ごとの部分。絵だけの行・空の行では空になる。</summary>
    public List<LineRun> Runs()
    {
        var result = new List<LineRun>();
        for (var i = Start; i < End; i++)
        {
            ref readonly var glyph = ref _glyphs[i];
            if (glyph.Kind is GlyphKind.Object or GlyphKind.Anchor) continue;
            if (glyph.Kind == GlyphKind.Break && i > Start) continue;
            var wide = glyph.Kind != GlyphKind.Break && (glyph.IsEastAsian || Scripts.Of(glyph.CodePoint) == Script.EastAsian);
            if (result.Count > 0 && ReferenceEquals(result[^1].Style, glyph.Style))
            {
                var last = result[^1];
                if (wide ? !last.UsesEastAsian : !last.UsesLatin) result[^1] = new LineRun(last.Style, last.UsesLatin || !wide, last.UsesEastAsian || wide);
                continue;
            }
            result.Add(new LineRun(glyph.Style, !wide, wide));
        }
        return result;
    }

    /// <summary>行の中の絵の、基準線から上・下の大きさの最大。</summary>
    public (double Ascent, double Descent) ObjectExtent(IReadOnlyList<Inline> inlines)
    {
        double ascent = 0, descent = 0;
        for (var i = Start; i < End; i++)
        {
            if (_glyphs[i].Kind != GlyphKind.Object || inlines[_glyphs[i].Inline] is not ObjectInline o) continue;
            ascent = Math.Max(ascent, o.Object.Ascent);
            descent = Math.Max(descent, o.Object.Descent);
        }
        return (ascent, descent);
    }

    private void Measure()
    {
        double width = 0;
        for (var i = Start; i < VisibleEnd; i++) width += _advances[i - Start];
        if (VisibleEnd > Start && _glyphs[VisibleEnd - 1] is { Kind: GlyphKind.Text } last) width -= last.Style.Spacing;
        Width = width;
    }

    /// <summary>両端揃え: 行の幅を target に広げる。everywhere は均等割り付け（英文の文字の間も広げる）。</summary>
    public void Justify(double target, bool everywhere = false)
    {
        var extra = target - Width;
        if (extra <= 0.01) return;
        // タブより前は動かさない
        var from = Start;
        for (var i = Start; i < VisibleEnd; i++)
            if (_glyphs[i].Kind == GlyphKind.Tab) from = i + 1;
        var gaps = new List<int>();
        for (var i = from; i < VisibleEnd - 1; i++)
        {
            ref readonly var a = ref _glyphs[i];
            ref readonly var b = ref _glyphs[i + 1];
            if (a.Kind == GlyphKind.Anchor) continue;
            if (everywhere || a.Kind == GlyphKind.Space && b.Kind != GlyphKind.Space || a.Kind != GlyphKind.Space && b.Kind != GlyphKind.Space && (a.IsEastAsian || b.IsEastAsian)) gaps.Add(i - Start);
        }
        if (gaps.Count == 0) return;
        foreach (var gap in gaps) _advances[gap] += extra / gaps.Count;
        Measure();
    }

    /// <summary>
    /// 両端揃え（Word）: 空白と、日本語と英数字の間の空きを先に（2 倍まで）広げ、残りをすべての字の間に等しく分ける。日本語の無い行は、空白だけを広げる。
    /// </summary>
    public void JustifyMixed(double target)
    {
        var extra = target - Width;
        if (extra <= 0.01) return;
        var from = Start;
        for (var i = Start; i < VisibleEnd; i++)
            if (_glyphs[i].Kind == GlyphKind.Tab) from = i + 1;
        double elastic = 0;
        var wide = false;
        for (var i = from; i < VisibleEnd - 1; i++)
        {
            wide |= _glyphs[i].IsEastAsian || _glyphs[i + 1].IsEastAsian;
            elastic += Elastic(i);
        }
        if (!wide)
        {
            Justify(target);
            return;
        }
        if (elastic > 0)
        {
            var share = Math.Min(1, extra / elastic);
            for (var i = from; i < VisibleEnd - 1; i++) _advances[i - Start] += Elastic(i) * share;
            Measure();
        }
        if (target - Width > 0.01) Justify(target);

        double Elastic(int i) => _glyphs[i].Kind == GlyphKind.Space && _glyphs[i].CodePoint != 0x3000 ? _glyphs[i].Advance : _glyphs[i].AutoSpace;
    }

    // ---- 描画 ----

    /// <summary>描く。x は行の左端、top・bottom は行の上下（蛍光ペンの塗りに使う）。</summary>
    public void Draw(DrawingContext dc, IReadOnlyList<Inline> inlines, double x, double baseline, double top, double bottom, bool vertical = false)
    {
        var positions = new double[_advances.Length + 1];
        positions[0] = x;
        for (var i = 0; i < _advances.Length; i++) positions[i + 1] = positions[i] + _advances[i];
        var count = End - Start;

        ForEachRange(count, static (in Glyph a, in Glyph b) => ReferenceEquals(a.Style.Highlight, b.Style.Highlight), (from, to) =>
        {
            if (_glyphs[Start + from].Style.Highlight is { } highlight && Trim(from, to) is var end && end > from)
                dc.DrawRectangle(highlight, null, new Rect(positions[from], top, positions[end] - positions[from], Math.Max(0, bottom - top)));
        });

        for (var i = 0; i < count;)
        {
            ref readonly var glyph = ref _glyphs[Start + i];
            if (glyph.Kind == GlyphKind.Object && inlines[glyph.Inline] is ObjectInline o)
            {
                o.Object.Draw(dc, new Point(positions[i], baseline - glyph.Style.Rise * glyph.Style.Size));
                i++;
                continue;
            }
            if (glyph.Kind is not (GlyphKind.Text or GlyphKind.Space) || glyph.Face is null)
            {
                i++;
                continue;
            }
            if (glyph.Shaped is { } shaped)
            {
                if (glyph.Style.Fill is not null)
                    dc.DrawText(shaped, new Point(shaped.FlowDirection == FlowDirection.RightToLeft ? positions[i] + shaped.WidthIncludingTrailingWhitespace : positions[i], baseline - shaped.Baseline - glyph.Style.Rise * glyph.Style.Size));
                i++;
                continue;
            }
            if (glyph.IsUpright)
            {
                DrawUpright(dc, glyph, positions[i], _advances[i], baseline);
                i++;
                continue;
            }
            var end = i + 1;
            while (end < count && CanJoin(glyph, _glyphs[Start + end])) end++;
            DrawRun(dc, i, end, positions, baseline);
            i = end;
        }

        DrawLeaders(dc, positions, baseline);
        ForEachRange(count, static (in Glyph a, in Glyph b) => a.Style.Underline == b.Style.Underline && Equals(a.Style.UnderlineBrush ?? a.Style.Fill, b.Style.UnderlineBrush ?? b.Style.Fill), (from, to) => DrawUnderline(dc, from, Trim(from, to), positions, baseline));
        ForEachRange(count, static (in Glyph a, in Glyph b) => a.Style.Strike == b.Style.Strike && Equals(a.Style.Fill, b.Style.Fill) && a.Style.Size.Equals(b.Style.Size), (from, to) => DrawStrike(dc, from, Trim(from, to), positions, baseline));
    }

    private delegate bool SameGroup(in Glyph a, in Glyph b);

    private void ForEachRange(int count, SameGroup same, Action<int, int> action)
    {
        for (var i = 0; i < count;)
        {
            var end = i + 1;
            while (end < count && same(_glyphs[Start + i], _glyphs[Start + end])) end++;
            action(i, end);
            i = end;
        }
    }

    // 行末の空白には、下線・蛍光ペンを引かない
    private int Trim(int from, int to) => Math.Max(from, Math.Min(to, VisibleEnd - Start));

    private static bool CanJoin(in Glyph a, in Glyph b) =>
        b.Kind is GlyphKind.Text or GlyphKind.Space && b.Shaped is null && ReferenceEquals(a.Face, b.Face) && ReferenceEquals(a.Style, b.Style) && a.Size.Equals(b.Size) && !b.IsUpright;

    private void DrawRun(DrawingContext dc, int from, int to, double[] positions, double baseline)
    {
        ref readonly var first = ref _glyphs[Start + from];
        var style = first.Style;
        if (style.Fill is null && style.Outline is null) return;
        var indices = new List<ushort>(to - from);
        var advances = new List<double>(to - from);
        var visible = false;
        double origin = positions[from], scale = style.HorizontalScale is > 0.01 and < 100 ? style.HorizontalScale : 1;
        for (var i = from; i < to; i++)
        {
            ref readonly var glyph = ref _glyphs[Start + i];
            var advance = (positions[i + 1] - positions[i]) / scale;
            if (glyph.Index == 0)
            {
                // 字形の無い文字: 場所だけ空ける
                if (indices.Count > 0) advances[^1] += advance;
                else origin += advance * scale;
                continue;
            }
            indices.Add(glyph.Index);
            advances.Add(advance);
            visible |= glyph.Kind == GlyphKind.Text;
        }
        if (!visible) return;
        var y = baseline - style.Rise * style.Size;
        var run = CreateRun(first.Face!, first.Size, indices, advances, new Point(origin, y));
        if (scale != 1) dc.PushTransform(new ScaleTransform(scale, 1, origin, y));
        Paint(dc, run, style, first.Face!.HasBitmaps);
        if (scale != 1) dc.Pop();
    }

    private static GlyphRun CreateRun(FontFace face, double size, IList<ushort> indices, IList<double> advances, Point origin) =>
        new(face.Glyphs, 0, false, size, 1, indices, origin, advances, null, null, null, null, null, null);

    /// <param name="turned">左に 90 度回した座標で描いている（影の向きを戻す）。</param>
    private static void Paint(DrawingContext dc, GlyphRun run, CharStyle style, bool asOutline, bool turned = false)
    {
        var geometry = style.Outline is null && !asOutline ? null : run.BuildGeometry();
        if (style.Shadow is { } shadow) PaintShadow(dc, run, geometry, shadow, turned);
        if (geometry is null) dc.DrawGlyphRun(style.Fill, run);
        else dc.DrawGeometry(style.Fill, style.Outline, geometry);
    }

    // ぼかしの半径に対する、重ねる位置
    private static readonly Vector[] ShadowOffsets = [new(0, 0), new(0.3, 0), new(-0.3, 0), new(0, 0.3), new(0, -0.3), new(0.4, 0.4), new(-0.4, 0.4), new(0.4, -0.4), new(-0.4, -0.4)];

    /// <summary>影。ぼかしは、少しずつずらした薄い文字を重ねて近づける。</summary>
    private static void PaintShadow(DrawingContext dc, GlyphRun run, Geometry? geometry, TextShadow shadow, bool turned)
    {
        var count = shadow.Blur < 0.5 ? 1 : ShadowOffsets.Length;
        var alpha = 1 - Math.Pow(1 - shadow.Color.A / 255.0, 1.0 / count);
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(Math.Round(alpha * 255), 1, 255), shadow.Color.R, shadow.Color.G, shadow.Color.B));
        brush.Freeze();
        for (var i = 0; i < count; i++)
        {
            var offset = shadow.Offset + ShadowOffsets[i] * shadow.Blur * 0.6;
            if (turned) offset = new Vector(-offset.Y, offset.X);
            dc.PushTransform(new TranslateTransform(offset.X, offset.Y));
            if (geometry is null) dc.DrawGlyphRun(brush, run);
            else dc.DrawGeometry(brush, null, geometry);
            dc.Pop();
        }
    }

    /// <summary>縦書きの漢字・かな。呼ぶ側が全体を右に 90 度回すので、ここで左に 90 度回しておく。</summary>
    private static void DrawUpright(DrawingContext dc, in Glyph glyph, double x, double advance, double baseline)
    {
        if (glyph.Index == 0) return;
        var face = glyph.Face!;
        var size = glyph.Size;
        double centerX = x + Math.Min(advance, size) / 2, centerY = baseline - 0.38 * size - glyph.Style.Rise * glyph.Style.Size;
        double dx = -face.Advance(glyph.Index) * size / 2, dy = 0.38 * size;
        if (Kinsoku.CanHang(glyph.CodePoint)) (dx, dy) = (dx + 0.6 * size, dy - 0.6 * size);
        else if ("ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶ".Contains((char)Math.Min(glyph.CodePoint, 0xFFFF))) (dx, dy) = (dx + 0.1 * size, dy - 0.1 * size);
        dc.PushTransform(new RotateTransform(-90, centerX, centerY));
        Paint(dc, CreateRun(face, size, [glyph.Index], [size], new Point(centerX + dx, centerY + dy)), glyph.Style, face.HasBitmaps, turned: true);
        dc.Pop();
    }

    private void DrawUnderline(DrawingContext dc, int from, int to, double[] positions, double baseline)
    {
        var style = _glyphs[Start + from].Style;
        if (style.Underline == UnderlineKind.None || to <= from || (style.UnderlineBrush ?? style.Fill) is not { } brush) return;
        double size = 0;
        FontFace? face = null;
        for (var i = from; i < to; i++)
        {
            ref readonly var glyph = ref _glyphs[Start + i];
            if (glyph.Size <= size || glyph.Face is null) continue;
            (size, face) = (glyph.Size, glyph.Face);
        }
        if (face is null) return;
        var thickness = Math.Max(0.5, Math.Clamp(face.Glyphs.UnderlineThickness, 0.04, 0.1) * size);
        var y = baseline + Math.Clamp(-face.Glyphs.UnderlinePosition, 0.08, 0.2) * size;
        double x1 = positions[from], x2 = positions[to];
        switch (style.Underline)
        {
            case UnderlineKind.Double:
                thickness = Math.Max(0.5, thickness * 0.7);
                dc.DrawLine(new Pen(brush, thickness), new Point(x1, y - thickness), new Point(x2, y - thickness));
                dc.DrawLine(new Pen(brush, thickness), new Point(x1, y + thickness), new Point(x2, y + thickness));
                break;
            case UnderlineKind.Thick:
                dc.DrawLine(new Pen(brush, thickness * 2), new Point(x1, y), new Point(x2, y));
                break;
            case UnderlineKind.Wave:
                var wave = new StreamGeometry();
                using (var g = wave.Open())
                {
                    var step = Math.Max(1.5, thickness * 2);
                    g.BeginFigure(new Point(x1, y), false, false);
                    var up = true;
                    for (var x = x1 + step; x < x2 && x < x1 + 20000; x += step, up = !up) g.LineTo(new Point(x, y + (up ? -step / 2 : step / 2)), true, true);
                }
                dc.DrawGeometry(null, new Pen(brush, thickness), wave);
                break;
            default:
                var pen = new Pen(brush, thickness) { DashCap = PenLineCap.Flat };
                pen.DashStyle = style.Underline switch
                {
                    UnderlineKind.Dotted => new DashStyle([1, 1], 0),
                    UnderlineKind.Dash => new DashStyle([4, 2], 0),
                    UnderlineKind.DotDash => new DashStyle([4, 2, 1, 2], 0),
                    _ => DashStyles.Solid,
                };
                dc.DrawLine(pen, new Point(x1, y), new Point(x2, y));
                break;
        }
    }

    private void DrawStrike(DrawingContext dc, int from, int to, double[] positions, double baseline)
    {
        var style = _glyphs[Start + from].Style;
        if (style.Strike == StrikeKind.None || to <= from || style.Fill is not { } brush) return;
        var pen = new Pen(brush, Math.Max(0.5, style.Size * 0.05));
        var y = baseline - (style.Rise + 0.3) * style.Size;
        if (style.Strike == StrikeKind.Double)
        {
            dc.DrawLine(pen, new Point(positions[from], y - style.Size * 0.05), new Point(positions[to], y - style.Size * 0.05));
            y += style.Size * 0.05;
        }
        dc.DrawLine(pen, new Point(positions[from], y), new Point(positions[to], y));
    }

    private void DrawLeaders(DrawingContext dc, double[] positions, double baseline)
    {
        if (_leaders is null) return;
        foreach (var (index, stop) in _leaders)
        {
            if (index >= _advances.Length) continue;
            ref readonly var glyph = ref _glyphs[Start + index];
            if (glyph.Face is not { } face || glyph.Style.Fill is not { } fill) continue;
            var c = stop.Leader;
            if (!face.TryGetGlyph(c, out var id) && !face.TryGetGlyph(c = '.', out id)) continue;
            var advance = face.Advance(id) * glyph.Size;
            if (advance < 0.5) continue;
            // 上下の行で点の位置が揃うように、行ではなく絶対の位置で並べる
            var from = Math.Ceiling((positions[index] + 1) / advance) * advance;
            var count = (int)Math.Min(2000, Math.Floor((positions[index + 1] - 1 - from) / advance));
            if (count <= 0) continue;
            dc.DrawGlyphRun(fill, CreateRun(face, glyph.Size, Enumerable.Repeat(id, count).ToArray(), Enumerable.Repeat(advance, count).ToArray(), new Point(from, baseline)));
        }
    }
}
