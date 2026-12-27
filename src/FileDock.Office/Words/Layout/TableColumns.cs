using FileDock.Office.Text;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>
/// 表の列の幅を決める。Word が保存したファイルでは、組み終えた幅が tblGrid に残っているので、それが中身に足りていれば使う。
/// ほかのアプリが書いたもの（幅が仮の値）は、中身と指定から決め直す。
/// </summary>
internal static class TableColumns
{
    private const double Tolerance = 1.5;

    /// <param name="overhang">表が段の幅から左右にはみ出す分。</param>
    public static double[] Resolve(TableBlock table, double available, double overhang, Func<TableCell, (double Left, double Right)> margins, Func<TableCell, double, (double Minimum, double Maximum)> measure)
    {
        var count = table.Columns;
        var target = table.Format.Width?.Resolve(available);
        // Word 2010 までの決まりでは、割合の幅は、両側の余白が段の外へ出る分だけ広い
        if (target is not null && table.Format.Width is { Kind: WidthKind.Percent }) target += overhang;
        var preferred = new double?[count];
        foreach (var row in table.Rows)
            foreach (var cell in row.Cells)
                if (cell.Span == 1 && cell.Format.Width?.Resolve(target ?? available) is > 0 and var w) preferred[cell.Column] = Math.Max(preferred[cell.Column] ?? 0, w);

        var grid = table.Grid;
        var sum = grid.Sum();
        if (table.Format.IsFixed == true)
        {
            var widths = grid.Select((g, i) => g > 0 ? g : preferred[i] ?? 0).ToArray();
            // 幅の無い列は、残りを分け合う
            var missing = widths.Count(w => w <= 0);
            var rest = Math.Max(missing * 20, (target ?? available) - widths.Sum());
            return [.. widths.Select(w => w > 0 ? w : rest / missing)];
        }

        var (minimum, maximum) = Measure(table, margins, measure);
        var matches = target is { } t ? Math.Abs(sum - t) <= Math.Max(Tolerance, t * 0.02) : sum <= available + Math.Max(16, overhang + 2);
        if (sum > 0 && matches && Enumerable.Range(0, count).All(i => grid[i] > 0 && grid[i] >= minimum[i] - Tolerance)) return [.. grid];

        var result = new double[count];
        for (var i = 0; i < count; i++) result[i] = preferred[i] is { } p ? Math.Max(p, minimum[i]) : Math.Max(1, maximum[i]);
        var total = result.Sum();
        var limit = target ?? available;
        if (total > limit)
        {
            // 狭くできる分（最小の幅までの余り）に応じて縮める
            var room = result.Select((w, i) => Math.Max(0, w - minimum[i])).Sum();
            if (room > 0)
            {
                var ratio = Math.Min(1, (total - limit) / room);
                for (var i = 0; i < count; i++) result[i] -= Math.Max(0, result[i] - minimum[i]) * ratio;
            }
            var minimumTotal = result.Sum();
            if (minimumTotal > limit) for (var i = 0; i < count; i++) result[i] *= limit / minimumTotal;
        }
        else if (target is not null && total > 0)
        {
            // 広げるのは、幅の指定の無い列から
            var free = Enumerable.Range(0, count).Where(i => preferred[i] is null).ToList();
            if (free.Count == 0) free = [.. Enumerable.Range(0, count)];
            var freeTotal = free.Sum(i => result[i]);
            var extra = limit - total;
            foreach (var i in free) result[i] += freeTotal > 0 ? extra * result[i] / freeTotal : extra / free.Count;
        }
        return result;
    }

    /// <summary>列ごとの、いちばん長い語の幅と、折り返さないときの幅。</summary>
    private static (double[] Minimum, double[] Maximum) Measure(TableBlock table, Func<TableCell, (double Left, double Right)> margins, Func<TableCell, double, (double Minimum, double Maximum)> measure)
    {
        double[] minimum = new double[table.Columns], maximum = new double[table.Columns];
        var spanned = new List<(TableCell Cell, double Minimum, double Maximum)>();
        foreach (var row in table.Rows)
        {
            foreach (var cell in row.Cells)
            {
                if (cell.Continues) continue;
                var (left, right) = margins(cell);
                var (low, high) = measure(cell, left + right);
                if (cell.Span > 1)
                {
                    spanned.Add((cell, low, high));
                    continue;
                }
                minimum[cell.Column] = Math.Max(minimum[cell.Column], low);
                maximum[cell.Column] = Math.Max(maximum[cell.Column], high);
            }
        }
        foreach (var (cell, low, high) in spanned)
        {
            Widen(minimum, cell, low);
            Widen(maximum, cell, high);
        }
        return (minimum, maximum);

        void Widen(double[] widths, TableCell cell, double needed)
        {
            double have = 0;
            for (var i = cell.Column; i < cell.Column + cell.Span; i++) have += widths[i];
            if (needed <= have) return;
            // 足りない分は、ファイルに残っている列の幅の比で分ける
            var total = 0.0;
            for (var i = cell.Column; i < cell.Column + cell.Span; i++) total += table.Grid[i];
            for (var i = cell.Column; i < cell.Column + cell.Span; i++) widths[i] += (needed - have) * (total > 0 ? table.Grid[i] / total : have > 0 ? widths[i] / have : 1.0 / cell.Span);
        }
    }

    /// <summary>字形の並びの、折り返せない部分の最大の幅と、改行までの最大の幅。</summary>
    public static (double Word, double Line) Extent(ReadOnlySpan<Glyph> glyphs)
    {
        double word = 0, line = 0, longestWord = 0, longestLine = 0, spaces = 0;
        foreach (ref readonly var glyph in glyphs)
        {
            if (glyph.Kind == GlyphKind.Break)
            {
                (word, line, spaces) = (0, 0, 0);
                continue;
            }
            var advance = glyph.Kind == GlyphKind.Tab ? 48 : glyph.Advance;
            if (glyph.Kind == GlyphKind.Space)
            {
                spaces += advance;
            }
            else
            {
                word += advance;
                line += spaces + advance;
                spaces = 0;
            }
            longestWord = Math.Max(longestWord, word);
            longestLine = Math.Max(longestLine, line);
            if (glyph.CanBreakAfter) word = 0;
        }
        return (longestWord, longestLine);
    }
}
