using System.Windows;
using System.Windows.Media;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Figures;

/// <summary>数式の部品。基準線の左端を原点にして描く。</summary>
internal abstract class MathBox : IInlineObject
{
    public double Width { get; protected init; }

    public double Ascent { get; protected init; }

    public double Descent { get; protected init; }

    public abstract void Draw(DrawingContext dc, Point origin);

    protected static Pen Rule(CharStyle style)
    {
        var pen = new Pen(style.Fill ?? Brushes.Black, Math.Max(0.5, style.Size * 0.065)) { LineJoin = PenLineJoin.Miter };
        pen.Freeze();
        return pen;
    }
}

internal sealed class MathSpace : MathBox
{
    public MathSpace(double width) => Width = width;

    public override void Draw(DrawingContext dc, Point origin) { }
}

internal enum MathKind { Letter, Operator, Relation }

internal sealed class MathText : MathBox
{
    private readonly SmallLine _line;

    public MathText(string text, CharStyle style, MathKind kind = MathKind.Letter)
    {
        Kind = kind;
        _line = new SmallLine([new TextInline(text, style)]);
        Width = _line.Width;
        // Cambria Math は usWin の値がとても大きいので、実際に描いた範囲で決める
        var ink = Ink(_line);
        (Ascent, Descent) = ink.IsEmpty ? (style.Size * 0.5, 0) : (Math.Max(0, -ink.Top), Math.Max(0, ink.Bottom));
    }

    public MathKind Kind { get; }

    public static MathKind KindOf(char c) => c switch
    {
        '+' or '-' or '*' or '−' or '±' or '∓' or '×' or '÷' or '∙' or '⋅' or '∗' or '∪' or '∩' or '∧' or '∨' or '⊕' or '⊗' => MathKind.Operator,
        '=' or '<' or '>' or '≤' or '≥' or '≠' or '≈' or '≡' or '∼' or '≅' or '∝' or '∈' or '∉' or '⊂' or '⊃' or '⊆' or '⊇' or '→' or '←' or '↔' or '⇒' or '⇔' => MathKind.Relation,
        _ => MathKind.Letter,
    };

    public static Rect Ink(SmallLine line)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) line.Draw(dc, 0, 0);
        return drawing.Bounds;
    }

    public override void Draw(DrawingContext dc, Point origin) => _line.Draw(dc, origin.X, origin.Y);
}

/// <summary>総和・積分などの大きな記号。真ん中を、分数の線の高さに揃える。</summary>
internal sealed class MathSign : MathBox
{
    private readonly SmallLine _line;
    private readonly double _shift;

    public MathSign(string letter, MathContext context)
    {
        _line = new SmallLine([new TextInline(letter, context.Style with { Size = context.Size * (context.IsDisplay ? 1.6 : 1.15) })]);
        Width = _line.Width;
        var ink = MathText.Ink(_line);
        if (ink.IsEmpty) return;
        _shift = -context.Size * MathFraction.Axis - (ink.Top + ink.Bottom) / 2;
        (Ascent, Descent) = (-ink.Top - _shift, ink.Bottom + _shift);
    }

    public override void Draw(DrawingContext dc, Point origin) => _line.Draw(dc, origin.X, origin.Y + _shift);
}

/// <summary>文の中の式。文字の行と同じように、上下に空きが付く。</summary>
internal sealed class MathLine : MathBox
{
    private readonly MathBox _body;

    public MathLine(MathBox body, CharStyle style)
    {
        _body = body;
        (Width, Ascent, Descent) = (body.Width, body.Ascent + style.Size * 0.19, body.Descent + style.Size * 0.05);
    }

    public override void Draw(DrawingContext dc, Point origin) => _body.Draw(dc, origin);
}

/// <summary>式だけの段落の式。</summary>
internal sealed class MathDisplay : MathBox
{
    private readonly MathBox _body;

    public MathDisplay(MathBox body, CharStyle style, string alignment)
    {
        (_body, Alignment) = (body, alignment);
        (Width, Ascent, Descent) = (body.Width, body.Ascent + style.Size * 0.19, body.Descent + style.Size * 0.05);
    }

    /// <summary>段落の中の、横の揃え。</summary>
    public string Alignment { get; }

    public override void Draw(DrawingContext dc, Point origin) => _body.Draw(dc, origin);
}

internal sealed class MathRow : MathBox
{
    private readonly IReadOnlyList<MathBox> _boxes;

    public MathRow(IReadOnlyList<MathBox> boxes, double size)
    {
        _boxes = boxes;
        Width = boxes.Sum(b => b.Width);
        Ascent = boxes.Count == 0 ? size * 0.5 : boxes.Max(b => b.Ascent);
        Descent = boxes.Count == 0 ? 0 : boxes.Max(b => b.Descent);
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        foreach (var box in _boxes)
        {
            box.Draw(dc, origin);
            origin.X += box.Width;
        }
    }
}

/// <summary>分数。位置の決まりは、Cambria Math の MATH テーブルと Word の出力から。</summary>
internal sealed class MathFraction : MathBox
{
    /// <summary>分数の線の、基準線からの高さ（文字の大きさに対する割合）。</summary>
    public const double Axis = 0.29;

    private const double Thickness = 0.065;

    private readonly MathBox _top;
    private readonly MathBox _bottom;
    private readonly bool _bar;
    private readonly Brush _fill;
    private readonly double _size;
    private readonly double _raise;
    private readonly double _drop;

    public MathFraction(MathBox top, MathBox bottom, MathContext context, bool bar)
    {
        (_top, _bottom, _bar, _fill, _size) = (top, bottom, bar, context.Style.Fill ?? Brushes.Black, context.Size);
        var gap = _size * (context.IsDisplay ? 0.15 : 0.05);
        _raise = Math.Max(_size * (context.IsDisplay ? 0.8 : 0.62), _size * (Axis + Thickness / 2) + gap + top.Descent);
        _drop = Math.Max(_size * (context.IsDisplay ? 0.71 : 0.53), bottom.Ascent + gap - _size * (Axis - Thickness / 2));
        Width = Math.Max(top.Width, bottom.Width);
        Ascent = _raise + top.Ascent;
        Descent = _drop + bottom.Descent;
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        _top.Draw(dc, new Point(origin.X + (Width - _top.Width) / 2, origin.Y - _raise));
        _bottom.Draw(dc, new Point(origin.X + (Width - _bottom.Width) / 2, origin.Y + _drop));
        if (_bar) dc.DrawRectangle(_fill, null, new Rect(origin.X, origin.Y - _size * (Axis + Thickness / 2), Width, _size * Thickness));
    }
}

internal sealed class MathScript : MathBox
{
    private readonly MathBox _base;
    private readonly MathBox? _upper;
    private readonly MathBox? _lower;
    private readonly double _raise;
    private readonly double _drop;

    public MathScript(MathBox body, MathBox? upper, MathBox? lower, double size)
    {
        (_base, _upper, _lower) = (body, upper, lower);
        _raise = Math.Max(size * 0.33, body.Ascent - size * 0.4);
        _drop = Math.Max(size * 0.22, body.Descent + size * 0.05);
        Width = body.Width + Math.Max(upper?.Width ?? 0, lower?.Width ?? 0) + size * 0.05;
        Ascent = Math.Max(body.Ascent, upper is null ? 0 : _raise + upper.Ascent);
        Descent = Math.Max(body.Descent, lower is null ? 0 : _drop + lower.Descent);
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        _base.Draw(dc, origin);
        _upper?.Draw(dc, new Point(origin.X + _base.Width, origin.Y - _raise));
        _lower?.Draw(dc, new Point(origin.X + _base.Width, origin.Y + _drop));
    }
}

internal sealed class MathLimits : MathBox
{
    private readonly MathBox _base;
    private readonly MathBox? _upper;
    private readonly MathBox? _lower;
    private readonly double _gap;

    public MathLimits(MathBox body, MathBox? upper, MathBox? lower, double gap = 1)
    {
        (_base, _upper, _lower, _gap) = (body, upper, lower, gap);
        Width = Math.Max(body.Width, Math.Max(upper?.Width ?? 0, lower?.Width ?? 0));
        Ascent = body.Ascent + (upper is null ? 0 : Math.Max(0, gap + upper.Ascent + upper.Descent));
        Descent = body.Descent + (lower is null ? 0 : gap + lower.Ascent + lower.Descent);
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        _base.Draw(dc, new Point(origin.X + (Width - _base.Width) / 2, origin.Y));
        _upper?.Draw(dc, new Point(origin.X + (Width - _upper.Width) / 2, origin.Y - _base.Ascent - _gap - _upper.Descent));
        _lower?.Draw(dc, new Point(origin.X + (Width - _lower.Width) / 2, origin.Y + _base.Descent + _gap + _lower.Ascent));
    }
}

internal sealed class MathRadical : MathBox
{
    private readonly MathBox _body;
    private readonly MathBox? _degree;
    private readonly CharStyle _style;
    private readonly double _lead;

    public MathRadical(MathBox body, MathBox? degree, CharStyle style)
    {
        (_body, _degree, _style) = (body, degree, style);
        _lead = style.Size * 0.6 + Math.Max(0, (degree?.Width ?? 0) - style.Size * 0.3);
        Width = _lead + body.Width + style.Size * 0.1;
        Ascent = Math.Max(body.Ascent, style.Size * 0.6) + style.Size * 0.17;
        Descent = body.Descent + style.Size * 0.05;
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        double size = _style.Size, x = origin.X + _lead, top = origin.Y - Ascent + size * 0.05, bottom = origin.Y + Descent, height = bottom - top;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(x - size * 0.52, bottom - height * 0.45), false, false);
            g.PolyLineTo([new Point(x - size * 0.4, bottom - height * 0.5), new Point(x - size * 0.22, bottom), new Point(x - size * 0.02, top), new Point(origin.X + Width, top)], true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, Rule(_style), geometry);
        _degree?.Draw(dc, new Point(x - size * 0.42 - _degree.Width, bottom - height * 0.55));
        _body.Draw(dc, new Point(x, origin.Y));
    }
}

/// <summary>かっこ。中身の高さに合わせて縦に伸ばす。</summary>
internal sealed class MathFence : MathBox
{
    private readonly MathBox _body;
    private readonly MathText? _open;
    private readonly MathText? _close;

    public MathFence(MathBox body, string open, string close, CharStyle style)
    {
        _body = body;
        _open = open.Length > 0 ? new MathText(open, style) : null;
        _close = close.Length > 0 ? new MathText(close, style) : null;
        Width = body.Width + (_open?.Width ?? 0) + (_close?.Width ?? 0);
        // かっこの上下は、分数の線の高さから同じだけ伸びる
        double axis = style.Size * MathFraction.Axis, half = Math.Max(Math.Max(body.Ascent - axis, body.Descent + axis), style.Size * 0.5);
        (Ascent, Descent) = (half + axis, half - axis);
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        DrawFence(dc, _open, origin.X, origin.Y);
        _body.Draw(dc, new Point(origin.X + (_open?.Width ?? 0), origin.Y));
        DrawFence(dc, _close, origin.X + Width - (_close?.Width ?? 0), origin.Y);
    }

    private void DrawFence(DrawingContext dc, MathText? fence, double x, double baseline)
    {
        if (fence is null) return;
        var scale = (Ascent + Descent) / (fence.Ascent + fence.Descent);
        dc.PushTransform(new MatrixTransform(1, 0, 0, scale, x, baseline - Ascent + fence.Ascent * scale));
        fence.Draw(dc, new Point(0, 0));
        dc.Pop();
    }
}

internal sealed class MathBar : MathBox
{
    private readonly MathBox _body;
    private readonly bool _above;
    private readonly CharStyle _style;

    public MathBar(MathBox body, bool above, CharStyle style)
    {
        (_body, _above, _style) = (body, above, style);
        Width = body.Width;
        Ascent = body.Ascent + (above ? style.Size * 0.1 : 0);
        Descent = body.Descent + (above ? 0 : style.Size * 0.1);
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        _body.Draw(dc, origin);
        var y = _above ? origin.Y - Ascent + 0.5 : origin.Y + Descent - 0.5;
        dc.DrawLine(Rule(_style), new Point(origin.X, y), new Point(origin.X + Width, y));
    }
}

internal sealed class MathMatrix : MathBox
{
    private readonly IReadOnlyList<IReadOnlyList<MathBox>> _rows;
    private readonly double[] _widths;
    private readonly double _columnGap;
    private readonly double _rowGap;

    public MathMatrix(IReadOnlyList<IReadOnlyList<MathBox>> rows, double size)
    {
        (_rows, _columnGap, _rowGap) = (rows, size * 0.8, size * 0.3);
        _widths = [.. Enumerable.Range(0, rows.Count == 0 ? 0 : rows.Max(r => r.Count)).Select(c => rows.Where(r => c < r.Count).Max(r => r[c].Width))];
        Width = _widths.Sum() + Math.Max(0, _widths.Length - 1) * _columnGap;
        var height = rows.Sum(r => Rise(r) + Fall(r)) + Math.Max(0, rows.Count - 1) * _rowGap;
        Ascent = height / 2 + size * 0.28;
        Descent = height / 2 - size * 0.28;
    }

    private static double Rise(IReadOnlyList<MathBox> row) => row.Count == 0 ? 0 : row.Max(b => b.Ascent);

    private static double Fall(IReadOnlyList<MathBox> row) => row.Count == 0 ? 0 : row.Max(b => b.Descent);

    public override void Draw(DrawingContext dc, Point origin)
    {
        var y = origin.Y - Ascent;
        foreach (var row in _rows)
        {
            var x = origin.X;
            for (var c = 0; c < row.Count; c++)
            {
                row[c].Draw(dc, new Point(x + (_widths[c] - row[c].Width) / 2, y + Rise(row)));
                x += _widths[c] + _columnGap;
            }
            y += Rise(row) + Fall(row) + _rowGap;
        }
    }
}

/// <summary>縦に積んだ式。</summary>
internal sealed class MathStack : MathBox
{
    private readonly IReadOnlyList<MathBox> _rows;
    private readonly double _gap;

    public MathStack(IReadOnlyList<MathBox> rows, double gap)
    {
        (_rows, _gap) = (rows, gap);
        Width = rows.Count == 0 ? 0 : rows.Max(r => r.Width);
        var height = rows.Sum(r => r.Ascent + r.Descent) + Math.Max(0, rows.Count - 1) * gap;
        // 1 つだけなら、その式の基準線をそのまま使う
        Ascent = rows.Count == 1 ? rows[0].Ascent : height / 2 + 4;
        Descent = Math.Max(0, height - Ascent);
    }

    public override void Draw(DrawingContext dc, Point origin)
    {
        var y = origin.Y - Ascent;
        foreach (var row in _rows)
        {
            row.Draw(dc, new Point(origin.X, y + row.Ascent));
            y += row.Ascent + row.Descent + _gap;
        }
    }
}
