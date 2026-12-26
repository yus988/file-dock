using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FileDock.Documents.Sheets;

namespace FileDock.App.Views.Sheets;

/// <summary>セルの書体。PC に無い書体は Yu Gothic UI にする。どのスレッドから呼んでもよい。</summary>
internal static class SheetFonts
{
    private const string Fallback = "Yu Gothic UI";

    // 書体名（各言語の名前）→ WPF での名前。ファイルに書かれた名前は、ここにあるものだけを使う
    // （FontFamily は URI も受け付けるので、外部のファイルの文字列をそのまま渡さない）
    private static readonly Lazy<Dictionary<string, string>> Installed = new(() =>
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in Fonts.SystemFontFamilies)
        {
            names.TryAdd(family.Source, family.Source);
            foreach (var name in family.FamilyNames.Values) names.TryAdd(name, family.Source);
        }
        return names;
    });

    private static readonly ConcurrentDictionary<(string, bool, bool), Typeface> Typefaces = new();

    public static Typeface TypefaceOf(SheetFont font) => Typefaces.GetOrAdd((font.Name, font.Bold, font.Italic), static key =>
    {
        var family = Installed.Value.TryGetValue(key.Item1, out var name) ? name + ", " + Fallback : Fallback;
        return new Typeface(new FontFamily(family), key.Item3 ? FontStyles.Italic : FontStyles.Normal, key.Item2 ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
    });

    /// <summary>ポイント → DIP。</summary>
    public static double Dip(double points) => points * 96 / 72;

    public static double LineHeight(SheetFont font) => TypefaceOf(font).FontFamily.LineSpacing * Dip(font.Size);

    public static FormattedText Text(string text, SheetFont font, double zoom, Brush brush, double pixelsPerDip)
    {
        var result = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TypefaceOf(font), Dip(font.Size) * zoom, brush, pixelsPerDip);
        if (font.Underline || font.Strike) result.SetTextDecorations(Decorations(font));
        return result;
    }

    public static TextDecorationCollection Decorations(SheetFont font) =>
        font is { Underline: true, Strike: true } ? [.. TextDecorations.Underline, .. TextDecorations.Strikethrough]
        : font.Underline ? TextDecorations.Underline
        : font.Strike ? TextDecorations.Strikethrough : [];

    /// <summary>
    /// 標準の書体の数字の幅（ピクセル）。Excel の列の幅の単位。Excel は画面用に整えた（GDI の）幅を使うので、同じ整え方で測る。
    /// </summary>
    public static double DigitWidth(SheetFont font)
    {
        var width = 0.0;
        for (var c = '0'; c <= '9'; c++)
        {
            var text = new FormattedText(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TypefaceOf(font), Math.Round(Dip(font.Size)), Brushes.Black, null, TextFormattingMode.Display, 1);
            width = Math.Max(width, text.WidthIncludingTrailingWhitespace);
        }
        return Math.Max(1, Math.Round(width));
    }
}
