using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Text;

namespace FileDock.Office.Drawings.Texts;

/// <summary>DrawingML の文字の書式（rPr・defRPr・endParaRPr）を、優先の順に重ねて CharStyle にする。</summary>
internal static class RunReader
{
    /// <summary>chain は優先の順。どの属性・要素も、最初に書いてあるものを使う。scale は自動縮小の倍率。</summary>
    public static CharStyle Read(IReadOnlyList<XElement> chain, DrawingScope scope, double scale = 1)
    {
        string? Attribute(string name)
        {
            foreach (var e in chain)
                if (e.Attr(name) is { } value) return value;
            return null;
        }

        XElement? Element(string name)
        {
            foreach (var e in chain)
                if (e.Child(name) is { } child) return child;
            return null;
        }

        var size = Math.Clamp(Units.CentiPoint(Units.Number(Attribute("sz")) ?? 1800) * scale, 0.5, 4000);
        var fillElement = chain.Select(FillReader.Find).FirstOrDefault(f => f is not null);
        Brush? fill = fillElement?.Name.LocalName == "noFill" ? null
            : FillReader.MainColor(fillElement, scope) is { } color ? ColorReader.Brush(color)
            : fillElement?.Name.LocalName == "blipFill" ? Brushes.Gray : ColorReader.Brush(scope.Color(TextOne) ?? Colors.Black);
        var underline = Attribute("u") switch
        {
            null or "none" => UnderlineKind.None,
            "dbl" => UnderlineKind.Double,
            "heavy" => UnderlineKind.Thick,
            "dotted" or "dottedHeavy" => UnderlineKind.Dotted,
            "dash" or "dashHeavy" or "dashLong" or "dashLongHeavy" => UnderlineKind.Dash,
            "dotDash" or "dotDashHeavy" or "dotDotDash" or "dotDotDashHeavy" => UnderlineKind.DotDash,
            "wavy" or "wavyHeavy" or "wavyDbl" => UnderlineKind.Wave,
            _ => UnderlineKind.Single,
        };
        // リンクは、テーマのリンクの色と下線になる（色を変えたリンクは、拡張の印でそう書いてある）
        if (chain.Count > 0 && chain[0].Child("hlinkClick") is { } link && link.RelationId("id") is { Length: > 0 } && chain[0].Descendants().All(e => e.Name.LocalName != "hlinkClr"))
        {
            fill = ColorReader.Brush(scope.Theme[scope.Colors["hlink"]] ?? Colors.Blue);
            if (underline == UnderlineKind.None) underline = UnderlineKind.Single;
        }

        var rise = Units.Percent(Attribute("baseline")) ?? 0;
        var latin = scope.Theme.ResolveFont(Element("latin").Attr("typeface")) ?? scope.Theme.Minor.Latin;
        var line = LineReader.Create([chain.Select(e => e.Child("ln")).FirstOrDefault(l => l is not null)], scope, new Rect(0, 0, size, size));
        return new CharStyle
        {
            Latin = latin,
            EastAsian = scope.Theme.ResolveFont(Element("ea").Attr("typeface")) ?? scope.Theme.Minor.EastAsian ?? (FontCatalog.Resolve(latin, false, false, false).IsEastAsian ? latin : "MS PGothic"),
            Symbol = Element("sym").Attr("typeface"),
            Size = size,
            Bold = XmlNames.IsTrue(Attribute("b")),
            Italic = XmlNames.IsTrue(Attribute("i")),
            Underline = underline,
            UnderlineBrush = scope.Color(Element("uFill")?.Child("solidFill")) is { } underlineColor ? ColorReader.Brush(underlineColor) : null,
            Strike = Attribute("strike") switch { "sngStrike" => StrikeKind.Single, "dblStrike" => StrikeKind.Double, _ => StrikeKind.None },
            Fill = fill,
            Outline = line?.Pen,
            Highlight = scope.Color(Element("highlight")) is { } highlight ? ColorReader.Brush(highlight) : null,
            Caps = Attribute("cap") switch { "all" => CapsKind.All, "small" => CapsKind.Small, _ => CapsKind.None },
            Spacing = Units.CentiPoint(Units.Number(Attribute("spc")) ?? 0) * scale,
            Rise = rise,
            ScriptScale = rise == 0 ? 1 : 2.0 / 3,
            YenForBackslash = Attribute("lang")?.StartsWith("ja", StringComparison.OrdinalIgnoreCase) == true,
            PreferEastAsian = Attribute("lang") is { } lang && (lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("ko", StringComparison.OrdinalIgnoreCase)),
        };
    }

    private static readonly XElement TextOne = new("schemeClr", new XAttribute("val", "tx1"));
}
