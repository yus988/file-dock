using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Words;

/// <summary>WordprocessingML の要素・属性の引き方。Word の属性には名前空間が付くので、名前だけで引く。</summary>
internal static class WordXml
{
    /// <summary>属性（w:val など）。名前空間は問わない。</summary>
    public static string? W(this XElement? element, string name)
    {
        for (var attribute = element?.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
            if (attribute.Name.LocalName == name && !attribute.IsNamespaceDeclaration) return attribute.Value;
        return null;
    }

    /// <summary>子の要素の val。</summary>
    public static string? Val(this XElement? element, string child) => element?.Child(child).W("val");

    public static bool IsOff(string? value) => value is "0" or "false" or "off";

    /// <summary>「あれば有効」の要素（w:b など）。無ければ null（継承する）。</summary>
    public static bool? Flag(this XElement? element, string child) => element?.Child(child) is { } e ? !IsOff(e.W("val")) : null;

    /// <summary>長さ（ふつうは 1/20 ポイント。「12pt」のような単位付きもある）→ DIP。</summary>
    public static double? Length(string? value)
    {
        if (Units.Number(value) is not { } number) return null;
        // 単位付きは EMU で返ってくる
        var dip = char.IsAsciiLetter(value![^1]) ? number / Units.EmuPerDip : Units.Twip(number);
        return Math.Clamp(dip, -30_000, 30_000);
    }

    public static double? Length(this XElement? element, string attribute) => Length(element.W(attribute));

    public static int? Int(this XElement? element, string attribute) => element.W(attribute) is { } value && Units.Number(value) is { } number ? (int)Math.Clamp(number, -1_000_000_000, 1_000_000_000) : null;
}
