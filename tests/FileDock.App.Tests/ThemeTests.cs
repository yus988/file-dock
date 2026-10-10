using System.IO;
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
