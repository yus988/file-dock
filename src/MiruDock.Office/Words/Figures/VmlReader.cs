using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings;
using MiruDock.Office.Words.Reading;

namespace MiruDock.Office.Words.Figures;

/// <summary>
/// 古い書き方の図（VML。w:pict・w:object の中）を読む。塗り・線・形は DrawingML の書き方に直して（VmlShape）、同じ描き方を使う。
/// </summary>
internal sealed class VmlReader(BodyReader reader)
{
    private const int MaxDepth = 24;

    private readonly DrawingScope _scope = reader.Scope;

    public IEnumerable<object> Read(XElement pict)
    {
        foreach (var item in pict.Elements())
        {
            var style = VmlValue.Style(item);
            if (style.GetValueOrDefault("visibility") == "hidden" || ReadVisual(item, 0) is not { } visual) continue;
            double width = VmlValue.Length(style.GetValueOrDefault("width")) ?? 0, height = VmlValue.Length(style.GetValueOrDefault("height")) ?? 0;
            var line = new Rect();
            var isLine = item.Name.LocalName == "line";
            if (isLine)
            {
                line = LineBounds(item);
                (width, height) = (line.Width, line.Height);
            }
            if (width <= 0 && height <= 0) continue;
            if (style.GetValueOrDefault("position") == "absolute" || isLine) yield return ReadFloating(item, style, visual, width, height, line);
            else yield return new InlineVisual(visual, width, height);
        }
    }

    public Visual? ReadPicture(XElement pict) => pict.Elements().Select(e => ReadVisual(e, 0)).FirstOrDefault(v => v is not null);

    private static FloatingFigure ReadFloating(XElement item, Dictionary<string, string> style, Visual visual, double width, double height, Rect line)
    {
        double Side(string name) => VmlValue.Length(style.GetValueOrDefault(name)) ?? 0;
        var wrap = item.Child("wrap");
        double? Distance(string side) => VmlValue.Length(style.GetValueOrDefault("mso-wrap-distance-" + side));
        FigurePosition Position(string axis, double offset)
        {
            var from = style.GetValueOrDefault($"mso-position-{axis}-relative") switch { "text" or null => axis == "horizontal" ? "column" : "paragraph", "char" => "character", var other => other };
            var align = style.GetValueOrDefault($"mso-position-{axis}");
            return new FigurePosition(from, align is "absolute" or null ? null : align, offset);
        }
        RelativeSize? Relative(string axis) =>
            Units.Number(style.GetValueOrDefault($"mso-{axis}-percent")) is > 0 and var ratio ? new RelativeSize(style.GetValueOrDefault($"mso-{axis}-relative") ?? "page", Math.Min(ratio / 1000, 20)) : null;
        var order = Units.Number(style.GetValueOrDefault("z-index")) ?? 0;
        return new FloatingFigure(visual, width, height, Position("horizontal", line.X + Side("margin-left") + Side("left")), Position("vertical", line.Y + Side("margin-top") + Side("top")))
        {
            Wrap = wrap.W("type") switch { "square" or "tight" or "through" => WrapKind.Square, "topAndBottom" => WrapKind.TopAndBottom, _ => WrapKind.None }, WrapSide = wrap.W("side") ?? "bothSides",
            Distance = new Thickness(Distance("left") ?? 12, Distance("top") ?? 0, Distance("right") ?? 12, Distance("bottom") ?? 0), Behind = order < 0,
            Order = (long)Math.Clamp(order < 0 ? 1e15 + order : order, 0, 1e15), RelativeWidth = Relative("width"), RelativeHeight = Relative("height"),
        };
    }

    // ---- 図 1 つ ----

    private Visual? ReadVisual(XElement item, int depth)
    {
        reader.Document.Cancellation.ThrowIfCancellationRequested();
        if (depth > MaxDepth) return null;
        var style = VmlValue.Style(item);
        var rotation = VmlValue.Rotation(style.GetValueOrDefault("rotation"));
        var flip = style.GetValueOrDefault("flip") ?? "";
        bool flipH = flip.Contains('x'), flipV = flip.Contains('y');
        if (item.Name.LocalName == "group") return ReadGroup(item, depth, rotation, flipH, flipV);
        if (item.Name.LocalName is not ("shape" or "rect" or "roundrect" or "oval" or "line" or "polyline" or "image")) return null;

        if (item.Child("textpath") is { } path && path.W("string") is { Length: > 0 } words) return new WordArtVisual(words, VmlValue.Style(path), VmlShape.FillColor(item)) { Rotation = rotation };
        if (item.Child("imagedata") is { } image && (image.RelationId("id") ?? image.RelationId("relid") ?? image.RelationId("pict")) is { } id)
        {
            var frame = new XElement("spPr", new XElement("prstGeom", new XAttribute("prst", "rect")), VmlValue.IsOn(item.W("stroked"), false) ? VmlShape.Stroke(item) : null);
            return new PictureVisual(new ShapeAppearance(frame), VmlShape.Picture(image, id), _scope) { Rotation = rotation, FlipH = flipH, FlipV = flipV };
        }
        var type = VmlShape.TypeOf(item);
        if (type == 75) return null; // 画像の枠だけ（中身を読めない）

        var box = item.Child("textbox");
        var content = box?.Child("txbxContent");
        var boxStyle = VmlValue.Style(box);
        if (item.Name.LocalName == "line")
        {
            var (from, to) = LineEnds(item);
            (flipH, flipV) = (to.X < from.X, to.Y < from.Y);
        }
        return new ShapeVisual(new ShapeAppearance(VmlShape.Properties(item, type)), _scope)
        {
            Rotation = rotation, FlipH = flipH, FlipV = flipV, Document = reader.Document, Text = content is null ? null : reader.ReadBlocks(content, BlockContext.Body, 1),
            Format = new TextBoxFormat(VmlValue.Insets(box.W("inset")), style.GetValueOrDefault("v-text-anchor"),
                boxStyle.GetValueOrDefault("layout-flow") switch { "vertical-ideographic" => "eaVert", "vertical" => boxStyle.GetValueOrDefault("mso-layout-flow-alt") == "bottom-to-top" ? "vert270" : "vert", _ => null },
                boxStyle.GetValueOrDefault("mso-fit-shape-to-text") is "t" or "true", style.GetValueOrDefault("mso-wrap-style") == "none"),
        };
    }

    private GroupVisual ReadGroup(XElement group, int depth, double rotation, bool flipH, bool flipV)
    {
        var origin = VmlValue.Pair(group.W("coordorigin"), 0, 0);
        var size = VmlValue.Pair(group.W("coordsize"), 1000, 1000);
        var children = new List<(Visual, Rect)>();
        foreach (var child in group.Elements())
        {
            if (ReadVisual(child, depth + 1) is not { } visual) continue;
            if (child.Name.LocalName == "line")
            {
                var (from, to) = LineEnds(child);
                children.Add((visual, new Rect(from, to)));
                continue;
            }
            // 子の位置と大きさは、グループの中の座標（単位なし）
            var place = VmlValue.Style(child);
            double Number(string name) => Units.Number(place.GetValueOrDefault(name)) ?? 0;
            children.Add((visual, new Rect(Number("left"), Number("top"), Math.Max(0, Number("width")), Math.Max(0, Number("height")))));
        }
        return new GroupVisual(new Rect(origin.X, origin.Y, Math.Max(1, size.X), Math.Max(1, size.Y)), children) { Rotation = rotation, FlipH = flipH, FlipV = flipV };
    }

    private static (Point From, Point To) LineEnds(XElement line) => (VmlValue.Pair(line.W("from"), 0, 0), VmlValue.Pair(line.W("to"), 10, 10));

    private static Rect LineBounds(XElement line)
    {
        var (from, to) = LineEnds(line);
        var rect = new Rect(from, to);
        return new Rect(rect.X, rect.Y, Math.Min(rect.Width, 30_000), Math.Min(rect.Height, 30_000));
    }
}
