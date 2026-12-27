namespace FileDock.App.Docking;

/// <summary>タブ 1 つの置き場所（行・行の中の x・幅。x はスクロール前）。</summary>
public readonly record struct TabSlot(int Row, double X, double Width);

/// <summary>タブ帯の並べ方の結果。Rows は帯の高さの行数。Scrolls = 最大行数でも収まらず横スクロールになる（ExtentWidth が帯の幅を超える）。</summary>
public sealed record TabStripArrangement(IReadOnlyList<TabSlot> Slots, int Columns, int Rows, double ExtentWidth, bool Scrolls);

/// <summary>
/// タブ帯の並べ方（DESIGN 4.1）。座標だけを扱う（テスト対象）。
/// 格子に並べる: 列の数と幅は帯の幅だけで決まり、タブの数・名前の長さでは変わらない（開いても閉じても、ほかのタブの大きさが変わらない）。
/// 左上から順に埋め、行が埋まったら折り返す。最大行数でも入らない数になったら列を増やし（最小 MinTabWidth まで）、それでも入らなければ横スクロールにする。
/// </summary>
public static class TabStripLayout
{
    /// <summary>列を増やしたときの最小幅（アイコン + 3 文字ほど + 閉じるボタン）。</summary>
    public const double MinTabWidth = 90;

    /// <summary>タブの幅の既定（設定 AppSettings.TabWidth）。</summary>
    public const double DefaultTabWidth = 140;

    /// <summary>右端をそろえるために広げてよい割合。4 列以上なら、いつも端がそろう。</summary>
    public const double MaxStretch = 1.25;

    public const int MaxRowsLimit = 5;

    /// <param name="count">タブの数。</param>
    /// <param name="available">帯の幅。無限大なら 1 行。</param>
    /// <param name="wrap">折り返す（false なら 1 行。最小幅でも収まらなければ横スクロール）。</param>
    /// <param name="maxRows">折り返すときの最大行数（1〜5 に丸める）。</param>
    /// <param name="tabWidth">タブの幅の目安。帯の右端がそろうように、少し広げる。</param>
    /// <param name="hold">続けて閉じている間、保っておく並べ方（列と行を減らさない）。</param>
    public static TabStripArrangement Compute(int count, double available, bool wrap, int maxRows, double tabWidth = DefaultTabWidth, TabStripArrangement? hold = null)
    {
        tabWidth = Math.Max(MinTabWidth, tabWidth);
        if (count <= 0) return new TabStripArrangement([], 1, 1, 0, false);
        if (double.IsNaN(available) || double.IsInfinity(available)) return Place(count, count, 1, tabWidth, false);
        available = Math.Max(1, available);

        var rowLimit = wrap ? Math.Clamp(maxRows, 1, MaxRowsLimit) : 1;
        var needed = (count + rowLimit - 1) / rowLimit;
        var most = Fit(available, MinTabWidth);
        if (needed > most || hold is { Scrolls: true })
        {
            // 最大行数でも収まらない: その行数のまま最小幅で並べ、横スクロール
            var wide = Math.Max(needed, hold?.Columns ?? 0);
            return Place(count, wide, Rows(wide), MinTabWidth, true);
        }
        var columns = Math.Max(Fit(available, tabWidth), needed);
        if (hold is not null) columns = Math.Max(columns, Math.Min(hold.Columns, most));
        return Place(count, columns, Rows(columns), Math.Min(available / columns, tabWidth * MaxStretch), false);

        int Rows(int perRow) => Math.Max((count + perRow - 1) / perRow, hold?.Rows ?? 1);
        static int Fit(double width, double one) => Math.Max(1, (int)Math.Floor((width + 0.5) / one));
    }

    private static TabStripArrangement Place(int count, int columns, int rows, double width, bool scrolls)
    {
        var slots = new TabSlot[count];
        for (var i = 0; i < count; i++)
        {
            // 端を整数にそろえ、隣り合うタブの境目に隙間・重なりを作らない
            var left = Math.Round(i % columns * width);
            var right = Math.Round((i % columns + 1) * width);
            slots[i] = new TabSlot(i / columns, left, right - left);
        }
        return new TabStripArrangement(slots, columns, rows, Math.Round(Math.Min(count, columns) * width), scrolls);
    }

    /// <summary>横スクロールの位置を、[left, left+width] が見える範囲に寄せる（見えていれば変えない）。</summary>
    public static double OffsetToShow(double offset, double left, double width, double viewport, double extent)
    {
        var max = Math.Max(0, extent - viewport);
        if (left < offset) offset = left;
        else if (left + width > offset + viewport) offset = left + width - viewport;
        return Math.Clamp(offset, 0, max);
    }
}
