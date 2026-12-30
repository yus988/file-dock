using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Formats;

/// <summary>文字の色。Color が null なら「自動」（地が暗ければ白、ふつうは黒）。</summary>
internal readonly record struct TextColor(Color? Color);

/// <summary>文字の書式（w:rPr）。null は「書いていない」。</summary>
internal sealed record RunFormat
{
    public static RunFormat Empty { get; } = new();

    public string? Ascii { get; init; }
    public string? EastAsia { get; init; }
    public double? Size { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Caps { get; init; }
    public bool? SmallCaps { get; init; }
    public bool? Strike { get; init; }
    public bool? DoubleStrike { get; init; }
    public bool? Hidden { get; init; }
    public UnderlineKind? Underline { get; init; }
    public Color? UnderlineColor { get; init; }
    public TextColor? Color { get; init; }

    /// <summary>どこにも色の指定が無いときの色（図形の中の文字の、図形のスタイルの色）。</summary>
    public Color? DefaultColor { get; init; }

    /// <summary>蛍光ペン。「なし」は透明。</summary>
    public Color? Highlight { get; init; }

    public Color? Shade { get; init; }

    /// <summary>1 = 上付き、-1 = 下付き、0 = ふつう。</summary>
    public int? Script { get; init; }

    public double? Position { get; init; }
    public double? Spacing { get; init; }
    public double? Scale { get; init; }

    /// <summary>この大きさ以上の文字で、字の詰め（カーニング）をする。0 はしない。</summary>
    public double? Kern { get; init; }

    public BorderLine? Border { get; init; }

    /// <summary>圏点（「dot」「comma」など）。</summary>
    public string? Emphasis { get; init; }

    public bool? PreferEastAsian { get; init; }

    /// <summary>英字の言語（w:lang の val）が日本語・中国語・韓国語。空の段落の高さが、日本語の書体で決まるようになる。</summary>
    public bool? IsEastAsianLanguage { get; init; }

    /// <summary>ワードアート風の塗り（w14:textFill）。透明は「塗りなし」。</summary>
    public Color? TextFill { get; init; }

    public Color? OutlineColor { get; init; }
    public double? OutlineWidth { get; init; }

    public static RunFormat Read(XElement? element, WordColors colors, WordFonts fonts, Func<XElement, Color?> drawingColor)
    {
        if (element is null || !element.HasElements) return Empty;
        var result = new RunFormat();
        foreach (var item in element.Elements())
        {
            var value = item.W("val");
            var on = !WordXml.IsOff(value);
            switch (item.Name.LocalName)
            {
                case "rFonts":
                    result = result with
                    {
                        Ascii = fonts.Resolve(item.W("asciiTheme")) ?? item.W("ascii") ?? fonts.Resolve(item.W("hAnsiTheme")) ?? item.W("hAnsi") ?? result.Ascii,
                        EastAsia = fonts.ResolveEastAsian(item.W("eastAsiaTheme")) ?? item.W("eastAsia") ?? result.EastAsia,
                        PreferEastAsian = item.W("hint") is { } hint ? hint == "eastAsia" : result.PreferEastAsian,
                    };
                    break;
                case "sz" when WordXml.Length(value) is { } size:
                    // 半ポイント単位
                    result = result with { Size = Math.Clamp(char.IsAsciiLetter(value![^1]) ? size : size * 10, 0.7, 2200) };
                    break;
                case "b": result = result with { Bold = on }; break;
                case "i": result = result with { Italic = on }; break;
                case "caps": result = result with { Caps = on }; break;
                case "smallCaps": result = result with { SmallCaps = on }; break;
                case "strike": result = result with { Strike = on }; break;
                case "dstrike": result = result with { DoubleStrike = on }; break;
                case "vanish": result = result with { Hidden = on }; break;
                case "u":
                    result = result with { Underline = ReadUnderline(value), UnderlineColor = colors.Read(item, "color") };
                    break;
                // 「自動」は null の色として持つ（テーマの色の後に自動で上書きできるように）
                case "color": result = result with { Color = new TextColor(colors.Read(item)) }; break;
                case "highlight": result = result with { Highlight = WordColors.Highlight(value) ?? Colors.Transparent }; break;
                case "shd": result = result with { Shade = colors.Shade(item) ?? Colors.Transparent }; break;
                case "vertAlign": result = result with { Script = value switch { "superscript" => 1, "subscript" => -1, _ => 0 } }; break;
                case "position": result = result with { Position = (WordXml.Length(value) ?? 0) * (value is { Length: > 0 } && char.IsAsciiLetter(value[^1]) ? 1 : 10) }; break;
                case "spacing": result = result with { Spacing = WordXml.Length(value) ?? 0 }; break;
                case "w": result = result with { Scale = Math.Clamp((Units.Number(value?.TrimEnd('%')) ?? 100) / 100, 0.01, 6) }; break;
                case "kern": result = result with { Kern = (WordXml.Length(value) ?? 0) * 10 }; break;
                case "bdr": result = result with { Border = BorderLine.Read(item, colors) }; break;
                case "lang" when value is { Length: >= 2 }: result = result with { IsEastAsianLanguage = value[..2].ToLowerInvariant() is "ja" or "zh" or "ko" }; break;
                case "em": result = result with { Emphasis = value }; break;
                case "textFill":
                    result = result with { TextFill = item.Child("noFill") is not null ? Colors.Transparent : drawingColor(item) };
                    break;
                case "textOutline" when item.Child("noFill") is null && drawingColor(item) is { } outline:
                    result = result with { OutlineColor = outline, OutlineWidth = Units.Emu(item.W("w"), 1) };
                    break;
            }
        }
        return result;
    }

    private static UnderlineKind ReadUnderline(string? value) => value switch
    {
        "none" => UnderlineKind.None,
        "double" or "wavyDouble" => UnderlineKind.Double,
        "thick" => UnderlineKind.Thick,
        "dotted" or "dottedHeavy" => UnderlineKind.Dotted,
        "dash" or "dashedHeavy" or "dashLong" or "dashLongHeavy" => UnderlineKind.Dash,
        "dotDash" or "dashDotHeavy" or "dotDotDash" or "dashDotDotHeavy" => UnderlineKind.DotDash,
        "wave" or "wavyHeavy" => UnderlineKind.Wave,
        _ => UnderlineKind.Single,
    };

    /// <summary>upper に書いてあるものを優先して重ねる。</summary>
    public static RunFormat Over(RunFormat lower, RunFormat upper)
    {
        if (ReferenceEquals(upper, Empty)) return lower;
        if (ReferenceEquals(lower, Empty)) return upper;
        return new RunFormat
        {
            Ascii = upper.Ascii ?? lower.Ascii, EastAsia = upper.EastAsia ?? lower.EastAsia, Size = upper.Size ?? lower.Size, Bold = upper.Bold ?? lower.Bold, Italic = upper.Italic ?? lower.Italic,
            Caps = upper.Caps ?? lower.Caps, SmallCaps = upper.SmallCaps ?? lower.SmallCaps, Strike = upper.Strike ?? lower.Strike, DoubleStrike = upper.DoubleStrike ?? lower.DoubleStrike,
            Hidden = upper.Hidden ?? lower.Hidden, Underline = upper.Underline ?? lower.Underline, UnderlineColor = upper.Underline is null ? lower.UnderlineColor : upper.UnderlineColor,
            Color = upper.Color ?? lower.Color, DefaultColor = upper.DefaultColor ?? lower.DefaultColor, Highlight = upper.Highlight ?? lower.Highlight, Shade = upper.Shade ?? lower.Shade, Script = upper.Script ?? lower.Script,
            Position = upper.Position ?? lower.Position, Spacing = upper.Spacing ?? lower.Spacing, Scale = upper.Scale ?? lower.Scale, Kern = upper.Kern ?? lower.Kern,
            Border = upper.Border ?? lower.Border, Emphasis = upper.Emphasis ?? lower.Emphasis, PreferEastAsian = upper.PreferEastAsian ?? lower.PreferEastAsian,
            IsEastAsianLanguage = upper.IsEastAsianLanguage ?? lower.IsEastAsianLanguage,
            // 色だけを変えた文字は、下の継承元のワードアートの塗りを引き継がない
            TextFill = upper.TextFill ?? (upper.Color is null ? lower.TextFill : null), OutlineColor = upper.OutlineColor ?? lower.OutlineColor, OutlineWidth = upper.OutlineWidth ?? lower.OutlineWidth,
        };
    }

    /// <summary>
    /// 種類の違うスタイル（表 → 段落 → 文字）を重ねる。太字・斜体などは、両方に指定があると打ち消し合う（見出しの中の「強調」がふつうの字になる）。
    /// </summary>
    public static RunFormat OverStyle(RunFormat lower, RunFormat upper)
    {
        if (ReferenceEquals(upper, Empty) || ReferenceEquals(lower, Empty)) return Over(lower, upper);
        return Over(lower, upper) with
        {
            Bold = Toggle(lower.Bold, upper.Bold), Italic = Toggle(lower.Italic, upper.Italic), Caps = Toggle(lower.Caps, upper.Caps), SmallCaps = Toggle(lower.SmallCaps, upper.SmallCaps),
            Strike = Toggle(lower.Strike, upper.Strike), Hidden = Toggle(lower.Hidden, upper.Hidden),
        };

        static bool? Toggle(bool? a, bool? b) => a is null ? b : b is null ? a : a.Value ^ b.Value;
    }
}
