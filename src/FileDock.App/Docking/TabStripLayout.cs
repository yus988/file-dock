namespace FileDock.App.Docking;

/// <summary>タブ 1 つの置き場所（行・行の中の x・幅。x はスクロール前）。</summary>
public readonly record struct TabSlot(int Row, double X, double Width);

/// <summary>タブ帯の並べ方の結果。Scrolls = 最大行数でも収まらず横スクロールになる（ExtentWidth が帯の幅を超える）。</summary>
public sealed record TabStripArrangement(IReadOnlyList<TabSlot> Slots, int Rows, double ExtentWidth, bool Scrolls);

/// <summary>
/// タブ帯の並べ方（DESIGN 4.1）。座標だけを扱う（テスト対象）。
/// 収まれば各タブの本来の幅で 1 行。収まらなければ全タブを同じ幅に縮め（最小 MinTabWidth まで）、
/// それでも収まらなければ折り返す（各行のタブ数をそろえ、埋まった行は帯の幅いっぱい。端がそろう）。
/// 最大行数でも収まらなければ、その行数のまま最小幅で並べて横スクロールにする。行数は帯の幅だけで決まる（高さに依存しない）。
/// </summary>
public static class TabStripLayout
{
    /// <summary>縮めたときの最小幅（アイコン + 3 文字ほど + 閉じるボタン）。</summary>
    public const double MinTabWidth = 90;

    public const int MaxRowsLimit = 5;

    /// <param name="natural">各タブの本来の幅（縮めないときの幅）。</param>
    /// <param name="available">帯の幅。無限大なら本来の幅で 1 行。</param>
    /// <param name="wrap">折り返す（false なら 1 行。最小幅でも収まらなければ横スクロール）。</param>
    /// <param name="maxRows">折り返すときの最大行数（1〜5 に丸める）。</param>
    public static TabStripArrangement Compute(IReadOnlyList<double> natural, double available, bool wrap, int maxRows, double minWidth = MinTabWidth)
    {
        var n = natural.Count;
        if (n == 0) return new TabStripArrangement([], 1, 0, false);

        var total = natural.Sum();
        if (double.IsNaN(available) || double.IsInfinity(available) || total <= available + 0.5)
        {
            var slots = new TabSlot[n];
            var x = 0.0;
            for (var i = 0; i < n; i++)
            {
                slots[i] = new TabSlot(0, x, natural[i]);
                x += natural[i];
            }
            return new TabStripArrangement(slots, 1, x, double.IsFinite(available) && x > available + 0.5);
        }

        var rowLimit = wrap ? Math.Clamp(maxRows, 1, MaxRowsLimit) : 1;
        var perRow = Math.Max(1, (int)Math.Floor((available + 0.5) / minWidth));
        var rows = (n + perRow - 1) / perRow;
        if (rows <= rowLimit)
        {
            // 各行のタブ数をそろえる（15 個・1 行 8 個なら 8 + 7。最後の行だけ足りない）。幅は帯の幅 / 1 行の数
            var columns = (n + rows - 1) / rows;
            var slots = new TabSlot[n];
            for (var i = 0; i < n; i++)
            {
                var col = i % columns;
                // 端を整数にそろえ、隣り合うタブの境目に隙間・重なりを作らない
                var left = Math.Round(col * available / columns);
                var right = Math.Round((col + 1) * available / columns);
                slots[i] = new TabSlot(i / columns, left, right - left);
            }
            return new TabStripArrangement(slots, rows, available, false);
        }

        // 最大行数でも収まらない: その行数のまま最小幅で並べ、横スクロール
        var scrollColumns = (n + rowLimit - 1) / rowLimit;
        var scrollRows = (n + scrollColumns - 1) / scrollColumns;
        var scrollSlots = new TabSlot[n];
        for (var i = 0; i < n; i++) scrollSlots[i] = new TabSlot(i / scrollColumns, i % scrollColumns * minWidth, minWidth);
        return new TabStripArrangement(scrollSlots, scrollRows, scrollColumns * minWidth, true);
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
