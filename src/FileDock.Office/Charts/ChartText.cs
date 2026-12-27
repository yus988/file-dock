using System.Windows;
using System.Windows.Media;
using FileDock.Office.Text;

namespace FileDock.Office.Charts;

/// <summary>グラフの中の文字（1 行以上。凡例のほかは、どの行も中央に揃える）。</summary>
internal sealed class ChartText
{
    private readonly List<(TextLine Line, double Ascent, double Height)> _lines = [];
    private readonly IReadOnlyList<Inline> _inlines;

    public ChartText(IReadOnlyList<Inline> inlines, double maxWidth = double.PositiveInfinity)
    {
        _inlines = inlines;
        var breaker = new LineBreaker(TextShaper.Shape(inlines, new ShapingOptions()), TabStops.Default);
        while (!breaker.AtEnd && _lines.Count < 200)
        {
            var line = breaker.Next(0, Math.Max(1, maxWidth));
            double ascent = 0, descent = 0;
            foreach (var run in line.Runs())
            {
                var (a, d) = Extent(run.Style, run.UsesLatin, run.UsesEastAsian);
                (ascent, descent) = (Math.Max(ascent, a), Math.Max(descent, d));
            }
            _lines.Add((line, ascent, ascent + descent));
            Width = Math.Max(Width, line.Width);
            Height += ascent + descent;
        }
    }

    public static ChartText Create(string text, CharStyle style, double maxWidth = double.PositiveInfinity)
    {
        var inlines = new List<Inline>();
        foreach (var part in (text.Length > 5000 ? text[..5000] : text).ReplaceLineEndings("\n").Split('\n'))
        {
            if (inlines.Count > 0) inlines.Add(new BreakInline(style));
            if (part.Length > 0 || inlines.Count == 0) inlines.Add(new TextInline(part.Length > 500 ? part[..500] : part, style));
        }
        return new ChartText(inlines, maxWidth);
    }

    public double Width { get; }

    public double Height { get; }

    public int LineCount => _lines.Count;

    /// <summary>1 行の、基準線から上・下の大きさ。書体の行間は、上下に半分ずつ付く。</summary>
    private static (double Ascent, double Descent) Extent(CharStyle style, bool latin, bool eastAsian)
    {
        double ascent = 0, descent = 0;
        if (latin) Add(TextShaper.LatinFace(style));
        if (eastAsian) Add(TextShaper.EastAsianFace(style));
        return (ascent, descent);

        void Add(FontFace face)
        {
            ascent = Math.Max(ascent, (face.Ascent + face.ExternalLeading / 2) * style.Size);
            descent = Math.Max(descent, (face.Descent + face.ExternalLeading / 2) * style.Size);
        }
    }

    /// <summary>英数字と日本語の両方が入る行の高さ（凡例・表の行の間隔に使う）。</summary>
    public static double LineHeight(CharStyle style)
    {
        var (ascent, descent) = Extent(style, true, true);
        return ascent + descent;
    }

    /// <summary>空白で区切った語の、いちばん広い幅（軸の項目名は、日本語でも空白でしか折り返さない）。</summary>
    public static double WidestWord(string text, CharStyle style) =>
        text.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Take(50).Select(w => Create(w, style).Width).DefaultIfEmpty(0).Max();

    /// <summary>左に揃えて描く。origin は左上。</summary>
    public void DrawLeft(DrawingContext dc, Point origin) => Draw(dc, origin, 0);

    private void Draw(DrawingContext dc, Point origin, double align)
    {
        var y = origin.Y;
        foreach (var (line, ascent, height) in _lines)
        {
            line.Draw(dc, _inlines, origin.X + (Width - line.Width) * align, y + ascent, y, y + height);
            y += height;
        }
    }

    /// <summary>center を中心に、angle 度（時計回り）回して描く。</summary>
    public void DrawCentered(DrawingContext dc, Point center, double angle = 0)
    {
        if (angle != 0) dc.PushTransform(new RotateTransform(angle, center.X, center.Y));
        Draw(dc, new Point(center.X - Width / 2, center.Y - Height / 2), 0.5);
        if (angle != 0) dc.Pop();
    }
}
