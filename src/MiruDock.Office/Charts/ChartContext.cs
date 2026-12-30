using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings;
using MiruDock.Office.Drawings.Texts;
using MiruDock.Office.Text;

namespace MiruDock.Office.Charts;

/// <summary>グラフを描く間の前提と、書式の指定が無いときの既定（c:style の番号から決まる色・線・文字）。</summary>
internal sealed class ChartContext
{
    private static readonly double[] GrayTints = [0.885, 0.55, 0.78, 0.925, 0.7, 0.3];

    private readonly XElement _theme;
    private readonly XElement? _spaceText;
    private readonly int _colors;
    private readonly bool _soft;

    public ChartContext(ChartData data, DrawingScope scope, Size size, CancellationToken cancellationToken)
    {
        (Data, Scope, Size, Cancellation) = (data, scope, size, cancellationToken);
        var style = Units.Int(data.Space.Child("style").Attr("val"), 2);
        // Office 2010 からのグラフは、番号に 100 を足した c14:style も書いている。このときは、軸などの線が少し薄い
        _soft = style > 100;
        if (_soft) style -= 100;
        Style = Math.Clamp(style, 1, 48);
        // 1 と、その 8 つおきは灰色、2 と 8 つおきは色とりどり、残りはアクセント 1〜6 の濃淡
        _colors = (Style - 1) % 8;
        _theme = new XElement("ln", new XAttribute("w", (scope.Theme.Line(1).Attr("w") is { } w && Units.Number(w) is > 0 and var n ? n : 9525).ToString(CultureInfo.InvariantCulture)));
        _spaceText = Defaults(data.Space);
        ColorCount = data.Series.Select(s => s.Index + 1).DefaultIfEmpty(1).Max();
    }

    public ChartData Data { get; }
    public DrawingScope Scope { get; }

    /// <summary>グラフの大きさ（DIP）。左上が原点。</summary>
    public Size Size { get; }

    public CancellationToken Cancellation { get; }

    public int Style { get; }

    /// <summary>41 からは、黒い地に白い文字。</summary>
    public bool IsDark => Style > 40;

    /// <summary>色を割り振る系列の数。</summary>
    public int ColorCount { get; }

    private static XElement Scheme(string name, string? change = null, double value = 1) =>
        new("solidFill", new XElement("schemeClr", new XAttribute("val", name), change is null ? null : new XElement(change, new XAttribute("val", (value * 100000).ToString("0", CultureInfo.InvariantCulture)))));

    // ---- 色 ----

    /// <summary>
    /// 系列（円グラフでは要素）の既定の色。アクセントの 6 色を使い切ったら、一巡ごとに暗いものから明るいものへ変える
    /// （濃さは、巡の位置を x = 1/(n+1)…n/(n+1) として 30% + 140%・x。PowerPoint の出力から読んだ値）。
    /// </summary>
    public XElement SeriesFill(int index, int count)
    {
        count = Math.Max(count, index + 1);
        string name;
        int position, steps;
        if (_colors == 0)
        {
            return Scheme("tx1", "tint", GrayTints[index % GrayTints.Length]);
        }
        if (_colors == 1)
        {
            name = "accent" + (index % 6 + 1).ToString(CultureInfo.InvariantCulture);
            (position, steps) = (index / 6, (count + 5) / 6);
        }
        else
        {
            name = "accent" + (_colors - 1).ToString(CultureInfo.InvariantCulture);
            (position, steps) = (index, count);
        }
        var x = (position + 1.0) / (steps + 1);
        if (Math.Abs(x - 0.5) < 1e-9) return Scheme(name);
        return x < 0.5 ? Scheme(name, "shade", 0.3 + 1.4 * x) : Scheme(name, "tint", 0.3 + 1.4 * (1 - x));
    }

    /// <summary>系列の線の既定。太さは、テーマの細い線の 3〜7 倍。</summary>
    public XElement SeriesLine(int index, int count)
    {
        var times = Style <= 8 ? 3 : Style is > 24 and <= 32 ? 7 : 5;
        return Line(SeriesFill(index, count), times, round: true);
    }

    /// <summary>軸・目盛線・高値安値線などの既定の線。</summary>
    public XElement PlainLine => _soft ? SoftLine : Line(Scheme("tx1"), 1, false);

    /// <summary>値の表の罫線・枠の既定の線（少し薄い）。</summary>
    public XElement SoftLine => Line(Scheme("tx1", "tint", 0.75), 1, false);

    private XElement Line(XElement fill, double times, bool round)
    {
        var width = (Units.Number(_theme.Attr("w")) ?? 9525) * times;
        return new XElement("ln", new XAttribute("w", width.ToString(CultureInfo.InvariantCulture)), round ? new XAttribute("cap", "rnd") : null, fill, round ? new XElement("round") : null);
    }

    /// <summary>棒・円などの縁取りの既定（33〜40 だけ、系列の色を暗くした線が付く）。</summary>
    public XElement? BarLine(int index, int count)
    {
        if (Style is <= 32 or > 40) return null;
        var fill = SeriesFill(index, count);
        fill.Elements().First().Add(new XElement("shade", new XAttribute("val", "50000")));
        return Line(fill, 1, false);
    }

    public XElement? SpaceFill => IsDark ? Scheme("tx1") : null;

    public XElement? SpaceLine => Style is > 32 and <= 40 ? SoftLine : null;

    public XElement? PlotFill => IsDark ? Scheme("tx1", "tint", 0.95) : Style > 32 ? Scheme("bg1", "shade", 0.8) : null;

    /// <summary>塗りのブラシ。chain は優先の順の spPr、fallback は既定の塗り。</summary>
    public Brush? Fill(IEnumerable<XElement?> chain, XElement? fallback, Rect bounds) =>
        FillReader.Create(chain.Select(FillReader.Find).FirstOrDefault(f => f is not null) ?? fallback, Scope, bounds);

    /// <summary>線。chain は優先の順の spPr、fallback は既定の a:ln。描かないなら null。</summary>
    public Pen? Pen(IEnumerable<XElement?> chain, XElement? fallback, Rect bounds = default) =>
        LineReader.Create([.. chain.Select(p => p?.Child("ln")), fallback], Scope, bounds.Width > 0 && bounds.Height > 0 ? bounds : new Rect(0, 0, 100, 100))?.Pen;

    /// <summary>塗りと線（影も）で四角形を描く。</summary>
    public void Box(DrawingContext dc, XElement? properties, XElement? fill, XElement? line, Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var shape = new XElement("spPr", FillReader.Find(properties) ?? fill, properties?.Child("ln") ?? line, properties?.Child("effectLst"));
        ShapePainter.Paint(dc, new ShapeAppearance(shape), bounds, Scope);
    }

    // ---- 文字 ----

    /// <summary>txPr を持つ要素の、文字の既定（defRPr）。</summary>
    private static XElement? Defaults(XElement? owner) => (owner?.Child("txPr") ?? owner?.Child("tx")?.Child("rich"))?.Child("p")?.Child("pPr")?.Child("defRPr");

    /// <summary>
    /// 文字の書式。owners は txPr を持つ要素（優先の順）で、無いところはグラフ全体の txPr、最後に 10 ポイント。
    /// scale は、グラフ全体の大きさを使うときの倍率（表題だけ 1.2）。
    /// </summary>
    public CharStyle TextStyle(bool bold = false, double scale = 1, params XElement?[] owners) => RunReader.Read(TextChain(owners.Select(Defaults), bold, scale), Scope);

    private List<XElement> TextChain(IEnumerable<XElement?> own, bool bold, double scale)
    {
        List<XElement> chain = [.. own.OfType<XElement>()];
        if (bold) chain.Add(new XElement("defRPr", new XAttribute("b", "1")));
        if (_spaceText is not null) chain.Add(scale == 1 ? _spaceText : Enlarged(_spaceText, scale));
        chain.Add(Base(1000));
        return chain;
    }

    private XElement Base(int size) => new("defRPr", new XAttribute("sz", size.ToString(CultureInfo.InvariantCulture)), Scheme(IsDark ? "bg1" : "tx1"),
        new XElement("latin", new XAttribute("typeface", "+mn-lt")), new XElement("ea", new XAttribute("typeface", "+mn-ea")));

    private static XElement Enlarged(XElement source, double scale)
    {
        var copy = new XElement(source);
        if (Units.Number(copy.Attr("sz")) is { } size) copy.SetAttributeValue("sz", (size * scale).ToString("0", CultureInfo.InvariantCulture));
        return copy;
    }

    /// <summary>c:rich（表題・ラベルに直に書いた文字）を組む。中身が無ければ null。</summary>
    public ChartText? RichText(XElement? rich, bool bold, double scale, double maxWidth, XElement? owner = null)
    {
        if (rich is null) return null;
        var inlines = new List<Inline>();
        foreach (var paragraph in rich.Children("p").Take(100))
        {
            var defaults = paragraph.Child("pPr")?.Child("defRPr");
            // 段落の既定（defRPr）が無いと、グラフの既定ではなく、ふつうの文字（18 ポイント）として扱われる
            CharStyle Style(XElement? run) => RunReader.Read(
                defaults is null && Defaults(owner) is null ? [.. new[] { run, Base(1800) }.OfType<XElement>()] : TextChain([run, defaults, Defaults(owner)], bold, scale), Scope);
            if (inlines.Count > 0) inlines.Add(new BreakInline(Style(null)));
            foreach (var item in paragraph.Elements().Take(200))
            {
                if (item.Name.LocalName == "br") inlines.Add(new BreakInline(Style(item.Child("rPr"))));
                else if (item.Name.LocalName is "r" or "fld" && item.Child("t")?.Value is { Length: > 0 } text) inlines.Add(new TextInline(text.Length > 500 ? text[..500] : text, Style(item.Child("rPr"))));
            }
        }
        return inlines.Any(i => i is TextInline) ? new ChartText(inlines, maxWidth) : null;
    }

    /// <summary>bodyPr の rot（度）。指定が無い・自動（-1000 度）なら null。</summary>
    public static double? Rotation(XElement? body)
    {
        if (body?.Attr("vert") is "vert270") return -90;
        if (body?.Attr("vert") is "vert" or "eaVert") return 90;
        return Units.Number(body.Attr("rot")) is { } rot && Math.Abs(rot) <= 90 * 60000 ? rot / 60000 : null;
    }

    /// <summary>手動の配置（c:layout）。値はグラフの大きさに対する割合。無ければ null。</summary>
    public static (double? X, double? Y, double? W, double? H, bool XEdge, bool YEdge)? Manual(XElement? owner)
    {
        if (owner?.Child("layout")?.Child("manualLayout") is not { } manual) return null;
        double? Read(string name) => Units.Number(manual.Child(name).Attr("val")) is { } v && Math.Abs(v) < 10 ? v : null;
        double? w = Read("w"), h = Read("h"), x = Read("x"), y = Read("y");
        // wMode・hMode が edge なら、幅・高さではなく右端・下端の位置
        if (manual.Child("wMode").Attr("val") == "edge" && w is not null) w -= x ?? 0;
        if (manual.Child("hMode").Attr("val") == "edge" && h is not null) h -= y ?? 0;
        return (x, y, w, h, manual.Child("xMode").Attr("val") == "edge", manual.Child("yMode").Attr("val") == "edge");
    }
}
