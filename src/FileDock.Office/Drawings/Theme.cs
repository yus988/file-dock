using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Text;

namespace FileDock.Office.Drawings;

/// <summary>テーマ（色・書体・塗りと線の型）。</summary>
internal sealed class Theme
{
    private static readonly Dictionary<string, uint> DefaultColors = new()
    {
        ["dk1"] = 0x000000, ["lt1"] = 0xFFFFFF, ["dk2"] = 0x44546A, ["lt2"] = 0xE7E6E6, ["accent1"] = 0x4472C4, ["accent2"] = 0xED7D31, ["accent3"] = 0xA5A5A5,
        ["accent4"] = 0xFFC000, ["accent5"] = 0x5B9BD5, ["accent6"] = 0x70AD47, ["hlink"] = 0x0563C1, ["folHlink"] = 0x954F72,
    };

    private readonly Dictionary<string, Color> _colors = [];
    private readonly XElement? _format;

    public Theme(XElement? root)
    {
        foreach (var (name, rgb) in DefaultColors) _colors[name] = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var elements = root?.Child("themeElements");
        foreach (var entry in elements?.Child("clrScheme")?.Elements() ?? [])
            if (entry.Elements().FirstOrDefault() is { } value && ColorReader.ReadPlain(value) is { } color) _colors[entry.Name.LocalName] = color;
        var fonts = elements?.Child("fontScheme");
        Major = new FontSet(fonts?.Child("majorFont"));
        Minor = new FontSet(fonts?.Child("minorFont"));
        _format = elements?.Child("fmtScheme");
    }

    /// <summary>見出しの書体・本文の書体。</summary>
    public FontSet Major { get; }

    public FontSet Minor { get; }

    /// <summary>色（dk1・lt1・accent1 など。bg1 などの読み替えは ColorMap で済ませておく）。</summary>
    public Color? this[string name] => _colors.TryGetValue(name, out var color) ? color : null;

    /// <summary>塗りの型（番号は 1 から。1001 からは背景用）。</summary>
    public XElement? Fill(int index) => index >= 1001
        ? _format?.Child("bgFillStyleLst")?.Elements().ElementAtOrDefault(index - 1001)
        : index >= 1 ? _format?.Child("fillStyleLst")?.Elements().ElementAtOrDefault(index - 1) : null;

    public XElement? Line(int index) => index >= 1 ? _format?.Child("lnStyleLst")?.Elements().ElementAtOrDefault(index - 1) : null;

    public XElement? Effect(int index) => index >= 1 ? _format?.Child("effectStyleLst")?.Elements().ElementAtOrDefault(index - 1)?.Child("effectLst") : null;

    /// <summary>「+mn-lt」のような、テーマの書体を指す名前を実際の名前にする。ふつうの名前はそのまま、空は null。</summary>
    public string? ResolveFont(string? typeface)
    {
        if (string.IsNullOrWhiteSpace(typeface)) return null;
        if (typeface[0] != '+') return typeface;
        var set = typeface.StartsWith("+mj", StringComparison.Ordinal) ? Major : Minor;
        return typeface.EndsWith("-ea", StringComparison.Ordinal) ? set.EastAsian : typeface.EndsWith("-cs", StringComparison.Ordinal) ? set.Complex : set.Latin;
    }

    internal sealed class FontSet
    {
        public FontSet(XElement? element)
        {
            Latin = Name(element, "latin") ?? "Calibri";
            // 日本語版の Office は、ea が空なら言語ごとの表の名前を使う
            EastAsian = Name(element, "ea") ?? element.Children("font").FirstOrDefault(f => f.Attr("script") == FontCatalog.PreferredScript).Attr("typeface");
            Complex = Name(element, "cs");
        }

        public string Latin { get; }

        /// <summary>日本語の書体。決まっていなければ null。</summary>
        public string? EastAsian { get; }

        public string? Complex { get; }

        private static string? Name(XElement? element, string name) => element?.Child(name).Attr("typeface") is { Length: > 0 } value ? value : null;
    }
}

/// <summary>bg1・tx1 などの名前を、テーマの色の名前にする（スライド マスターの clrMap、Word の clrSchemeMapping）。</summary>
internal sealed class ColorMap
{
    private readonly Dictionary<string, string> _map = new() { ["bg1"] = "lt1", ["tx1"] = "dk1", ["bg2"] = "lt2", ["tx2"] = "dk2" };

    public static ColorMap Default { get; } = new(null);

    public ColorMap(XElement? element)
    {
        foreach (var attribute in element?.Attributes() ?? [])
            if (!attribute.IsNamespaceDeclaration) _map[attribute.Name.LocalName] = attribute.Value;
    }

    public string this[string name] => _map.GetValueOrDefault(name, name);
}
