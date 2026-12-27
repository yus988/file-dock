using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Text;

namespace FileDock.Office.Drawings.Texts;

/// <summary>
/// 図形・表のセルの中の文字（a:txBody）。行の高さと基準線は PowerPoint の出力を測って合わせてある（DESIGN 4.14.7）:
/// 1 行の高さは、書体によらず文字の大きさの 1.2 倍。行間を変えると、増減の 3/4 が基準線の上、1/4 が下に付く。
/// </summary>
internal sealed class TextBody
{
    private const double LineHeight = 1.2;

    // PowerPoint は、わずかに（0.1 ポイントほど）はみ出す文字までその行に入れる
    private const double WidthTolerance = 0.15;

    private sealed record Line(TextLine Text, IReadOnlyList<Inline> Inlines, double X, double Baseline, double Top, double Bottom, TextLine? Bullet, IReadOnlyList<Inline>? BulletInlines, double BulletX);

    private sealed record Paragraph(IReadOnlyList<Inline> Inlines, IReadOnlyList<XElement> Properties, CharStyle EndStyle, IReadOnlyList<Inline>? Bullet);

    private readonly List<Paragraph> _paragraphs = [];
    private readonly TextStyles _styles;
    private readonly ShapingOptions _shaping;
    private readonly double _spacingReduction;

    /// <param name="body">txBody（中の bodyPr・lstStyle は、styles に入れておく）。</param>
    /// <param name="fieldText">自動の文字（スライド番号など）。null を返せば、ファイルに書いてある文字を使う。</param>
    /// <param name="effects">塗りも線も無い図形の効果（effectLst）。文字に付く。</param>
    public TextBody(XElement? body, TextStyles styles, DrawingScope scope, Func<string, string?>? fieldText = null, Kinsoku? kinsoku = null, XElement? effects = null)
    {
        _styles = styles;
        var fit = styles.BodyElement("normAutofit", "noAutofit", "spAutoFit");
        var scale = 1.0;
        if (fit?.Name.LocalName == "normAutofit")
        {
            scale = Math.Clamp(Units.Percent(fit.Attr("fontScale")) ?? 1, 0.05, 2);
            _spacingReduction = Math.Clamp(Units.Percent(fit.Attr("lnSpcReduction")) ?? 0, 0, 0.9);
        }
        var vertical = styles.BodyAttribute("vert");
        _shaping = new ShapingOptions { Kinsoku = kinsoku ?? Kinsoku.Strict, HangingPunctuation = true, Vertical = vertical is "eaVert" or "mongolianVert" or "wordArtVert" or "wordArtVertRtl", Stacked = vertical is "wordArtVert" or "wordArtVertRtl" };
        Direction = vertical switch { null or "horz" => 0, "vert270" => -90, _ => 90 };

        var numbers = new Dictionary<int, (string? Type, int Next)>();
        foreach (var p in body.Children("p").Take(20_000))
        {
            var own = p.Child("pPr");
            var level = Math.Clamp(Units.Int(own.Attr("lvl")), 0, 8);
            var properties = styles.Paragraph(own, level).ToList();
            var inlines = new List<Inline>();
            CharStyle Style(XElement? run)
            {
                var chain = styles.Run(run, own, level);
                if (effects is not null) chain.Add(new XElement("defRPr", new XElement(effects)));
                var style = RunReader.Read(chain, scope, scale);
                if (Direction == 0 || style.Shadow is not { } shadow) return style;
                // 回して書く文字の影は、回す前の向きにしておく
                var turn = Matrix.Identity;
                turn.Rotate(-Direction);
                return style with { Shadow = shadow with { Offset = turn.Transform(shadow.Offset) } };
            }
            foreach (var item in p.Elements())
            {
                switch (item.Name.LocalName)
                {
                    case "r":
                        AddText(inlines, item.Child("t")?.Value, Style(item.Child("rPr")));
                        break;
                    case "fld":
                        AddText(inlines, fieldText?.Invoke(item.Attr("type") ?? "") ?? item.Child("t")?.Value, Style(item.Child("rPr")));
                        break;
                    case "br":
                        inlines.Add(new BreakInline(Style(item.Child("rPr"))));
                        break;
                }
            }
            var end = Style(p.Child("endParaRPr"));
            var bullet = inlines.Count == 0 ? null : Bullet(properties, inlines[0].Style, level, numbers, scope, scale);
            // 浅い段落が来たら、それより深い番号は 1 からになる
            if (inlines.Count > 0) foreach (var deeper in numbers.Keys.Where(k => k > level).ToList()) numbers.Remove(deeper);
            _paragraphs.Add(new Paragraph(inlines, properties, end, bullet));
        }
    }

    /// <summary>文字の向き（度）。90 は右に 90 度回した縦書き。</summary>
    public double Direction { get; }

    public bool IsEmpty => _paragraphs.All(p => p.Inlines.Count == 0);

    private static void AddText(List<Inline> inlines, string? text, CharStyle style)
    {
        if (string.IsNullOrEmpty(text)) return;
        // 段落の中の改行は、縦タブで書かれていることがある
        var parts = text.Replace("_x000D_", "").Split('\v', '\n');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) inlines.Add(new BreakInline(style));
            if (parts[i].Length > 0) inlines.Add(new TextInline(parts[i], style));
        }
    }

    private static IReadOnlyList<Inline>? Bullet(List<XElement> properties, CharStyle text, int level, Dictionary<int, (string? Type, int Next)> numbers, DrawingScope scope, double scale)
    {
        var kind = properties.Select(p => p.Elements().FirstOrDefault(e => e.Name.LocalName is "buNone" or "buChar" or "buAutoNum" or "buBlip")).FirstOrDefault(b => b is not null);
        if (kind is null || kind.Name.LocalName == "buNone")
        {
            numbers.Remove(level);
            return null;
        }
        XElement? First(params string[] names) => properties.Select(p => p.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName))).FirstOrDefault(e => e is not null);
        var size = First("buSzTx", "buSzPct", "buSzPts") switch
        {
            { Name.LocalName: "buSzPct" } percent => text.Size * Math.Clamp(Units.Percent(percent.Attr("val")) ?? 1, 0.25, 4),
            { Name.LocalName: "buSzPts" } points => Units.CentiPoint(Units.Number(points.Attr("val")) ?? 1800) * scale,
            _ => text.Size,
        };
        var fill = First("buClrTx", "buClr") is { Name.LocalName: "buClr" } color && scope.Color(color) is { } c ? ColorReader.Brush(c) : text.Fill;
        var style = text with { Size = size, Fill = fill, Underline = UnderlineKind.None, Strike = StrikeKind.None, Rise = 0, ScriptScale = 1, Highlight = null, Outline = null, Caps = CapsKind.None, Reflection = null };
        // 書体の指定が無い記号は、日本語の文字に付くものでも、英字の書体で出る
        if (kind.Name.LocalName == "buChar") style = style with { PreferEastAsian = false };
        // 番号は、書体が名前で指定されていても文字と同じ書体で出る（テーマの書体を指すときだけ、それに従う）
        if (First("buFontTx", "buFont") is { Name.LocalName: "buFont" } font && (kind.Name.LocalName != "buAutoNum" || font.Attr("typeface")?.StartsWith('+') == true) && scope.Theme.ResolveFont(font.Attr("typeface")) is { } name) style = style with { Latin = name, EastAsian = name };

        if (kind.Name.LocalName == "buAutoNum")
        {
            var type = kind.Attr("type");
            var start = Math.Clamp(Units.Int(kind.Attr("startAt"), 1), 1, 32767);
            var number = numbers.TryGetValue(level, out var state) && state.Type == type + "/" + start ? state.Next : start;
            numbers[level] = (type + "/" + start, number + 1);
            return [new TextInline(AutoNumber.Format(type, number), style)];
        }
        numbers.Remove(level);
        if (kind.Name.LocalName == "buBlip")
        {
            var side = size * 0.8;
            return scope.Image(kind.Child("blip")?.RelationId("embed"), side, side) is { } image ? [new ObjectInline(new ImageObject(image, side), style)] : [new TextInline("•", style)];
        }
        // 何文字か書いてあっても、使うのは最初の 1 文字
        return kind.Attr("char") is { Length: > 0 } text2 ? [new TextInline(System.Globalization.StringInfo.GetNextTextElement(text2), style)] : null;
    }

    private sealed class ImageObject(ImageSource image, double height) : IInlineObject
    {
        public double Width { get; } = height * image.Width / Math.Max(1, image.Height);
        public double Ascent => height;
        public double Descent => 0;
        public void Draw(DrawingContext dc, Point origin) => dc.DrawImage(image, new Rect(origin.X, origin.Y - height, Width, height));
    }

    // ---- 大きさと描画 ----

    /// <summary>余白（bodyPr の Ins。無ければ左右 0.1 インチ・上下 0.05 インチ）。</summary>
    public Thickness Insets => new(
        Units.Emu(_styles.BodyAttribute("lIns"), 9.6), Units.Emu(_styles.BodyAttribute("tIns"), 4.8), Units.Emu(_styles.BodyAttribute("rIns"), 9.6), Units.Emu(_styles.BodyAttribute("bIns"), 4.8));

    /// <summary>幅 width（余白を除いた、行の並ぶ向きの幅）に組んだときの高さ。表の行の高さに使う。</summary>
    public double MeasureHeight(double width) => Layout(width, double.PositiveInfinity, out var height).Count == 0 ? 0 : height;

    /// <summary>area（余白を含む）の中に描く。</summary>
    public void Draw(DrawingContext dc, Rect area, Thickness? insets = null, string? anchor = null)
    {
        if (IsEmpty) return;
        var margin = insets ?? Insets;
        var inner = new Rect(area.X + margin.Left, area.Y + margin.Top, Math.Max(0, area.Width - margin.Left - margin.Right), Math.Max(0, area.Height - margin.Top - margin.Bottom));
        anchor ??= _styles.BodyAttribute("anchor");
        var rotation = Units.Angle(_styles.BodyAttribute("rot"));
        if (rotation != 0) dc.PushTransform(new RotateTransform(rotation, area.X + area.Width / 2, area.Y + area.Height / 2));
        if (Direction == 0)
        {
            Draw(dc, inner, anchor);
        }
        else
        {
            var transform = new TransformGroup();
            transform.Children.Add(new RotateTransform(Direction));
            transform.Children.Add(Direction > 0 ? new TranslateTransform(inner.Right, inner.Top) : new TranslateTransform(inner.Left, inner.Bottom));
            dc.PushTransform(transform);
            Draw(dc, new Rect(0, 0, inner.Height, inner.Width), anchor);
            dc.Pop();
        }
        if (rotation != 0) dc.Pop();
    }

    private void Draw(DrawingContext dc, Rect area, string? anchor)
    {
        var columns = Math.Clamp(Units.Int(_styles.BodyAttribute("numCol"), 1), 1, 16);
        var gap = columns > 1 ? Units.Emu(_styles.BodyAttribute("spcCol")) : 0;
        var width = Math.Max(1, (area.Width - gap * (columns - 1)) / columns);
        var lines = Layout(width, columns > 1 ? area.Height : double.PositiveInfinity, out var height, columns);
        var y = anchor switch { "ctr" => area.Y + (area.Height - height) / 2, "b" => area.Bottom - height, _ => area.Y };
        var x = area.X;
        if (XmlNames.IsTrue(_styles.BodyAttribute("anchorCtr")) && lines.Count > 0)
        {
            double left = lines.Min(l => Math.Min(l.X, l.Bullet is null ? l.X : l.BulletX)), right = lines.Max(l => l.X + l.Text.Width);
            x += (area.Width - (right - left)) / 2 - left;
        }
        dc.PushTransform(new TranslateTransform(x, y));
        if (_paragraphs.SelectMany(p => p.Inlines).Select(i => i.Style.Reflection).FirstOrDefault(r => r is not null) is { } reflection)
        {
            // 行の下端ではなく、見えている文字の下端で折り返して映す
            var drawing = new DrawingGroup();
            using (var inner = drawing.Open()) DrawLines(inner, lines);
            if (!drawing.Bounds.IsEmpty) EffectReader.PaintReflection(dc, reflection, drawing.Bounds.Bottom, drawing.Bounds.Height, () => dc.DrawDrawing(drawing));
        }
        DrawLines(dc, lines);
        dc.Pop();
    }

    private static void DrawLines(DrawingContext dc, List<Line> lines)
    {
        foreach (var line in lines)
        {
            line.Bullet?.Draw(dc, line.BulletInlines!, line.BulletX, line.Baseline, line.Top, line.Bottom);
            line.Text.Draw(dc, line.Inlines, line.X, line.Baseline, line.Top, line.Bottom);
        }
    }

    private List<Line> Layout(double width, double columnHeight, out double height, int columns = 1)
    {
        var lines = new List<Line>();
        var wrap = _styles.BodyAttribute("wrap") != "none";
        double y = 0, column = 0, columnGap = columns > 1 ? Units.Emu(_styles.BodyAttribute("spcCol")) : 0;
        height = 0;
        for (var i = 0; i < _paragraphs.Count; i++)
        {
            var paragraph = _paragraphs[i];
            string? Attribute(string name) => paragraph.Properties.Select(p => p.Attr(name)).FirstOrDefault(v => v is not null);
            XElement? Element(string name) => paragraph.Properties.Select(p => p.Child(name)).FirstOrDefault(v => v is not null);
            var align = Attribute("algn");
            double marginLeft = Units.Emu(Attribute("marL")), marginRight = Units.Emu(Attribute("marR")), indent = Units.Emu(Attribute("indent"));
            var tabs = new TabStops(
                Element("tabLst").Children("tab").Select(t => new TabStop(Units.Emu(t.Attr("pos")), t.Attr("algn") switch { "ctr" => TabAlignment.Center, "r" => TabAlignment.Right, "dec" => TabAlignment.Decimal, _ => TabAlignment.Left }))
                    .Concat(indent < 0 ? [new TabStop(marginLeft)] : []),
                Units.Emu(Attribute("defTabSz"), 96));
            var firstStyle = paragraph.Inlines.Count > 0 ? paragraph.Inlines[0].Style : paragraph.EndStyle;
            if (i > 0) y += Space(Element("spcBef"), firstStyle.Size);

            // 箇条書きの記号
            var firstX = marginLeft + indent;
            TextLine? bullet = null;
            var bulletX = Math.Max(0, firstX);
            if (paragraph.Bullet is { } mark)
            {
                bullet = new LineBreaker(TextShaper.Shape(mark, _shaping), TabStops.Default).Next(0, 100_000);
                var after = bulletX + bullet.Width;
                firstX = indent < 0 && after <= marginLeft + 0.5 ? marginLeft : indent < 0 ? tabs.Next(after).Position : after + firstStyle.Size * 0.1;
            }

            var glyphs = TextShaper.Shape(paragraph.Inlines, _shaping);
            var breaker = new LineBreaker(glyphs, tabs);
            var first = true;
            do
            {
                var x = Math.Max(0, first ? firstX : marginLeft);
                var available = wrap ? Math.Max(1, width - x - marginRight) : 1_000_000;
                var text = breaker.Next(x, available + WidthTolerance);
                var (pitch, baseline) = Metrics(text, paragraph, Element("lnSpc"));
                if (y > 0 && y + pitch > columnHeight + 0.5 && column < columns - 1)
                {
                    column++;
                    y = 0;
                }
                var isLast = breaker.AtEnd || text.BreakIndex >= 0;
                var target = wrap ? available : Math.Max(0, width - x - marginRight);
                if (align is "just" or "justLow" && !isLast && wrap) text.Justify(target);
                else if (align is "dist" or "thaiDist" && wrap) text.Justify(target, everywhere: true);
                var offset = align switch { "ctr" => (target - text.Width) / 2, "r" => target - text.Width, _ => 0 };
                var left = column * (width + columnGap);
                lines.Add(new Line(text, paragraph.Inlines, left + x + offset, y + baseline, y, y + pitch, first ? bullet : null, paragraph.Bullet, left + bulletX + offset));
                y += pitch;
                height = Math.Max(height, y);
                first = false;
            }
            while (!breaker.AtEnd && lines.Count < 50_000);
            // 改行で終わる段落には、空の行がもう 1 つある
            if (glyphs.Length > 0 && glyphs[^1].Kind == GlyphKind.Break) y += Metrics(null, paragraph, Element("lnSpc")).Pitch;
            var space = Space(Element("spcAft"), firstStyle.Size);
            if (i < _paragraphs.Count - 1) y += space;
            height = Math.Max(height, i < _paragraphs.Count - 1 ? 0 : y);
        }
        return lines;
    }

    private static double Space(XElement? spacing, double size) =>
        spacing?.Child("spcPts") is { } points ? Units.CentiPoint(Units.Number(points.Attr("val")) ?? 0)
        : spacing?.Child("spcPct") is { } percent ? (Units.Percent(percent.Attr("val")) ?? 0) * LineHeight * size : 0;

    /// <summary>行の高さと、行の上端から基準線まで。</summary>
    private (double Pitch, double Baseline) Metrics(TextLine? line, Paragraph paragraph, XElement? spacing)
    {
        double size = 0, ascent = 0, descent = 0;
        var runs = line?.Runs() ?? [];
        if (runs.Count == 0) runs.Add(new LineRun(paragraph.EndStyle, true, false));
        foreach (var run in runs)
        {
            size = Math.Max(size, run.Style.Size);
            Include(TextShaper.LatinFace(run.Style), run.Style.Size);
            if (run.UsesEastAsian) Include(TextShaper.EastAsianFace(run.Style), run.Style.Size);
        }
        var natural = LineHeight * size;
        ascent *= natural / (ascent + descent);
        var pitch = natural;
        if (spacing?.Child("spcPts") is { } points) pitch = Units.CentiPoint(Units.Number(points.Attr("val")) ?? 0);
        else if (spacing?.Child("spcPct") is { } percent) pitch = natural * Math.Max(0.05, (Units.Percent(percent.Attr("val")) ?? 1) - _spacingReduction);
        else if (_spacingReduction > 0) pitch = natural * (1 - _spacingReduction);
        var baseline = Math.Abs(pitch - natural) < 0.001 ? ascent : Math.Min(ascent, 0.75 * natural) + 0.75 * (pitch - natural);
        if (line is not null && line.ObjectExtent(paragraph.Inlines).Ascent is > 0 and var tall && tall > baseline) (pitch, baseline) = (pitch + tall - baseline, tall);
        return (Math.Max(0.1, pitch), baseline);

        void Include(FontFace face, double em)
        {
            var share = LineHeight * em / (face.Ascent + face.Descent);
            ascent = Math.Max(ascent, face.Ascent * share);
            descent = Math.Max(descent, face.Descent * share);
        }
    }
}
