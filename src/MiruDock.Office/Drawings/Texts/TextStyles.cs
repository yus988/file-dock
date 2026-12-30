using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Drawings.Texts;

/// <summary>
/// 文字の書式の継承元。Lists は優先の順の lstStyle（図形 → レイアウト → マスター → 既定）、Body は優先の順の bodyPr。
/// FontReference は図形の style の fontRef（Lists の先頭 OwnLists 個より後、残りより先に効く）。
/// </summary>
internal sealed record TextStyles(IReadOnlyList<XElement> Lists, IReadOnlyList<XElement> Body, XElement? FontReference = null, int OwnLists = 0)
{
    public static TextStyles Empty { get; } = new([], []);

    /// <summary>段落の書式の継承元（優先の順）。level は 0 から。</summary>
    public IEnumerable<XElement> Paragraph(XElement? own, int level)
    {
        if (own is not null) yield return own;
        var name = $"lvl{Math.Clamp(level, 0, 8) + 1}pPr";
        foreach (var list in Lists)
            if (list.Child(name) is { } properties) yield return properties;
        foreach (var list in Lists)
            if (list.Child("defPPr") is { } properties) yield return properties;
    }

    /// <summary>文字の書式の継承元（優先の順）。</summary>
    public List<XElement> Run(XElement? own, XElement? paragraph, int level)
    {
        var result = new List<XElement>();
        if (own is not null) result.Add(own);
        if (paragraph?.Child("defRPr") is { } direct) result.Add(direct);
        var name = $"lvl{Math.Clamp(level, 0, 8) + 1}pPr";
        for (var i = 0; i <= Lists.Count; i++)
        {
            if (i == OwnLists && FromReference() is { } reference) result.Add(reference);
            if (i < Lists.Count && Lists[i].Child(name)?.Child("defRPr") is { } defaults) result.Add(defaults);
        }
        foreach (var list in Lists)
            if (list.Child("defPPr")?.Child("defRPr") is { } defaults) result.Add(defaults);
        return result;
    }

    // fontRef（書体の種類と色）を、defRPr と同じ形にする
    private XElement? FromReference()
    {
        if (FontReference is not { } reference) return null;
        var result = new XElement("defRPr");
        if (reference.Elements().FirstOrDefault() is { } color) result.Add(new XElement("solidFill", new XElement(color)));
        if (reference.Attr("idx") is "major" or "minor")
        {
            var prefix = reference.Attr("idx") == "major" ? "+mj" : "+mn";
            result.Add(new XElement("latin", new XAttribute("typeface", prefix + "-lt")), new XElement("ea", new XAttribute("typeface", prefix + "-ea")));
        }
        return result;
    }

    /// <summary>bodyPr の属性（優先の順に、最初に書いてあるもの）。</summary>
    public string? BodyAttribute(string name) => Body.Select(b => b.Attr(name)).FirstOrDefault(v => v is not null);

    public XElement? BodyElement(params string[] names) => Body.Select(b => b.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName))).FirstOrDefault(e => e is not null);
}
