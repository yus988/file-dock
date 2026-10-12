using System.IO;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.App.Services;
using FileDock.Core.Settings;

namespace FileDock.App.Tests;

public class ThemeTests
{
    [Theory]
    [InlineData(AppTheme.System, 0, true)]
    [InlineData(AppTheme.System, 1, false)]
    [InlineData(AppTheme.System, null, false)] // 値が無ければライト
    [InlineData(AppTheme.Light, 0, false)]
    [InlineData(AppTheme.Light, null, false)]
    [InlineData(AppTheme.Dark, 1, true)]
    [InlineData(AppTheme.Dark, null, true)]
    public void ResolveIsDark(AppTheme theme, int? appsUseLightTheme, bool expected) =>
        Assert.Equal(expected, ThemeManager.ResolveIsDark(theme, appsUseLightTheme));

    [Theory]
    [InlineData(AppTheme.System, 1)] // AllowDark
    [InlineData(AppTheme.Light, 3)] // ForceLight
    [InlineData(AppTheme.Dark, 2)] // ForceDark
    public void MenuModeFor(AppTheme theme, int expected) =>
        Assert.Equal(expected, (int)ThemeManager.MenuModeFor(theme));

    [Theory]
    [InlineData("ImmersiveColorSet", true)]
    [InlineData("immersivecolorset", false)]
    [InlineData("Policy", false)]
    [InlineData(null, false)]
    public void IsImmersiveColorSetChange(string? area, bool expected) =>
        Assert.Equal(expected, ThemeManager.IsImmersiveColorSetChange(area));

    [Theory]
    [InlineData("light", AppTheme.Light)]
    [InlineData("DARK", AppTheme.Dark)]
    public void StartupOptions_Theme(string value, AppTheme expected)
    {
        var o = StartupOptions.Parse(["--capture", "out.png", "--theme", value]);
        Assert.Empty(o.Errors);
        Assert.Equal(expected, o.Theme);
    }

    [Fact]
    public void StartupOptions_Theme_InvalidAndMissing()
    {
        Assert.NotEmpty(StartupOptions.Parse(["--theme", "system"]).Errors);
        Assert.NotEmpty(StartupOptions.Parse(["--theme"]).Errors);
        Assert.Null(StartupOptions.Parse(["--capture", "out.png"]).Theme);
    }

    /// <summary>Light.xaml と Dark.xaml は同じキーを持つ（片方だけにあるキーは、そのテーマで色が抜ける）。</summary>
    [Fact]
    public void ThemeDictionaries_HaveSameKeys()
    {
        var themes = Path.Combine(RepoRoot(), "src", "FileDock.App", "Themes");
        var light = Keys(Path.Combine(themes, "Light.xaml"));
        var dark = Keys(Path.Combine(themes, "Dark.xaml"));
        Assert.NotEmpty(light);
        Assert.Equal(light, dark);
    }

    /// <summary>ドラッグの行き先・キーボードの位置の枠は、地の色に対して非テキストの AA（3:1）以上（DESIGN 4.12）。</summary>
    [Theory]
    [InlineData("Light.xaml")]
    [InlineData("Dark.xaml")]
    public void Indicators_HaveContrast(string file)
    {
        var colors = Colors(Path.Combine(RepoRoot(), "src", "FileDock.App", "Themes", file));
        var background = colors["ContentBackgroundBrush"];
        foreach (var key in new[] { "DropIndicatorEdgeBrush", "DropHighlightBorderBrush", "FocusBorderBrush" })
            Assert.True(Contrast(Over(colors[key], background), background) >= 3.0, $"{file} {key}");
        // 塗りは地と見分けられる程度（1.4:1 以上）
        Assert.True(Contrast(Over(colors["DropIndicatorFillBrush"], background), background) >= 1.4, $"{file} DropIndicatorFillBrush");
    }

    /// <summary>テキストのプレビューの色付けは、地・Markdown のコードの地に対して AA（4.5:1）以上、選択の地に対して 3:1 以上（DESIGN 4.14）。</summary>
    [Theory]
    [InlineData("Light.xaml")]
    [InlineData("Dark.xaml")]
    public void SyntaxColors_HaveContrast(string file)
    {
        var colors = Colors(Path.Combine(RepoRoot(), "src", "FileDock.App", "Themes", file));
        foreach (var key in new[] { "SyntaxCommentBrush", "SyntaxStringBrush", "SyntaxNumberBrush", "SyntaxKeywordBrush", "SyntaxTypeBrush", "SyntaxKeyBrush", "AccentBrush" })
        {
            Assert.True(Contrast(colors[key], colors["ContentBackgroundBrush"]) >= 4.5, $"{file} {key} / 地");
            Assert.True(Contrast(colors[key], colors["MarkdownCodeBackgroundBrush"]) >= 4.5, $"{file} {key} / コードの地");
            Assert.True(Contrast(colors[key], colors["SelectedBrush"]) >= 3.0, $"{file} {key} / 選択");
        }
    }

    private static Dictionary<string, Color> Colors(string path)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var result = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var e in XDocument.Load(path).Root!.Elements())
        {
            if ((string?)e.Attribute(x + "Key") is { } key && (string?)e.Attribute("Color") is { } color)
                result[key] = (Color)ColorConverter.ConvertFromString(color);
        }
        return result;
    }

    /// <summary>半透明の色を地の上に重ねた色。</summary>
    private static Color Over(Color top, Color bottom)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    /// <summary>WCAG のコントラスト比。</summary>
    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static SortedSet<string> Keys(string path)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return new SortedSet<string>(XDocument.Load(path).Root!.Elements().Select(e => (string?)e.Attribute(x + "Key") ?? string.Empty), StringComparer.Ordinal);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FileDock.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("FileDock.sln が見つかりません。");
    }
}
