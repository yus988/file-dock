using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Charts;
using FileDock.Office.Drawings;
using FileDock.Office.Drawings.Texts;

namespace FileDock.Office.Presentations;

/// <summary>グループの中の座標を、スライドの座標にする。回転は、描くときに座標ごと回す。</summary>
internal readonly record struct GroupTransform(double ScaleX, double ScaleY, double OffsetX, double OffsetY, bool FlipH, bool FlipV)
{
    public static GroupTransform Identity { get; } = new(1, 1, 0, 0, false, false);

    /// <summary>図形の位置・回転・反転（スライドの座標）。大きさが書いていなければ null。</summary>
    public (Rect Bounds, double Rotation, bool FlipH, bool FlipV)? Place(XElement? transform)
    {
        if (transform?.Child("off") is not { } offset || transform.Child("ext") is not { } extent) return null;
        double x = Units.Emu(offset.Attr("x")), y = Units.Emu(offset.Attr("y")), width = Math.Max(0, Units.Emu(extent.Attr("cx"))), height = Math.Max(0, Units.Emu(extent.Attr("cy")));
        if (width > 1_000_000 || height > 1_000_000 || Math.Abs(x) > 1_000_000 || Math.Abs(y) > 1_000_000) return null;
        var bounds = new Rect(OffsetX + x * ScaleX, OffsetY + y * ScaleY, width * Math.Abs(ScaleX), height * Math.Abs(ScaleY));
        if (ScaleX < 0) bounds.X -= bounds.Width;
        if (ScaleY < 0) bounds.Y -= bounds.Height;
        var rotation = Units.Angle(transform.Attr("rot"));
        if (FlipH != FlipV) rotation = -rotation;
        return (bounds, rotation, XmlNames.IsTrue(transform.Attr("flipH")) != FlipH, XmlNames.IsTrue(transform.Attr("flipV")) != FlipV);
    }

    /// <summary>グループの中へ入る。bounds はグループの位置（スライドの座標）。</summary>
    public static GroupTransform Enter(XElement? transform, Rect bounds, bool flipH, bool flipV)
    {
        var childOffset = transform?.Child("chOff");
        var childExtent = transform?.Child("chExt");
        double width = Units.Emu(childExtent.Attr("cx")), height = Units.Emu(childExtent.Attr("cy"));
        double scaleX = width > 0 ? bounds.Width / width : 1, scaleY = height > 0 ? bounds.Height / height : 1;
        double x = Units.Emu(childOffset.Attr("x")), y = Units.Emu(childOffset.Attr("y"));
        return new GroupTransform(
            flipH ? -scaleX : scaleX, flipV ? -scaleY : scaleY,
            flipH ? bounds.Right + x * scaleX : bounds.X - x * scaleX, flipV ? bounds.Bottom + y * scaleY : bounds.Y - y * scaleY, flipH, flipV);
    }
}

/// <summary>スライド 1 枚を描く: 背景 → マスターの図形 → レイアウトの図形 → スライドの図形。</summary>
internal sealed class SlidePainter(DrawingContext dc, SlideContext context, Rect page)
{
    private const int MaxDepth = 40;

    public void Paint(DrawingScope slide, DrawingScope? layout, DrawingScope? master)
    {
        PaintBackground(slide, layout, master);
        var showLayout = !IsFalse(context.Slide.Attr("showMasterSp"));
        if (showLayout && master is not null && !IsFalse(context.Layout.Attr("showMasterSp"))) PaintTree(context.Master, master, [], placeholders: false);
        if (showLayout && layout is not null) PaintTree(context.Layout, layout, [context.Master], placeholders: false);
        PaintTree(context.Slide, slide, [context.Layout, context.Master], placeholders: true);
    }

    private static bool IsFalse(string? value) => value is "0" or "false";

    private void PaintBackground(DrawingScope slide, DrawingScope? layout, DrawingScope? master)
    {
        foreach (var (root, scope) in new[] { (context.Slide, slide), (context.Layout, layout), (context.Master, master) })
        {
            if (scope is null || root?.Child("cSld")?.Child("bg") is not { } background) continue;
            var reference = background.Child("bgRef");
            var fill = reference is null ? FillReader.Find(background.Child("bgPr")) : slide.Theme.Fill(Units.Int(reference.Attr("idx")));
            if (FillReader.Create(fill, scope, page, scope.Color(reference)) is { } brush) dc.DrawRectangle(brush, null, page);
            return;
        }
    }

    private void PaintTree(XElement? root, DrawingScope scope, IReadOnlyList<XElement?> ancestors, bool placeholders)
    {
        if (root?.Child("cSld")?.Child("spTree") is { } tree) PaintChildren(tree, scope, ancestors, GroupTransform.Identity, placeholders, 0);
    }

    private void PaintChildren(XElement parent, DrawingScope scope, IReadOnlyList<XElement?> ancestors, GroupTransform group, bool placeholders, int depth)
    {
        if (depth > MaxDepth) return;
        foreach (var shape in parent.Elements())
        {
            context.Pages.Cancellation.ThrowIfCancellationRequested();
            if (IsHidden(shape) || !placeholders && ShapeSource.Placeholder(shape) is not null) continue;
            switch (shape.Name.LocalName)
            {
                case "sp":
                case "cxnSp":
                    PaintShape(ShapeSource.Create(shape, ancestors), scope, group);
                    break;
                case "pic":
                    PaintPicture(ShapeSource.Create(shape, ancestors), scope, group);
                    break;
                case "grpSp":
                    PaintGroup(shape, scope, ancestors, group, placeholders, depth);
                    break;
                case "graphicFrame":
                    PaintFrame(ShapeSource.Create(shape, ancestors), scope, group);
                    break;
            }
        }
    }

    private static bool IsHidden(XElement shape) => shape.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Child("cNvPr") is { } properties && XmlNames.IsTrue(properties.Attr("hidden"));

    private void PaintGroup(XElement shape, DrawingScope scope, IReadOnlyList<XElement?> ancestors, GroupTransform group, bool placeholders, int depth)
    {
        var properties = shape.Child("grpSpPr");
        var transform = properties?.Child("xfrm");
        // 位置の無いグループは、外側と同じ座標
        if (group.Place(transform) is not { } place)
        {
            PaintChildren(shape, scope, ancestors, group, placeholders, depth + 1);
            return;
        }
        var inner = GroupTransform.Enter(transform, place.Bounds, place.FlipH, place.FlipV);
        if (FillReader.Find(properties) is { } fill && fill.Name.LocalName != "grpFill") scope = scope.WithGroupFill(fill, place.Bounds);
        Rotated(place.Bounds, place.Rotation, () => PaintChildren(shape, scope, ancestors, inner, placeholders, depth + 1));
    }

    private void Rotated(Rect bounds, double rotation, Action paint)
    {
        if (rotation != 0) dc.PushTransform(new RotateTransform(rotation, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
        paint();
        if (rotation != 0) dc.Pop();
    }

    private void PaintShape(ShapeSource source, DrawingScope scope, GroupTransform group)
    {
        if (group.Place(source.Transform) is not { } place) return;
        PaintShape(source.Appearance, source.Shape.Child("txBody"), source.TextStyles(context), place, scope);
    }

    private void PaintShape(ShapeAppearance appearance, XElement? text, TextStyles styles, (Rect Bounds, double Rotation, bool FlipH, bool FlipV) place, DrawingScope scope, Rect? textBounds = null)
    {
        var area = place.Bounds;
        Rotated(place.Bounds, place.Rotation, () => area = ShapePainter.Paint(dc, appearance, place.Bounds, scope, place.FlipH, place.FlipV, place.Rotation));
        if (text is null) return;
        var body = new TextBody(text, styles, scope, context.FieldText, context.Pages.Kinsoku, ShapePainter.EffectsForText(appearance, scope));
        if (body.IsEmpty) return;
        // 上下に反転した図形の文字は、逆さになる
        var rotation = XmlNames.IsTrue(styles.BodyAttribute("upright")) ? 0 : place.Rotation + (place.FlipV ? 180 : 0);
        if (place.FlipV) area = new Rect(place.Bounds.X + place.Bounds.Right - area.Right, place.Bounds.Y + place.Bounds.Bottom - area.Bottom, area.Width, area.Height);
        Rotated(place.Bounds, rotation, () => body.Draw(dc, textBounds ?? area));
    }

    private void PaintPicture(ShapeSource source, DrawingScope scope, GroupTransform group)
    {
        if (group.Place(source.Transform) is not { } place || source.Shape.Child("blipFill") is not { } fill) return;
        PaintPicture(source.Appearance, fill, place, scope);
    }

    private void PaintPicture(ShapeAppearance appearance, XElement fill, (Rect Bounds, double Rotation, bool FlipH, bool FlipV) place, DrawingScope scope)
    {
        Rotated(place.Bounds, place.Rotation, () => ShapePainter.PaintPicture(dc, appearance, fill, place.Bounds, scope, place.FlipH, place.FlipV, place.Rotation));
    }

    private void PaintFrame(ShapeSource source, DrawingScope scope, GroupTransform group)
    {
        if (group.Place(source.Transform) is not { } place || source.Shape.Child("graphic")?.Child("graphicData") is not { } data) return;
        foreach (var content in data.Elements())
        {
            switch (content.Name.LocalName)
            {
                case "tbl":
                    new TablePainter(dc, context, scope).Paint(content, place.Bounds);
                    break;
                case "chart":
                    if (scope.PartOf(content.RelationId("id")) is { } chart) ChartPainter.Paint(dc, scope, chart, place.Bounds, context.Pages.Cancellation);
                    break;
                case "relIds":
                    PaintDiagram(scope, content, place.Bounds);
                    break;
                case "oleObj":
                    // 埋め込みのオブジェクトは、一緒に保存されている絵を出す
                    if (content.Child("pic") is { } picture && picture.Child("blipFill") is { } fill)
                        PaintPicture(new ShapeAppearance(picture.Child("spPr")), fill, (group.Place(picture.Child("spPr")?.Child("xfrm")) ?? place) with { Bounds = place.Bounds }, scope);
                    break;
            }
        }
    }

    // ---- SmartArt ----

    /// <summary>SmartArt は、PowerPoint が一緒に保存した、図形に直した結果（diagrams/drawing*.xml）を描く。</summary>
    private void PaintDiagram(DrawingScope scope, XElement ids, Rect bounds)
    {
        // どの図の drawing かは、データの部品の拡張（dataModelExt の relId）に書いてある
        var data = scope.PartOf(ids.RelationId("dm"));
        var relation = data is null ? null : scope.Package.LoadXml(data)?.Descendants().FirstOrDefault(e => e.Name.LocalName == "dataModelExt").Attr("relId");
        var part = scope.PartOf(relation);
        if (part is null || scope.Package.LoadMarkup(part)?.Child("spTree") is not { } tree) return;
        var inner = new DrawingScope(scope.Package, part, scope.Theme, scope.Colors, scope.Images);
        PaintDiagramShapes(tree, inner, new GroupTransform(1, 1, bounds.X, bounds.Y, false, false), 0);
    }

    private void PaintDiagramShapes(XElement parent, DrawingScope scope, GroupTransform group, int depth)
    {
        if (depth > MaxDepth) return;
        foreach (var shape in parent.Elements())
        {
            var properties = shape.Child("spPr") ?? shape.Child("grpSpPr");
            if (group.Place(properties?.Child("xfrm")) is not { } place) continue;
            switch (shape.Name.LocalName)
            {
                case "sp":
                    var text = shape.Child("txBody");
                    var styles = new TextStyles([.. new[] { text.Child2("lstStyle"), context.Pages.DefaultTextStyle }.OfType<XElement>()], [.. new[] { text.Child2("bodyPr") }.OfType<XElement>()], shape.Child("style")?.Child("fontRef"), 1);
                    // 文字の範囲は、図形とは別に書いてある（回転は、図形の回転に足す分）
                    var textPlace = group.Place(shape.Child("txXfrm"));
                    PaintShape(new ShapeAppearance(properties, shape.Child("style")), null, styles, place, scope);
                    if (text is not null && (textPlace ?? place) is var target)
                        Rotated(target.Bounds, textPlace is null ? place.Rotation : place.Rotation + target.Rotation, () => new TextBody(text, styles, scope, null, context.Pages.Kinsoku).Draw(dc, target.Bounds));
                    break;
                case "pic" when shape.Child("blipFill") is { } fill:
                    PaintPicture(new ShapeAppearance(properties, shape.Child("style")), fill, place, scope);
                    break;
                case "grpSp":
                    PaintDiagramShapes(shape, scope, GroupTransform.Enter(properties?.Child("xfrm"), place.Bounds, place.FlipH, place.FlipV), depth + 1);
                    break;
            }
        }
    }
}
