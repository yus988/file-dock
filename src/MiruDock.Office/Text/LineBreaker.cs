namespace MiruDock.Office.Text;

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

    // 詰めるか広げるかを比べるときに、1 文字の後ろで広げられるとみなす量（文字の大きさに対する割合。Word の折り返しから求めた値）
    private const double MinimumSpread = 0.0165;

    public int Position { get; private set; }

    public bool AtEnd => Position >= glyphs.Length;

    /// <summary>
    /// 行に収めるために、句読点・閉じかっこの後ろの空きを詰めてよい（Word の「追い込み」）。次の 1 文字がわずかに入らないときだけ使う。
    /// </summary>
    public bool CompressPunctuation { get; init; }

    /// <summary>入りきらない語のために、行の中の空白と、日本語と英数字の間の空きを詰める（Word 2013 からの両端揃え）。</summary>
    public bool ShrinksSpaces { get; init; }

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
            else if (glyph.Kind is not (GlyphKind.Space or GlyphKind.Anchor) && x + advance - Math.Max(0, glyph.Style.Spacing) > width + Tolerance)
            {
                if ((CompressPunctuation || ShrinksSpaces) && !compressed && Fit(start, i, lastBreak, x, width, advances) is { } fit)
                {
                    compressed = true;
                    (i, lastBreak, x) = (fit.Last, fit.Last, fit.X);
                    continue;
                }
                if (glyph.CanHang && x <= width + Tolerance)
                {
                    advances.Add(advance);
                    x += advance;
                    if (glyph.CanBreakAfter) lastBreak = i;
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

    /// <summary>
    /// 幅を越える文字 i（英単語なら、その語の終わりまで）を、行の中の空きを詰めて入れる。入らなければ何もせず null。
    /// 詰める順は、行末の閉じかっこの後ろ → 空白 → 句読点の後ろ → 日本語と英数字の間（Word の出力を測ったもの）。
    /// </summary>
    private (int Last, double X)? Fit(int start, int i, int lastBreak, double x, double width, List<double> advances)
    {
        // 残りがほとんど無いところへは、詰めて入れない
        if (lastBreak >= i - 1 && x >= width - 0.5 || TextShaper.IsClosing(glyphs[i].CodePoint) && Kinsoku.CanHang(glyphs[i].CodePoint)) return null;
        var last = i;
        var end = x + glyphs[i].Advance;
        while (!glyphs[last].CanBreakAfter)
        {
            if (last + 1 >= glyphs.Length || glyphs[last + 1].Kind is GlyphKind.Space or GlyphKind.Break or GlyphKind.Tab || CompressPunctuation && glyphs[last + 1].CanHang) break;
            if (glyphs[++last].Kind != GlyphKind.Text || end > width * 2) return null;
            end += glyphs[last].Advance;
        }
        var amount = end - Math.Max(0, glyphs[last].Style.Spacing) - width;
        // 次がぶら下げられる句読点なら、その半分までを入れられるかを先に見る。入らなければ、句読点はぶら下げる
        if (CompressPunctuation && last + 1 < glyphs.Length && glyphs[last + 1].CanHang && !glyphs[last].CanBreakAfter)
        {
            if (Capacity(start, last + 1, out var together) && amount + glyphs[last + 1].Advance - together.Half <= together.Total)
            {
                if (!IsWorth(start, lastBreak, width, advances, amount + glyphs[last + 1].Advance - together.Half, together)) return null;
            }
            // ぶら下げるときは、少し強めに詰めてでも入れる（0.7 は、Word の折り返しから求めた値）
            else if (!Capacity(start, last, out var alone) || amount > alone.Total || !IsWorth(start, lastBreak, width, advances, amount * 0.7, alone))
            {
                return null;
            }
        }
        else if (!Capacity(start, last, out var room) || amount > room.Half + room.Total || !IsWorth(start, lastBreak, width, advances, amount - room.Half, room))
        {
            return null;
        }
        Capacity(start, last, out var rooms);
        for (var k = i; k <= last; k++) advances.Add(glyphs[k].Advance);
        advances[last - start] -= rooms.Half;
        amount -= rooms.Half;
        for (var stage = 0; stage < 3 && amount > 0; stage++)
        {
            var room = rooms[stage];
            if (room <= 0) continue;
            var ratio = Math.Min(1, amount / room);
            for (var k = start; k < last; k++) advances[k - start] -= Room(k, stage) * ratio;
            amount -= room * ratio;
        }
        return (last, Math.Min(width, width + amount));
    }

    /// <summary>行の中で詰められる量。Half は、行末の閉じかっこの後ろの半分。</summary>
    private readonly record struct Rooms(double Half, double Spaces, double Punctuation, double AutoSpace)
    {
        public double Total => Spaces + Punctuation + AutoSpace;

        public double this[int stage] => stage switch { 0 => Spaces, 1 => Punctuation, _ => AutoSpace };
    }

    private bool Capacity(int start, int last, out Rooms rooms)
    {
        double spaces = 0, punctuation = 0, auto = 0;
        for (var k = start; k < last; k++) (spaces, punctuation, auto) = (spaces + Room(k, 0), punctuation + Room(k, 1), auto + Room(k, 2));
        rooms = new Rooms(CompressPunctuation && TextShaper.IsClosing(glyphs[last].CodePoint) ? HalfOf(glyphs[last]) : 0, spaces, punctuation, auto);
        return rooms.Half + rooms.Total > 0;
    }

    /// <summary>句読点を強く詰めるより、手前で折って少し広げる方がましなら false。</summary>
    private bool IsWorth(int start, int lastBreak, double width, List<double> advances, double amount, Rooms rooms)
    {
        if (rooms.Punctuation <= 0 || lastBreak < start || amount <= rooms.Spaces) return true;
        double rest = width, stretch = 0;
        for (var k = start; k <= lastBreak; k++)
        {
            rest -= advances[k - start];
            stretch += glyphs[k].Size * MinimumSpread + (glyphs[k].Kind == GlyphKind.Space ? glyphs[k].Advance : glyphs[k].AutoSpace);
        }
        return rest / stretch >= (amount - rooms.Spaces) / (rooms.Punctuation + rooms.AutoSpace);
    }

    private static double HalfOf(in Glyph glyph) => glyph.Advance >= glyph.Size * 0.9 ? glyph.Advance - glyph.Size * 0.5 : 0;

    /// <summary>k の文字の後ろで詰められる量。</summary>
    private double Room(int k, int stage)
    {
        ref readonly var glyph = ref glyphs[k];
        return stage switch
        {
            0 when !ShrinksSpaces || glyph.Kind != GlyphKind.Space => 0,
            // 全角の空白は、4 分の 1 の幅まで詰まる
            0 => glyph.Advance * (glyph.CodePoint == 0x3000 ? 0.75 : 0.25),
            1 when !CompressPunctuation => 0,
            // 詰まるのは、全角の幅のものだけ（字幅の決まっていない書体の句読点は、はじめから狭い）
            1 when glyph.IsEastAsian && TextShaper.IsClosing(glyph.CodePoint) => HalfOf(glyph),
            // 始めのかっこの前の空き（かっこが続くところは、もう詰めてある）
            1 => glyph.Kind == GlyphKind.Text && !TextShaper.IsOpening(glyph.CodePoint) && k + 1 < glyphs.Length && TextShaper.IsOpening(glyphs[k + 1].CodePoint) ? HalfOf(glyphs[k + 1]) : 0,
            _ => ShrinksSpaces ? glyph.AutoSpace * 0.5 : 0,
        };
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
