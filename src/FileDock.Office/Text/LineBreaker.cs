namespace FileDock.Office.Text;

internal enum TabAlignment { Left, Center, Right, Decimal, Bar }

/// <summary>タブの位置（段落の左の基準から）。Leader は間を埋める文字（無ければ '\0'）。</summary>
internal readonly record struct TabStop(double Position, TabAlignment Alignment = TabAlignment.Left, char Leader = '\0');

/// <summary>段落のタブ。決めた位置が尽きたら、等間隔の既定の位置を使う。</summary>
internal sealed class TabStops(IEnumerable<TabStop> stops, double defaultInterval)
{
    private readonly TabStop[] _stops = [.. stops.Where(s => s.Alignment != TabAlignment.Bar).OrderBy(s => s.Position)];

    public static TabStops Default { get; } = new([], 96);

    public TabStop Next(double x)
    {
        foreach (var stop in _stops)
            if (stop.Position > x + 0.01) return stop;
        var interval = defaultInterval < 1 ? 96 : defaultInterval;
        return new TabStop((Math.Floor((x + 0.01) / interval) + 1) * interval);
    }
}

/// <summary>字形の並びを、幅に合わせて行に分ける。行ごとに幅・始まりを変えられる（図の回り込み・字下げ）。</summary>
internal sealed class LineBreaker(Glyph[] glyphs, TabStops tabs)
{
    private const double Tolerance = 0.02;

    public int Position { get; private set; }

    public bool AtEnd => Position >= glyphs.Length;

    /// <summary>
    /// 行に収めるために、句読点・閉じかっこの後ろの空きを詰めてよい（Word の「追い込み」）。次の 1 文字がわずかに入らないときだけ使う。
    /// </summary>
    public bool CompressPunctuation { get; init; }

    /// <summary>前に組んだ行をやり直す（使える幅が、行の高さで変わったとき）。</summary>
    public void Rewind(int position) => Position = position;

    /// <summary>
    /// 次の行。origin はタブの基準から見た行の左端、width は使える幅。1 文字も入らなくても、1 文字は進む
    /// （必ず進むので、止まらなくなることはない）。
    /// </summary>
    public TextLine Next(double origin, double width)
    {
        var start = Position;
        var advances = new List<double>();
        List<(int Index, TabStop Stop)>? leaders = null;
        double x = 0;
        var end = glyphs.Length;
        var lastBreak = -1;
        var breakKind = -1;
        var compressed = false;
        for (var i = start; i < glyphs.Length; i++)
        {
            ref readonly var glyph = ref glyphs[i];
            if (glyph.Kind == GlyphKind.Break)
            {
                advances.Add(0);
                end = i + 1;
                breakKind = i;
                break;
            }
            var advance = glyph.Advance;
            if (glyph.Kind == GlyphKind.Tab)
            {
                var stop = tabs.Next(origin + x);
                advance = Math.Max(0, stop.Position - origin - x);
                if (stop.Alignment is TabAlignment.Center or TabAlignment.Right or TabAlignment.Decimal)
                    advance = Math.Max(0, Math.Min(advance, width - x) - Following(i + 1, stop.Alignment));
                if (stop.Leader != '\0') (leaders ??= []).Add((i - start, stop));
                // 右端を越えるタブは次の行へ送る（行の頭なら、幅いっぱいにして進む）
                if (x + advance > width + Tolerance && stop.Alignment == TabAlignment.Left)
                {
                    if (x > 0 && lastBreak >= start)
                    {
                        end = lastBreak + 1;
                        break;
                    }
                    advance = Math.Max(0, width - x);
                }
            }
            else if (glyph.Kind is not (GlyphKind.Space or GlyphKind.Anchor) && x + advance - Math.Max(0, glyph.Style.Spacing) > width + Tolerance && !(glyph.CanHang && x <= width + Tolerance))
            {
                if (CompressPunctuation && !compressed && x < width - 0.5 && glyph.CanBreakAfter && Compress(start, i, advances, x + advance - width))
                {
                    compressed = true;
                    lastBreak = i;
                    x = width;
                    continue;
                }
                end = lastBreak >= start ? lastBreak + 1 : Math.Max(i, start + 1);
                if (end > i) advances.Add(advance);
                break;
            }
            advances.Add(advance);
            x += advance;
            if (glyph.CanBreakAfter) lastBreak = i;
        }
        Position = end;
        return new TextLine(glyphs, start, end, advances, leaders, breakKind);
    }

    /// <summary>start から last までの句読点の後ろを、合わせて amount だけ詰める。足りなければ何もせず false。</summary>
    private bool Compress(int start, int last, List<double> advances, double amount)
    {
        double Room(int i) => glyphs[i].IsEastAsian && TextShaper.IsClosing(glyphs[i].CodePoint) ? Math.Max(0, (i < last ? advances[i - start] : glyphs[i].Advance) - glyphs[i].Size * 0.5) : 0;
        double total = 0;
        for (var i = start; i <= last; i++) total += Room(i);
        if (total < amount || total < 0.01) return false;
        var ratio = amount / total;
        advances.Add(glyphs[last].Advance - Room(last) * ratio);
        for (var i = start; i < last; i++) advances[i - start] -= Room(i) * ratio;
        return true;
    }

    /// <summary>右揃え・中央揃え・小数点揃えのタブで、後ろに続く文字の幅のうち、タブの位置より左に来る分。</summary>
    private double Following(int index, TabAlignment alignment)
    {
        double width = 0, spaces = 0;
        for (var i = index; i < glyphs.Length; i++)
        {
            ref readonly var glyph = ref glyphs[i];
            if (glyph.Kind is GlyphKind.Tab or GlyphKind.Break) break;
            if (alignment == TabAlignment.Decimal && glyph.CodePoint is '.' or '．') break;
            if (glyph.Kind == GlyphKind.Space)
            {
                spaces += glyph.Advance;
                continue;
            }
            width += spaces + glyph.Advance;
            spaces = 0;
        }
        return alignment == TabAlignment.Center ? width / 2 : width;
    }
}
