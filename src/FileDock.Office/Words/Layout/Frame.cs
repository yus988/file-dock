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
        dc.PushClip(new RectangleGeometry(new Rect(x - 1000, y, width + 2000, Math.Max(0, to - from))));
        Draw(dc, x, y - from);
        dc.Pop();
    }

    /// <summary>from から始めて高さ height に入る、切れ目の位置。1 行も入らなければ from。</summary>
    public double BreakAt(double from, double height)
    {
        var limit = from + height + 0.05;
        if (Height <= limit) return Height;
        var result = from;
        foreach (var item in Items)
        {
            if (!item.IsSolid || item.Top < from - 0.05) continue;
            if (item.Bottom > limit) return Math.Min(result, item.Top);
            result = Math.Max(result, item.Bottom);
        }
        return result;
    }
}
