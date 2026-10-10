using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FileDock.Core.Text;

namespace FileDock.App.Views;

/// <summary>
/// 詳細表示のサイズのセル（DESIGN 4.3）。列の幅に収まる最も長い表記を右寄せで描く:
/// エクスプローラーと同じ KB 表記（"12,345 KB"）→ 短い表記（"12.1 MB"）→ どちらも収まらなければ「…」。数字を途中で切らない。
/// 行は仮想化で使い回すので、文字の幅は表記・書体・大きさ・DPI ごとに覚えておく。
/// </summary>
public sealed class SizeCell : FrameworkElement
{
    private const string Ellipsis = "…";
    private const int WidthCacheLimit = 4096;

    private static readonly Dictionary<(string Text, Typeface Typeface, double Size, double PixelsPerDip), double> WidthCache = new();

    public static readonly DependencyProperty BytesProperty = DependencyProperty.Register(
        nameof(Bytes), typeof(long?), typeof(SizeCell),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(SizeCell), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
        typeof(SizeCell), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(
        typeof(SizeCell), new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>バイト数。null なら空欄（フォルダ・見つからない項目）。</summary>
    public long? Bytes
    {
        get => (long?)GetValue(BytesProperty);
        set => SetValue(BytesProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    /// <summary>幅 available に収まる表記（KB → 短い表記 → 「…」）。空欄なら空文字列。</summary>
    internal static string Choose(long? bytes, double available, Func<string, double> measure)
    {
        if (bytes is not { } b) return string.Empty;
        var full = SizeFormatter.FormatKilobytes(b);
        if (measure(full) <= available) return full;
        var shortText = SizeFormatter.FormatShort(b);
        if (measure(shortText) <= available) return shortText;
        return Ellipsis;
    }

    private Typeface CurrentTypeface => new(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private FormattedText Format(string text, double pixelsPerDip) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CurrentTypeface, FontSize, Foreground,
            null, TextOptions.GetTextFormattingMode(this), pixelsPerDip);

    private double MeasureText(string text, double pixelsPerDip)
    {
        var key = (text, CurrentTypeface, FontSize, pixelsPerDip);
        if (WidthCache.TryGetValue(key, out var width)) return width;
        if (WidthCache.Count >= WidthCacheLimit) WidthCache.Clear();
        width = Format(text, pixelsPerDip).WidthIncludingTrailingWhitespace;
        WidthCache[key] = width;
        return width;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var height = Math.Ceiling(FontSize * FontFamily.LineSpacing);
        // 列の自動調整（区切りのダブルクリック）では KB 表記が収まる幅になる
        var width = Bytes is { } b ? MeasureText(SizeFormatter.FormatKilobytes(b), pixelsPerDip) : 0;
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = Choose(Bytes, ActualWidth, t => MeasureText(t, pixelsPerDip));
        if (text.Length == 0) return;
        var ft = Format(text, pixelsPerDip);
        var x = Math.Max(0, ActualWidth - ft.WidthIncludingTrailingWhitespace);
        dc.DrawText(ft, new Point(x, Math.Max(0, (ActualHeight - ft.Height) / 2)));
    }
}
