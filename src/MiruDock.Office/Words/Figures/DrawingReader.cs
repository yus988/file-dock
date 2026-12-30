using System.Windows;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings;
using MiruDock.Office.Drawings.Texts;
using MiruDock.Office.Words.Reading;

namespace MiruDock.Office.Words.Figures;

/// <summary>DrawingML の図（w:drawing の中の画像・図形・グループ・グラフ・SmartArt）を読む。</summary>
internal sealed class DrawingReader(BodyReader reader)
{
    // グループの入れ子の上限
    private const int MaxDepth = 24;

    private readonly DrawingScope _scope = reader.Scope;

    /// <summary>InlineVisual（文字と流れる）か FloatingFigure（浮いている）を返す。</summary>
    public IEnumerable<object> Read(XElement drawing)
    {
        foreach (var item in drawing.Elements())
        {
            if (item.Name.LocalName is not ("inline" or "anchor") || XmlNames.IsTrue(item.Child("docPr").W("hidden")) || XmlNames.IsTrue(item.W("hidden"))) continue;
            var visual = ReadGraphic(item.Child("graphic"));
            if (visual is null) continue;
            var extent = item.Child("extent");
            double width = Size(extent.W("cx")), height = Size(extent.W("cy"));
            var effect = item.Child("effectExtent");
            if (item.Name.LocalName == "inline")
                yield return new InlineVisual(visual, width, height, new Thickness(Size(effect.W("l")), Size(effect.W("t")), Size(effect.W("r")), Size(effect.W("b"))));
            else
                yield return ReadAnchor(item, visual, width, height);
        }
    }

    public Visual? ReadPicture(XElement drawing) => drawing.Elements().Select(e => ReadGraphic(e.Child("graphic"))).FirstOrDefault(v => v is not null);

    private static double Size(string? emu) => Math.Clamp(Units.Emu(emu), 0, 30_000);

    private static double Offset(string? emu) => Math.Clamp(Units.Emu(emu), -30_000, 30_000);

    private static FloatingFigure ReadAnchor(XElement anchor, Visual visual, double width, double height)
    {
        var wrap = anchor.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("wrap", StringComparison.Ordinal));
        // 角度の付いた図は、文字の方が図の回った後の範囲をよける
        return new FloatingFigure(visual, width, height, Position(anchor.Child("positionH"), "column"), Position(anchor.Child("positionV"), "paragraph"))
        {
            Wrap = wrap?.Name.LocalName switch { "wrapSquare" or "wrapTight" or "wrapThrough" => WrapKind.Square, "wrapTopAndBottom" => WrapKind.TopAndBottom, _ => WrapKind.None },
            WrapSide = wrap.W("wrapText") ?? "bothSides", WrapArea = Outline(wrap?.Child("wrapPolygon")),
            Distance = new Thickness(Size(wrap.W("distL") ?? anchor.W("distL")), Size(wrap.W("distT") ?? anchor.W("distT")), Size(wrap.W("distR") ?? anchor.W("distR")), Size(wrap.W("distB") ?? anchor.W("distB"))),
            Behind = XmlNames.IsTrue(anchor.W("behindDoc")),
            Order = (long)Math.Clamp(Units.Number(anchor.W("relativeHeight")) ?? 0, 0, 1e15),
            RelativeWidth = Relative(anchor.Child("sizeRelH"), "pctWidth"),
            RelativeHeight = Relative(anchor.Child("sizeRelV"), "pctHeight"),
        };
    }

    /// <summary>図の輪郭（wrapTight）を囲む範囲。図の大きさに対する割合。</summary>
    private static Rect? Outline(XElement? polygon)
    {
        if (polygon is null) return null;
        List<Point> points = [.. polygon.Elements().Select(e => new Point((Units.Number(e.W("x")) ?? 0) / 21600, (Units.Number(e.W("y")) ?? 0) / 21600)).Where(p => Math.Abs(p.X) < 20 && Math.Abs(p.Y) < 20)];
        return points.Count < 3 ? null : new Rect(new Point(points.Min(p => p.X), points.Min(p => p.Y)), new Point(points.Max(p => p.X), points.Max(p => p.Y)));
    }

    private static FigurePosition Position(XElement? element, string from)
    {
        double? percent = element?.Elements().FirstOrDefault(e => e.Name.LocalName is "pctPosHOffset" or "pctPosVOffset") is { } ratio ? Units.Percent(ratio.Value) : null;
        return new FigurePosition(element.W("relativeFrom") ?? from, element?.Child("align")?.Value.Trim(), Offset(element?.Child("posOffset")?.Value.Trim()), percent);
    }

    private static RelativeSize? Relative(XElement? element, string name) =>
        element?.Child(name) is { } ratio && Units.Percent(ratio.Value) is > 0 and var value ? new RelativeSize(element.W("relativeFrom") ?? "page", Math.Min(value, 20)) : null;

    private Visual? ReadGraphic(XElement? graphic)
    {
        foreach (var item in graphic?.Child("graphicData")?.Elements() ?? [])
            if (ReadVisual(item, 0) is { } visual) return visual;
        return null;
    }

    private Visual? ReadVisual(XElement item, int depth)
    {
        reader.Document.Cancellation.ThrowIfCancellationRequested();
        if (depth > MaxDepth) return null;
        switch (item.Name.LocalName)
        {
            case "pic":
                return ReadPictureShape(item);
            case "wsp" or "sp" or "cxnSp":
                return ReadShape(item);
            case "wgp" or "grpSp":
                return ReadGroup(item, item.Child("grpSpPr")?.Child("xfrm"), depth);
            case "wpc":
                return ReadCanvas(item, depth);
            case "chart" when _scope.PartOf(item.RelationId("id")) is { } part:
                return new ChartVisual(part, _scope, reader.Document.Cancellation);
            case "relIds":
                return ReadDiagram();
            case "graphicFrame":
                return ReadGraphic(item.Child("graphic"));
            default:
                return null;
        }
    }

    private PictureVisual? ReadPictureShape(XElement pic)
    {
        if (pic.Child("blipFill") is not { } fill) return null;
        var properties = pic.Child("spPr");
        var transform = properties?.Child("xfrm");
        return new PictureVisual(new ShapeAppearance(properties, pic.Child("style")), fill, _scope) { Rotation = Units.Angle(transform.W("rot")), FlipH = XmlNames.IsTrue(transform.W("flipH")), FlipV = XmlNames.IsTrue(transform.W("flipV")) };
    }

    private ShapeVisual ReadShape(XElement shape)
    {
        var properties = shape.Child("spPr");
        var transform = properties?.Child("xfrm");
        var style = shape.Child("style");
        var body = shape.Child("bodyPr");
        var text = shape.Child("txbx")?.Child("txbxContent");
        // SmartArt の図形の文字は DrawingML で書かれている
        var drawingText = shape.Child("txBody") is { } txBody
            ? new TextBody(txBody, new TextStyles([.. txBody.Children("lstStyle")], [.. txBody.Children("bodyPr")], style?.Child("fontRef")), _scope) : null;
        return new ShapeVisual(new ShapeAppearance(properties, style), _scope)
        {
            Rotation = Units.Angle(transform.W("rot")), FlipH = XmlNames.IsTrue(transform.W("flipH")), FlipV = XmlNames.IsTrue(transform.W("flipV")), Document = reader.Document,
            Text = text is null ? null : reader.ReadBlocks(text, Shapes.TextContext(style, _scope), 1), DrawingText = drawingText,
            Format = new TextBoxFormat(new Thickness(Units.Emu(body.W("lIns"), 9.6), Units.Emu(body.W("tIns"), 4.8), Units.Emu(body.W("rIns"), 9.6), Units.Emu(body.W("bIns"), 4.8)),
                body.W("anchor"), body.W("vert"), body?.Child("spAutoFit") is not null, body.W("wrap") == "none"),
        };
    }

    private static Rect Bounds(XElement? transform, string offset = "off", string extent = "ext")
    {
        XElement? off = transform?.Child(offset), ext = transform?.Child(extent);
        return new Rect(Offset(off.W("x")), Offset(off.W("y")), Size(ext.W("cx")), Size(ext.W("cy")));
    }

    private GroupVisual ReadGroup(XElement group, XElement? transform, int depth)
    {
        var inner = Bounds(transform, "chOff", "chExt");
        // 子の座標は EMU とは限らない（大きさの比だけが意味を持つ）ので、上限で切られていないものをそのまま使う
        return new GroupVisual(inner, ReadChildren(group, depth)) { Rotation = Units.Angle(transform.W("rot")), FlipH = XmlNames.IsTrue(transform.W("flipH")), FlipV = XmlNames.IsTrue(transform.W("flipV")) };
    }

    private List<(Visual, Rect)> ReadChildren(XElement group, int depth)
    {
        var children = new List<(Visual, Rect)>();
        foreach (var item in group.Elements())
        {
            if (ReadVisual(item, depth + 1) is not { } visual) continue;
            var transform = item.Child("spPr")?.Child("xfrm") ?? item.Child("grpSpPr")?.Child("xfrm") ?? item.Child("xfrm");
            children.Add((visual, Bounds(transform)));
        }
        return children;
    }

    // キャンバスの大きさは外側の extent と同じで、子の座標はそのまま EMU なので、等倍（大きさ 0）で並べる
    private GroupVisual ReadCanvas(XElement canvas, int depth) => new(new Rect(0, 0, 0, 0), ReadChildren(canvas, depth));

    /// <summary>SmartArt。Office が書き残した、描いた後の図形の並びを使う。</summary>
    private GroupVisual? ReadDiagram()
    {
        var relations = _scope.Package.Relations(_scope.Part);
        foreach (var part in relations.Values.Where(r => r.Type == "diagramDrawing").Select(r => r.Part))
        {
            if (!reader.TakeDiagram(part)) continue;
            var tree = reader.Document.LoadPart(part)?.Child("spTree");
            if (tree is null) return null;
            var inner = new DrawingReader(new BodyReader(reader.Document, reader.Document.Scope(part)));
            return new GroupVisual(new Rect(0, 0, 0, 0), inner.ReadChildren(tree, 0));
        }
        return null;
    }
}
