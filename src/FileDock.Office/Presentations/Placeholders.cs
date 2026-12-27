using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings;
using FileDock.Office.Drawings.Texts;

namespace FileDock.Office.Presentations;

/// <summary>図形と、その継承元（スライド → レイアウト → マスターの、同じ役割のプレースホルダー）。</summary>
internal sealed class ShapeSource
{
    private ShapeSource(XElement shape, List<XElement> chain, string? type)
    {
        Shape = shape;
        Chain = chain;
        PlaceholderType = type;
    }

    public XElement Shape { get; }

    /// <summary>図形自身と継承元（優先の順）。</summary>
    public IReadOnlyList<XElement> Chain { get; }

    /// <summary>プレースホルダーの種類。ふつうの図形は null。</summary>
    public string? PlaceholderType { get; }

    public ShapeAppearance Appearance => new([.. Chain.Select(s => s.Child("spPr")).OfType<XElement>()], Shape.Child("style") ?? Chain.Select(s => s.Child("style")).FirstOrDefault(s => s is not null));

    /// <summary>位置と大きさ（最初に書いてあるもの）。</summary>
    public XElement? Transform => Chain.Select(s => (s.Child("spPr") ?? s.Child("grpSpPr"))?.Child("xfrm") ?? s.Child("xfrm")).FirstOrDefault(x => x is not null);

    public static XElement? Placeholder(XElement shape) => shape.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Child("nvPr")?.Child("ph");

    /// <param name="ancestors">継承元を探す部品（レイアウト・マスターの順）。レイアウト・マスター自身の図形なら空かその先だけ。</param>
    public static ShapeSource Create(XElement shape, IReadOnlyList<XElement?> ancestors)
    {
        List<XElement> chain = [shape];
        if (Placeholder(shape) is not { } placeholder) return new ShapeSource(shape, chain, null);
        string type = placeholder.Attr("type") ?? "obj", index = placeholder.Attr("idx") ?? "0";
        foreach (var root in ancestors)
        {
            if (root is null) continue;
            var candidates = Descendants(root).Select(s => (Shape: s, Placeholder: Placeholder(s))).Where(s => s.Placeholder is not null).ToList();
            var found = root.Name.LocalName == "sldMaster"
                ? candidates.FirstOrDefault(c => c.Placeholder.Attr("type") == MasterType(type)).Shape
                : candidates.FirstOrDefault(c => (c.Placeholder.Attr("idx") ?? "0") == index && placeholder.Attr("idx") is not null).Shape
                  ?? candidates.FirstOrDefault(c => MasterType(c.Placeholder.Attr("type") ?? "obj") == MasterType(type)).Shape;
            if (found is null) continue;
            chain.Add(found);
            // スライドで種類を省いたものは、レイアウトの種類に従う
            if (type == "obj" && Placeholder(found).Attr("type") is { } inherited) type = inherited;
        }
        return new ShapeSource(shape, chain, type);
    }

    private static IEnumerable<XElement> Descendants(XElement root) => root.Child("cSld")?.Child("spTree")?.Descendants().Where(e => e.Name.LocalName is "sp" or "pic" or "graphicFrame") ?? [];

    private static string MasterType(string type) => type switch
    {
        "ctrTitle" or "title" => "title",
        "dt" or "ftr" or "sldNum" or "hdr" => type,
        _ => "body",
    };

    /// <summary>文字の書式の継承元。</summary>
    public TextStyles TextStyles(SlideContext context)
    {
        var bodies = Chain.Select(s => s.Child("txBody")).ToList();
        var lists = bodies.Select(b => b.Child2("lstStyle")).OfType<XElement>().ToList();
        var own = lists.Count;
        var styles = context.Master?.Child("txStyles");
        var kind = PlaceholderType is null ? "otherStyle" : MasterType(PlaceholderType) switch { "title" => "titleStyle", "body" => "bodyStyle", _ => "otherStyle" };
        if (styles?.Child(kind) is { } master) lists.Add(master);
        if (context.Pages.DefaultTextStyle is { } defaults) lists.Add(defaults);
        return new TextStyles(lists, [.. bodies.Select(b => b.Child2("bodyPr")).OfType<XElement>()], Chain.Select(s => s.Child("style")).FirstOrDefault(s => s is not null)?.Child("fontRef"), own);
    }
}

internal static class NullableElements
{
    /// <summary>親が無くてもよい Child。</summary>
    public static XElement? Child2(this XElement? element, string name) => element?.Child(name);
}
