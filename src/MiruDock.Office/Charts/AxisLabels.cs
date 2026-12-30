using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Text;

namespace MiruDock.Office.Charts;

/// <summary>
/// 軸の目盛りの文字。Items は、軸の始まりを 0・終わりを 1 とした位置と文字。Angle は回す角度（度。負は反時計回り）。
/// </summary>
internal sealed class AxisLabels
{
    public static AxisLabels None { get; } = new();

    public IReadOnlyList<(double Position, ChartText Text)> Items { get; init; } = [];

    /// <summary>外側の段の項目名（段ごとに、範囲と名前）。</summary>
    public IReadOnlyList<List<(double From, double To, ChartText Text)>> Outer { get; init; } = [];

    public double Angle { get; init; }

    public double FontSize { get; init; } = 1;

    public double LineHeight { get; init; }

    public bool IsEmpty => Items.Count == 0;

    /// <summary>軸の線から文字までの空き。横の軸の下は文字の大きさの 0.64 倍、縦の軸の横は 0.925 倍（PowerPoint の出力から）。</summary>
    public double Gap(bool horizontalAxis) => FontSize * (horizontalAxis ? 0.64 : 0.925);

    /// <summary>軸の線に直交する向きの大きさ（空きを含まない）。</summary>
    public double Depth(bool horizontalAxis)
    {
        double depth = 0;
        double sin = Math.Abs(Math.Sin(Angle * Math.PI / 180)), cos = Math.Abs(Math.Cos(Angle * Math.PI / 180));
        foreach (var (_, text) in Items) depth = Math.Max(depth, horizontalAxis ? text.Width * sin + text.Height * cos : text.Width * cos + text.Height * sin);
        return depth + Outer.Count * LineHeight;
    }

    /// <summary>横の軸の文字が、位置 position の点から左・右へはみ出す大きさ。</summary>
    private (double Left, double Right) Reach(ChartText text)
    {
        if (Angle == 0) return (text.Width / 2, text.Width / 2);
        double sin = Math.Abs(Math.Sin(Angle * Math.PI / 180)), cos = Math.Abs(Math.Cos(Angle * Math.PI / 180));
        if (cos < 0.02) return (text.Height / 2, text.Height / 2);
        double far = text.Width * cos + text.Height / 2 * sin, near = text.Height / 2 * sin;
        return Angle < 0 ? (far, near) : (near, far);
    }

    /// <summary>横の軸の両端で、軸の外へ出る大きさ。length は軸の長さ。</summary>
    public (double Left, double Right) Overhang(double length)
    {
        double left = 0, right = 0;
        foreach (var (position, text) in Items)
        {
            var (l, r) = Reach(text);
            left = Math.Max(left, l - position * length);
            right = Math.Max(right, r - (1 - position) * length);
        }
        return (left, right);
    }

    /// <summary>描く。line は軸の線の位置（横の軸なら y、縦の軸なら x）、outward は文字を置く向き（下・右が +1、上・左が -1）。</summary>
    public void Draw(DrawingContext dc, bool horizontalAxis, Func<double, double> place, double line, int outward)
    {
        var gap = Gap(horizontalAxis);
        var innerDepth = Depth(horizontalAxis) - Outer.Count * LineHeight;
        foreach (var (position, text) in Items)
        {
            var at = place(position);
            if (!horizontalAxis)
            {
                var half = (Angle == 0 ? text.Width : Math.Abs(text.Width * Math.Cos(Angle * Math.PI / 180)) + Math.Abs(text.Height * Math.Sin(Angle * Math.PI / 180))) / 2;
                text.DrawCentered(dc, new Point(line + outward * (gap + half), at), Angle);
                continue;
            }
            double radians = Angle * Math.PI / 180, sin = Math.Abs(Math.Sin(radians)), cos = Math.Abs(Math.Cos(radians));
            var middle = line + outward * (gap + (text.Width * sin + text.Height * cos) / 2);
            // 斜めの文字は、軸に近い方の端を目盛りに合わせる
            var x = at;
            if (Angle != 0 && cos > 0.02) x += Math.Sign(Angle) * outward * text.Width / 2 * cos;
            text.DrawCentered(dc, new Point(x, middle), Angle);
        }
        for (var level = 0; level < Outer.Count && horizontalAxis; level++)
        {
            var y = line + outward * (gap + innerDepth + (level + 0.5) * LineHeight);
            foreach (var (from, to, text) in Outer[level]) text.DrawCentered(dc, new Point((place(from) + place(to)) / 2, y));
        }
    }

    // ---- 項目の軸の組み方 ----

    /// <summary>
    /// 項目名を組む。横に入らなければ、空白で折り返す → 斜め（45 度）→ 縦 の順に試す。斜め・縦でも重なるなら、いくつかおきに出す。
    /// slot は 1 項目の幅。turned なら、入っても横には置かない（前の計算で横に入らなかったとき。行き来して決まらないのを防ぐ）。
    /// </summary>
    public static AxisLabels Categories(IReadOnlyList<string> names, Func<int, double> position, double slot, CharStyle style, double? rotation, int? skip, bool turned, double maxDepth, CancellationToken cancellationToken)
    {
        if (names.Count == 0 || slot <= 0) return None;
        // 多すぎるときは、測る前に間引く（1 つの幅が 1 DIP を切るほど細かい）
        var coarse = skip ?? Math.Max(1, (int)Math.Ceiling(style.Size * 0.5 / slot));
        double widest = 0, word = 0, height = 0;
        for (var i = 0; i < names.Count; i += coarse)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = ChartText.Create(names[i], style);
            (widest, height) = (Math.Max(widest, text.Width), Math.Max(height, text.Height));
            if (rotation is null && text.Width > slot) word = Math.Max(word, ChartText.WidestWord(names[i], style));
        }
        var angle = rotation ?? 0;
        var wrap = double.PositiveInfinity;
        var step = skip ?? 1;
        var room = slot * step;
        if (rotation is null && (turned || widest > room))
        {
            if (!turned && word <= room && names.Count <= 200)
            {
                wrap = room;
            }
            else
            {
                int diagonal = (int)Math.Ceiling(height * Math.Sqrt(2) / room - 1e-6), upright = (int)Math.Ceiling(style.Size * 1.22 / room - 1e-6);
                angle = diagonal <= upright ? -45 : -90;
                if (skip is null) step = Math.Max(1, Math.Min(diagonal, upright));
            }
        }
        else if (rotation is { } fixedAngle && skip is null)
        {
            var sin = Math.Abs(Math.Sin(fixedAngle * Math.PI / 180));
            var need = sin < 0.02 ? widest : Math.Min(widest, style.Size * 1.22 / sin);
            step = Math.Max(1, (int)Math.Ceiling(need / slot - 1e-6));
            if (sin < 0.02 && step > 1 && word <= slot) (step, wrap) = (1, slot);
        }
        // 長い名前は、図を押しつぶさない長さで折り返す
        if (angle != 0) wrap = Math.Max(style.Size * 3, maxDepth);
        var items = new List<(double, ChartText)>();
        for (var i = 0; i < names.Count; i += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (names[i].Length > 0) items.Add((position(i), ChartText.Create(names[i], style, wrap)));
        }
        return new AxisLabels { Items = items, Angle = angle, FontSize = style.Size, LineHeight = ChartText.LineHeight(style) };
    }

    public AxisLabels With(IReadOnlyList<List<(double, double, ChartText)>> outer) => new() { Items = Items, Angle = Angle, FontSize = FontSize, LineHeight = LineHeight, Outer = outer };

    /// <summary>tickLblPos。</summary>
    public static string Side(XElement axis) => axis.Child("tickLblPos").Attr("val") ?? "nextTo";
}
