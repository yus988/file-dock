using System.Windows;
using System.Windows.Media;

namespace FileDock.Office.Words.Layout;

/// <summary>置き終えたもの 1 つ（行・表の行・段落の囲みなど）。位置は、入っている枠の左上から。</summary>
internal abstract class PlacedItem(double top, double bottom)
{
    public double Top => top;

    public double Bottom => bottom;

    /// <summary>ページをまたぐときに、途中で切ってはいけないもの。</summary>
    public virtual bool IsSolid => true;

    public abstract void Draw(DrawingContext dc);
}

/// <summary>描き方だけを持つもの。</summary>
internal sealed class DrawnItem(double top, double bottom, Action<DrawingContext> draw) : PlacedItem(top, bottom)
{
    public override bool IsSolid => false;

    public override void Draw(DrawingContext dc) => draw(dc);
}

/// <summary>浮いている図。重なりの順（Order）に描く。</summary>
internal sealed record PlacedFigure(long Order, Action<DrawingContext> Draw);

/// <summary>組み終えた枠（ページの本文・表のセル・テキスト ボックス・ヘッダーなど）。</summary>
internal sealed class Frame
{
    public List<PlacedFigure> Behind { get; } = [];

    public List<PlacedItem> Items { get; } = [];

    public List<PlacedFigure> Front { get; } = [];

    public double Height { get; set; }

    /// <summary>中身の右端（幅を中身に合わせる枠で使う）。</summary>
    public double ContentRight { get; set; }

    public void Draw(DrawingContext dc, double x, double y)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        DrawFigures(dc, Behind);
        foreach (var item in Items) item.Draw(dc);
        DrawFigures(dc, Front);
        dc.Pop();
    }

    public static void DrawFigures(DrawingContext dc, IEnumerable<PlacedFigure> figures)
    {
        // 同じ順なら、本文に出てきた順
        foreach (var figure in figures.OrderBy(f => f.Order)) figure.Draw(dc);
    }

    /// <summary>from から to までの部分だけを、上端を y にして描く。</summary>
    public void DrawPart(DrawingContext dc, double x, double y, double from, double to, double width)
    {
        if (from <= 0 && to >= Height)
        {
            Draw(dc, x, y);
            return;
        }
        // 横は切らない（ぶら下げの文字など、はみ出してよいものがあるため）
        dc.PushClip(new RectangleGeometry(Rects.Of(x - 1000, y, width + 2000, Math.Max(0, to - from))));
        Draw(dc, x, y - from);
        dc.Pop();
    }

    /// <summary>from から始めて高さ height に入る、切れ目の位置。1 行も入らなければ from。</summary>
    public double BreakAt(double from, double height)
    {
        var limit = from + height + 0.05;
        if (Height <= limit) return Height;
        var solid = Items.Where(i => i.IsSolid && i.Top >= from - 0.05).ToList();
        var count = solid.FindIndex(i => i.Bottom > limit);
        if (count < 0) return solid.Count == 0 ? from : solid.Max(i => i.Bottom);
        return KeepLines(solid, count) is var kept and > 0 ? Math.Min(solid[kept - 1].Bottom, solid[kept].Top) : from;
    }

    /// <summary>段落の最初・最後の 1 行だけが離れないように、切れ目を前へ動かす。</summary>
    private static int KeepLines(List<PlacedItem> items, int count)
    {
        while (count > 0 && items[count - 1] is LineItem before && items[count] is LineItem after && ReferenceEquals(before.Paragraph, after.Paragraph))
        {
            var paragraph = after.Paragraph;
            if (paragraph.Format.WidowControl == false && paragraph.Format.KeepLines != true) break;
            bool startsHere = before.Line.Start == 0, endsHere = count + 1 >= items.Count || items[count + 1] is not LineItem next || !ReferenceEquals(next.Paragraph, paragraph);
            if (!startsHere && !endsHere && paragraph.Format.KeepLines != true) break;
            count--;
            if (!startsHere && endsHere && count > 0 && items[count - 1] is LineItem { Line.Start: > 0 }) break;
        }
        return count;
    }
}
