using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FileDock.Office.Text;

/// <summary>
/// 書体の名前から書体を探す。PC に無い書体は、名前から明朝系・ゴシック系を見分けて近いものにする。どのスレッドから呼んでもよい。
/// ファイルに書かれた名前は、この PC にある書体の名前と突き合わせるだけで、FontFamily に渡さない（FontFamily は URI も受け付けるため）。
/// </summary>
internal static class FontCatalog
{
    private const string JapaneseSans = "Yu Gothic";
    private const string JapaneseSerif = "Yu Mincho";

    private static readonly Lazy<Dictionary<string, FontFamily>> Families = new(() =>
    {
        var result = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in Fonts.SystemFontFamilies)
        {
            result.TryAdd(Normalize(family.Source), family);
            foreach (var name in family.FamilyNames.Values) result.TryAdd(Normalize(name), family);
        }
        return result;
    });

    private static readonly ConcurrentDictionary<(string Name, bool EastAsian, bool Bold, bool Italic), FontFace> Faces = new();
    private static readonly ConcurrentDictionary<(int CodePoint, bool Bold, bool Italic), FontFace?> Fallbacks = new();

    // Office に付くか、ほかの OS の書体で、この PC に無いことが多いもの → 近いもの（前から順に、あるもの）
    private static readonly Dictionary<string, string[]> Substitutes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Aptos"] = ["Segoe UI"],
        ["Aptos Display"] = ["Segoe UI"],
        ["Helvetica"] = ["Arial"],
        ["Helvetica Neue"] = ["Arial"],
        ["Times"] = ["Times New Roman"],
        ["Courier"] = ["Courier New"],
        ["Century"] = ["Century Schoolbook", "Georgia"],
        ["Century Gothic"] = ["Segoe UI"],
        ["Osaka"] = ["MS PGothic"],
        ["Noto Sans JP"] = ["Noto Sans CJK JP", JapaneseSans],
        ["Noto Sans CJK JP"] = ["Noto Sans JP", JapaneseSans],
        ["Noto Serif JP"] = ["Noto Serif CJK JP", JapaneseSerif],
        ["MS P明朝"] = ["MS PMincho", JapaneseSerif],
        ["MS 明朝"] = ["MS Mincho", JapaneseSerif],
        ["HG丸ゴシックM-PRO"] = ["BIZ UDPGothic", "Meiryo"],
        ["HGMaruGothicMPRO"] = ["BIZ UDPGothic", "Meiryo"],
        ["HGP創英角ゴシックUB"] = ["Meiryo"],
        ["HGS創英角ゴシックUB"] = ["Meiryo"],
        ["HG創英角ゴシックUB"] = ["Meiryo"],
        ["Yu Gothic"] = ["Meiryo", "MS PGothic"],
        ["Yu Mincho"] = ["MS PMincho", "BIZ UDPMincho", "Yu Gothic"],
    };

    private static readonly string[] SerifHints = ["mincho", "明朝", "ming", "明體", "song", "宋", "serif", "roman", "garamond", "century", "cambria", "georgia", "book", "palatino", "bodoni", "didot", "行書", "楷書", "教科書", "kyokasho", "caslon", "baskerville"];

    private static readonly string[] FallbackNames =
        ["Yu Gothic", "Meiryo", "MS Gothic", "Segoe UI", "Segoe UI Symbol", "Segoe UI Emoji", "Cambria Math", "Microsoft YaHei", "Microsoft JhengHei", "Malgun Gothic", "Segoe UI Historic", "Arial Unicode MS", "SimSun-ExtB", "MingLiU-ExtB"];

    public static bool IsInstalled(string? name) => name is not null && FindInstalled(name) is not null;

    /// <summary>書体。eastAsian は、無い書体を日本語の書体で代えるかどうか。</summary>
    public static FontFace Resolve(string? name, bool eastAsian, bool bold, bool italic) =>
        Faces.GetOrAdd((name ?? string.Empty, eastAsian, bold, italic), static key =>
        {
            // 「Arial Black」のような太い書体の太字: WPF に太字を頼むと、同じ系統の細い太字（Arial Bold）が返るので、そのまま使う
            if (key.Bold && Resolve(key.Name, key.EastAsian, false, key.Italic) is { Glyphs.Weight: var weight } heavy && weight.ToOpenTypeWeight() > 700) return heavy;
            foreach (var candidate in Candidates(key.Name, key.EastAsian))
            {
                if (FindInstalled(candidate) is not { } found) continue;
                if (FontFace.Create(found.Family, found.Family.Source, key.Bold, key.Italic, found.Weight, found.Stretch) is { } face) return face;
            }
            foreach (var family in Families.Value.Values)
                if (FontFace.Create(family, family.Source, key.Bold, key.Italic) is { IsSymbol: false } face) return face;
            throw new InvalidOperationException("この PC に使える書体がありません");
        });

    /// <summary>この文字を持つ書体（指定の書体に無い文字用）。どれにも無ければ null。</summary>
    public static FontFace? FallbackFor(int codePoint, bool bold, bool italic) =>
        Fallbacks.GetOrAdd((codePoint, bold, italic), static key =>
        {
            foreach (var name in FallbackNames)
            {
                if (FindInstalled(name) is null) continue;
                var face = Resolve(name, true, key.Bold, key.Italic);
                if (face.TryGetGlyph(key.CodePoint, out _)) return face;
            }
            return null;
        });

    private static IEnumerable<string> Candidates(string name, bool eastAsian)
    {
        if (name.Length > 0) yield return name;
        if (Substitutes.TryGetValue(Normalize(name), out var list))
            foreach (var other in list) yield return other;
        var serif = SerifHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));
        if (eastAsian || name.Any(c => c > 0x2E80))
        {
            foreach (var other in serif ? new[] { JapaneseSerif, "MS PMincho", JapaneseSans } : [JapaneseSans, "Meiryo", "MS PGothic", "MS Gothic"]) yield return other;
        }
        foreach (var other in serif ? new[] { "Times New Roman", "Georgia" } : ["Segoe UI", "Arial", "Calibri"]) yield return other;
    }

    /// <summary>
    /// この PC にある書体。「Calibri Light」「Yu Gothic Medium」のように太さまで名前に入っているものは、
    /// WPF では 1 つの書体の中の太さなので、名前を分けて探す。
    /// </summary>
    private static (FontFamily Family, FontWeight? Weight, FontStretch? Stretch)? FindInstalled(string name)
    {
        var key = Normalize(name);
        if (key.Length == 0) return null;
        if (Families.Value.TryGetValue(key, out var family)) return (family, null, null);
        for (var cut = key.LastIndexOf(' '); cut > 0; cut = key.LastIndexOf(' ', cut - 1))
        {
            if (!Families.Value.TryGetValue(key[..cut], out var parent)) continue;
            var rest = key[(cut + 1)..];
            foreach (var typeface in parent.GetTypefaces())
            {
                if (typeface.Style != FontStyles.Normal || !typeface.FaceNames.Values.Any(f => string.Equals(Normalize(f), rest, StringComparison.OrdinalIgnoreCase))) continue;
                return (parent, typeface.Weight, typeface.Stretch);
            }
        }
        return null;
    }

    /// <summary>全角・半角の英数字とカナの書き方の揺れをならす（「ＭＳ Ｐゴシック」と「MS Pｺﾞｼｯｸ」）。</summary>
    private static string Normalize(string name)
    {
        foreach (var c in name)
            if (c > 0x7F) return name.Normalize(System.Text.NormalizationForm.FormKC).Trim();
        return name.Trim();
    }

    /// <summary>日本語の環境か（テーマに日本語の書体が複数あるときの選び方に使う）。</summary>
    public static string PreferredScript => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "zh" => CultureInfo.CurrentUICulture.Name.Contains("TW", StringComparison.OrdinalIgnoreCase) || CultureInfo.CurrentUICulture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ? "Hant" : "Hans",
        "ko" => "Hang",
        _ => "Jpan",
    };
}
