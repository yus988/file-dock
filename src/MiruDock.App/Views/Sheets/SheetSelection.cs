using System.Text;
using MiruDock.Documents.Sheets;

namespace MiruDock.App.Views.Sheets;

/// <summary>選んだ範囲の集計。Count は中身のあるセルの数、NumberCount はそのうち合計・平均の対象の数。</summary>
internal readonly record struct SheetSummary(int Count, int NumberCount, double Sum, NumberFormat? Format)
{
    /// <summary>「平均: 2　個数: 3　合計: 6」。数値が無ければ個数だけ、何も無ければ空。</summary>
    public string Describe()
    {
        if (Count == 0) return string.Empty;
        var count = $"個数: {Count:N0}";
        return NumberCount == 0 ? count : $"平均: {Text(Sum / NumberCount)}　{count}　合計: {Text(Sum)}";
    }

    // Excel と同じく、選んだ所の表示形式（¥・% など）で出す。標準のものは桁区切りだけ付ける
    private string Text(double value)
    {
        if (Format is { IsGeneral: false }) return Format.Format(value).Text.Trim();
        return Math.Abs(value) < 1e15 ? value.ToString("#,##0.##########") : value.ToString("G15");
    }
}

/// <summary>選んだ範囲の文字・集計を作る（画面の状態に依存しない計算）。</summary>
internal static class SheetSelection
{
    /// <summary>結合したセルの一部だけを選ばないように広げる。</summary>
    public static CellRange ExpandToMerges(IReadOnlyList<CellRange> merges, CellRange range)
    {
        // 広げた先の結合でさらに広がることがある。結合が何万もあるファイルで長く回らないように、回数に上限を置く
        var rounds = 0;
        bool grown;
        do
        {
            grown = false;
            foreach (var merge in merges)
            {
                if (!merge.Intersects(range)) continue;
                var union = range.Union(merge);
                grown |= union != range;
                range = union;
            }
        } while (grown && ++rounds < 100);
        return range;
    }

    /// <summary>
    /// タブ区切り（行の区切りは CRLF）。表示している文字のまま。非表示の行・列は含めない（絞り込んだ表で、見えている行だけを取るため）。
    /// タブ・改行・引用符を含むセルは、Excel と同じく引用符で囲む。
    /// </summary>
    public static string ToText(SheetLayout layout, CellRange range)
    {
        var sheet = layout.Sheet;
        range = Clamp(sheet, range);
        var sb = new StringBuilder();
        var firstRow = true;
        for (var row = range.Top; row <= range.Bottom; row++)
        {
            if (layout.Rows.IsHidden(row)) continue;
            if (!firstRow) sb.Append("\r\n");
            firstRow = false;
            var firstColumn = true;
            for (var column = range.Left; column <= range.Right; column++)
            {
                if (layout.Columns.IsHidden(column)) continue;
                if (!firstColumn) sb.Append('\t');
                firstColumn = false;
                var text = sheet.DisplayText(row, column);
                if (range.IsSingle) return text;
                if (text.AsSpan().IndexOfAny('\t', '\n', '"') >= 0) sb.Append('"').Append(text.Replace("\"", "\"\"")).Append('"');
                else sb.Append(text);
            }
        }
        return sb.ToString();
    }

    public static SheetSummary Summarize(SheetLayout layout, CellRange range)
    {
        var sheet = layout.Sheet;
        range = Clamp(sheet, range);
        int count = 0, numbers = 0;
        var sum = 0.0;
        NumberFormat? format = null;
        for (var row = range.Top; row <= range.Bottom; row++)
        {
            if (sheet.RowAt(row) is not { } data || layout.Rows.IsHidden(row)) continue;
            var cells = data.Cells;
            for (var i = data.IndexFrom(range.Left); i < cells.Length && cells[i].Column <= range.Right; i++)
            {
                ref readonly var cell = ref cells[i];
                if (cell.Kind == CellKind.Empty || layout.Columns.IsHidden(cell.Column)) continue;
                count++;
                if (cell.Kind != CellKind.Number) continue;
                var cellFormat = sheet.StyleOf(cell).Format;
                // 日付を足しても意味が無いので、合計・平均には入れない（経過時間は入れる）
                if (cellFormat.HasCalendar) continue;
                format ??= cellFormat;
                numbers++;
                sum += cell.Number;
            }
        }
        return new SheetSummary(count, numbers, sum, format);
    }

    // 行・列の全体を選んだ時に、何も無い端まで回らない
    private static CellRange Clamp(Sheet sheet, CellRange range) => range with
    {
        Bottom = Math.Max(range.Top, Math.Min(range.Bottom, sheet.RowCount - 1)),
        Right = Math.Max(range.Left, Math.Min(range.Right, sheet.ColumnCount - 1)),
    };
}
