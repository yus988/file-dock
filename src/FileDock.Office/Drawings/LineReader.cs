using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Drawings;

internal enum ArrowKind { None, Triangle, Stealth, Diamond, Oval, Arrow }

/// <summary>線の端の矢印。大きさは線の太さに対する倍率。</summary>
internal readonly record struct ArrowEnd(ArrowKind Kind, double Width, double Length);

/// <summary>線の書式。Head は線の始まり、Tail は終わり。</summary>
internal sealed record LineStyle(Pen Pen, ArrowEnd Head, ArrowEnd Tail)
{
    /// <summary>二重線・三重線の、線の内訳（太さに対する、線と間の割合。線から始まる）。ふつうの線は null。</summary>
    public double[]? Compound { get; init; }
}

/// <summary>DrawingML の線（a:ln、表の罫線の lnL など）。</summary>
internal static class LineReader
{
    /// <summary>
    /// 線。chain は a:ln を優先の順に並べたもの（色・太さ・破線を、それぞれ最初に書いてあるものから取る）。描かないなら null。
    /// placeholder は型（テーマの線）の中の phClr。
    /// </summary>
    public static LineStyle? Create(IEnumerable<XElement?> chain, DrawingScope scope, System.Windows.Rect bounds, Color? placeholder = null)
    {
        var lines = chain.OfType<XElement>().ToList();
        if (lines.Select(FillReader.Find).FirstOrDefault(f => f is not null) is not { } fill) return null;
        if (FillReader.Create(fill, scope, bounds, placeholder) is not { } brush) return null;
        var width = Units.Emu(lines.Select(l => l.Attr("w")).FirstOrDefault(w => w is not null), 1);
        // 太さ 0 は「いちばん細い線」（画面では 1 ピクセル）
        width = width <= 0 ? 1 : Math.Clamp(width, 0.5, 2000);
        var cap = lines.Select(l => l.Attr("cap")).FirstOrDefault(c => c is not null) switch { "rnd" => PenLineCap.Round, "sq" => PenLineCap.Square, _ => PenLineCap.Flat };
        var join = lines.Select(l => l.Elements().FirstOrDefault(e => e.Name.LocalName is "round" or "bevel" or "miter")).FirstOrDefault(j => j is not null)?.Name.LocalName;
        var pen = new Pen(brush, width)
        {
            StartLineCap = cap, EndLineCap = cap, DashCap = cap == PenLineCap.Round ? PenLineCap.Round : PenLineCap.Flat,
            LineJoin = join switch { "bevel" => PenLineJoin.Bevel, "miter" => PenLineJoin.Miter, _ => PenLineJoin.Round }, MiterLimit = 8,
        };
        if (Dashes(lines.Select(l => l.Elements().FirstOrDefault(e => e.Name.LocalName is "prstDash" or "custDash")).FirstOrDefault(d => d is not null)) is { } dashes)
        {
            // 丸い端は点の両側に出っ張るので、その分を間から引く
            if (cap == PenLineCap.Round) for (var i = 0; i < dashes.Length; i++) dashes[i] = i % 2 == 0 ? Math.Max(0, dashes[i] - 1) : dashes[i] + 1;
            pen.DashStyle = new DashStyle(dashes, 0);
        }
        pen.Freeze();
        return new LineStyle(pen, End("headEnd"), End("tailEnd"))
        {
            Compound = width < 1.5 ? null : lines.Select(l => l.Attr("cmpd")).FirstOrDefault(c => c is not null) switch
            {
                "dbl" => [1 / 3.0, 1 / 3.0, 1 / 3.0],
                "thickThin" => [0.6, 0.2, 0.2],
                "thinThick" => [0.2, 0.2, 0.6],
                "tri" => [1 / 6.0, 1 / 6.0, 1 / 3.0, 1 / 6.0, 1 / 6.0],
                _ => null,
            },
        };

        ArrowEnd End(string name)
        {
            var end = lines.Select(l => l.Child(name)).FirstOrDefault(e => e is not null);
            var kind = end.Attr("type") switch { "triangle" => ArrowKind.Triangle, "stealth" => ArrowKind.Stealth, "diamond" => ArrowKind.Diamond, "oval" => ArrowKind.Oval, "arrow" => ArrowKind.Arrow, _ => ArrowKind.None };
            return new ArrowEnd(kind, Size(end.Attr("w")), Size(end.Attr("len")));
        }

        static double Size(string? value) => value switch { "sm" => 2, "lg" => 5, _ => 3 };
    }

    private static double[]? Dashes(XElement? dash)
    {
        if (dash is null) return null;
        if (dash.Name.LocalName == "custDash")
        {
            var values = dash.Children("ds").Take(32).SelectMany(d => new[] { Units.Percent(d.Attr("d")) ?? 1, Units.Percent(d.Attr("sp")) ?? 1 }).Select(v => Math.Clamp(v, 0, 1000)).ToArray();
            return values.Length > 0 && values.Sum() > 0.1 ? values : null;
        }
        return dash.Attr("val") switch
        {
            "sysDot" => [1, 1],
            "sysDash" => [3, 1],
            "dot" => [1, 3],
            "dash" => [4, 3],
            "lgDash" => [8, 3],
            "dashDot" => [4, 3, 1, 3],
            "lgDashDot" => [8, 3, 1, 3],
            "lgDashDotDot" => [8, 3, 1, 3, 1, 3],
            "sysDashDot" => [3, 1, 1, 1],
            "sysDashDotDot" => [3, 1, 1, 1, 1, 1],
            _ => null,
        };
    }
}
