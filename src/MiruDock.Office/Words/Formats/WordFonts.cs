using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Formats;

/// <summary>テーマの書体（minorHAnsi・majorEastAsia など）を、実際の名前にする。</summary>
internal sealed class WordFonts
{
    private readonly XElement? _major;
    private readonly XElement? _minor;
    private readonly string _script;

    /// <param name="theme">theme1.xml の根。</param>
    /// <param name="eastAsiaLanguage">settings.xml の themeFontLang の eastAsia。</param>
    public WordFonts(XElement? theme, string? eastAsiaLanguage)
    {
        var scheme = theme?.Child("themeElements")?.Child("fontScheme");
        _major = scheme?.Child("majorFont");
        _minor = scheme?.Child("minorFont");
        _script = eastAsiaLanguage switch
        {
            null => FontCatalog.PreferredScript,
            _ when eastAsiaLanguage.StartsWith("ja", StringComparison.OrdinalIgnoreCase) => "Jpan",
            _ when eastAsiaLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) => "Hang",
            _ when eastAsiaLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase) => eastAsiaLanguage.EndsWith("TW", StringComparison.OrdinalIgnoreCase) || eastAsiaLanguage.EndsWith("HK", StringComparison.OrdinalIgnoreCase) ? "Hant" : "Hans",
            _ => FontCatalog.PreferredScript,
        };
    }

    /// <summary>日本語の書体。英字のテーマの書体（minorHAnsi）が指定されていて日本語の字が無ければ、同じ組の日本語の書体にする。</summary>
    public string? ResolveEastAsian(string? name)
    {
        var font = Resolve(name);
        if (font is null || name!.EndsWith("EastAsia", StringComparison.Ordinal) || FontCatalog.Resolve(font, false, false, false).IsEastAsian) return font;
        return Resolve(name.StartsWith("major", StringComparison.Ordinal) ? "majorEastAsia" : "minorEastAsia") ?? font;
    }

    public string? Resolve(string? name)
    {
        if (name is null) return null;
        var set = name.StartsWith("major", StringComparison.Ordinal) ? _major : _minor;
        if (set is null) return null;
        string? Typeface(string element) => set.Child(element).W("typeface") is { Length: > 0 } value ? value : null;
        if (name.EndsWith("EastAsia", StringComparison.Ordinal)) return Typeface("ea") ?? set.Children("font").FirstOrDefault(f => f.W("script") == _script).W("typeface");
        return name.EndsWith("Bidi", StringComparison.Ordinal) ? Typeface("cs") ?? Typeface("latin") : Typeface("latin");
    }
}
