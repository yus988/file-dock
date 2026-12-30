using System.Windows;
using MiruDock.Office.Words.Reading;

namespace MiruDock.Office.Words.Layout;

/// <summary>高さに限りの無い枠（セル・テキスト ボックス・ヘッダー・脚注）を組む。</summary>
internal static class FrameLayout
{
    // 図が先に置いた文字に掛かったときの、やり直しの上限
    private const int MaxRestarts = 8;

    /// <param name="geometry">図の位置の基準。無ければ、枠そのものを基準にする。</param>
    /// <param name="exclusions">枠の中の図がよける範囲（ヘッダーの図を本文がよけるために使う）。</param>
    public static Frame Create(WordDocument document, IReadOnlyList<Block> blocks, double width, bool vertical = false, FlowGeometry? geometry = null, FieldValues? fields = null, bool isCell = false,
        bool ignoreFrames = false, double x = 0, double y = 0, List<Exclusion>? exclusions = null, double linePitch = 0)
    {
        List<Exclusion> known = [];
        for (var attempt = 0; ; attempt++)
        {
            var frame = new Frame();
            var column = Rects.Of(x, y, width, 10_000);
            var flow = new Flow(document, frame) { Geometry = geometry ?? new FlowGeometry(column, column, column), IsCell = isCell, IsVertical = vertical, Fields = fields ?? FieldValues.Default, IgnoresFrames = ignoreFrames, LinePitch = linePitch };
            flow.Exclusions.AddRange(known);
            flow.StartColumn(x, width, y, double.PositiveInfinity, keepsSpace: true);
            Exclusion? overlap = null;
            for (var cursor = Cursor.Start; cursor.Block < blocks.Count;)
            {
                flow.Place(blocks, cursor, out var next);
                overlap = flow.Overlap;
                if (overlap is not null && attempt < MaxRestarts) break;
                cursor = next == cursor ? new Cursor(cursor.Block + 1) : next;
            }
            if (overlap is not null && attempt < MaxRestarts)
            {
                known.Add(overlap);
                continue;
            }
            frame.Height = flow.EndOfContent - y;
            exclusions?.AddRange(flow.Exclusions);
            return frame;
        }
    }
}
