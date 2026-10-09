using FileDock.Core.Paths;

namespace FileDock.Core.Tests;

public class PathInputNormalizeTests
{
    private static string Home => PathUtil.NormalizeFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    [Theory]
    [InlineData("\"C:\\foo\\bar\"", @"C:\foo\bar")]
    [InlineData("'C:\\foo\\bar'", @"C:\foo\bar")]
    [InlineData("\u201CC:\\foo\\bar\u201D", @"C:\foo\bar")]
    [InlineData("「C:\\foo\\bar」", @"C:\foo\bar")]
    [InlineData("  \r\n C:\\foo\\bar \r\n", @"C:\foo\bar")]
    [InlineData("\r\n\r\nC:\\first\r\nC:\\second\r\n", @"C:\first")]
    [InlineData("C:/a/b/", @"C:\a\b")]
    [InlineData(@"C:\a\b\", @"C:\a\b")]
    [InlineData(@"C:\\a\\b", @"C:\a\b")]
    [InlineData("file:///C:/a%20b/c.txt", @"C:\a b\c.txt")]
    [InlineData("file:///C:/%E6%97%A5%E6%9C%AC/x", @"C:\日本\x")]
    [InlineData("file://server/share/x", @"\\server\share\x")]
    [InlineData(@"\\?\C:\x", @"C:\x")]
    [InlineData(@"\\?\UNC\server\share", @"\\server\share")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData("C:", @"C:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"c:\Foo", @"C:\Foo")]
    [InlineData(@"D:\プロジェクト\資料 (最新)", @"D:\プロジェクト\資料 (最新)")]
    [InlineData("\"C:\\日本語 フォルダ\\ファイル.txt\"", @"C:\日本語 フォルダ\ファイル.txt")]
    public void Normalizes(string raw, string expected)
        => Assert.Equal(expected, PathInput.Normalize(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("foo\\bar")]
    [InlineData("..\\x")]
    [InlineData("C:foo")]
    [InlineData(@"\foo")]
    [InlineData(@"\\server")]
    [InlineData(@"C:\a|b")]
    public void ReturnsNullForUninterpretable(string? raw)
        => Assert.Null(PathInput.Normalize(raw));

    [Fact]
    public void ExpandsEnvironmentVariables()
        => Assert.Equal(Path.Combine(Home, "x"), PathInput.Normalize(@"%USERPROFILE%\x"));

    [Fact]
    public void ExpandsTilde()
    {
        Assert.Equal(Path.Combine(Home, "x"), PathInput.Normalize(@"~\x"));
        Assert.Equal(Home, PathInput.Normalize("~"));
    }

    [Fact]
    public void ShellPathWithoutResolverIsNull()
        => Assert.Null(PathInput.Normalize("shell:Downloads"));

    [Fact]
    public void ShellPathUsesResolver()
    {
        string? seen = null;
        var result = PathInput.Normalize("shell:Downloads", s =>
        {
            seen = s;
            return @"C:\Users\me\Downloads\";
        });
        Assert.Equal("shell:Downloads", seen);
        Assert.Equal(@"C:\Users\me\Downloads", result);
    }

    [Fact]
    public void ShellPathResolverFailureIsNull()
        => Assert.Null(PathInput.Normalize("shell:Nope", _ => null));
}

public class PathInputTryParseTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Folder()
    {
        var dir = _temp.Dir("sub");
        Assert.True(PathInput.TryParse("\"" + dir + "\\\"", out var target));
        Assert.Equal(dir, target.FolderPath);
        Assert.Null(target.ItemToSelect);
    }

    [Fact]
    public void FileSelectsItemInParent()
    {
        var file = _temp.File(@"sub\a.txt");
        Assert.True(PathInput.TryParse(file.Replace('\\', '/'), out var target));
        Assert.Equal(_temp.Combine("sub"), target.FolderPath);
        Assert.Equal(file, target.ItemToSelect);
    }

    [Fact]
    public void MissingChildFallsBackToNearestAncestor()
    {
        var dir = _temp.Dir("sub");
        Assert.True(PathInput.TryParse(Path.Combine(dir, "missing", "deeper", "x.txt"), out var target));
        Assert.Equal(dir, target.FolderPath);
        Assert.Null(target.ItemToSelect);
    }

    [Fact]
    public void MissingDriveFails()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var free = Enumerable.Range('B', 'Z' - 'B' + 1).Select(c => (char)c).FirstOrDefault(c => !used.Contains(c));
        Assert.NotEqual('\0', free);
        Assert.False(PathInput.TryParse(free + @":\nothing\here", out var target));
        Assert.Null(target);
    }

    [Fact]
    public void UninterpretableFails()
        => Assert.False(PathInput.TryParse("relative\\path", out _));
}

public class PathFormatterTests
{
    private static readonly string[] Paths = [@"C:\foo\bar.txt", @"C:\日本\フォルダ"];

    [Theory]
    [InlineData(PathCopyFormat.Plain, "C:\\foo\\bar.txt\r\nC:\\日本\\フォルダ")]
    [InlineData(PathCopyFormat.Quoted, "\"C:\\foo\\bar.txt\"\r\n\"C:\\日本\\フォルダ\"")]
    [InlineData(PathCopyFormat.ForwardSlash, "C:/foo/bar.txt\r\nC:/日本/フォルダ")]
    [InlineData(PathCopyFormat.NameOnly, "bar.txt\r\nフォルダ")]
    public void FormatsMultiple(PathCopyFormat format, string expected)
        => Assert.Equal(expected, PathFormatter.Format(Paths, format));

    [Fact]
    public void SingleHasNoTrailingNewline()
        => Assert.Equal(@"C:\foo\bar.txt", PathFormatter.Format([@"C:\foo\bar.txt"], PathCopyFormat.Plain));

    [Fact]
    public void NameOnlyOfRoot()
    {
        Assert.Equal("C:", PathFormatter.Format([@"C:\"], PathCopyFormat.NameOnly));
        Assert.Equal("share", PathFormatter.Format([@"\\server\share"], PathCopyFormat.NameOnly));
    }

    [Fact]
    public void Empty() => Assert.Equal("", PathFormatter.Format([], PathCopyFormat.Plain));
}

public class PathUtilTests
{
    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\foo\", @"C:\foo")]
    [InlineData(@"C:\foo\.\bar\..", @"C:\foo")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData(@"\\server\share", @"\\server\share")]
    [InlineData(@"\\server\share\dir\", @"\\server\share\dir")]
    public void NormalizeFullPath(string input, string expected)
        => Assert.Equal(expected, PathUtil.NormalizeFullPath(input));

    [Fact]
    public void PathEqualsIgnoresCaseAndTrailingSeparator()
    {
        Assert.True(PathUtil.PathEquals(@"C:\Foo\", @"c:\foo"));
        Assert.False(PathUtil.PathEquals(@"C:\foo", @"C:\foo2"));
    }

    [Theory]
    [InlineData(@"C:\foo", @"C:\foo", true)]
    [InlineData(@"C:\foo", @"C:\FOO\bar", true)]
    [InlineData(@"C:\foo\", @"C:\foo\bar\baz", true)]
    [InlineData(@"C:\foo", @"C:\foobar", false)]
    [InlineData(@"C:\foo", @"C:\fo", false)]
    [InlineData(@"C:\", @"C:\anything", true)]
    [InlineData(@"\\server\share", @"\\server\share\x", true)]
    [InlineData(@"\\server\share", @"\\server\share2", false)]
    public void IsSameOrDescendant(string parent, string child, bool expected)
        => Assert.Equal(expected, PathUtil.IsSameOrDescendant(parent, child));

    [Theory]
    [InlineData(@"C:\", "C:")]
    [InlineData(@"c:\", "c:")]
    [InlineData(@"C:\foo\bar\", "bar")]
    [InlineData(@"\\server\share", "share")]
    [InlineData(@"\\server\share\dir", "dir")]
    [InlineData(@"C:\日本語", "日本語")]
    public void GetDisplayName(string path, string expected)
        => Assert.Equal(expected, PathUtil.GetDisplayName(path));

    [Fact]
    public void AncestryLocal()
        => Assert.Equal([@"C:\", @"C:\a", @"C:\a\b"], PathUtil.GetAncestry(@"C:\a\b\"));

    [Fact]
    public void AncestryRoot()
        => Assert.Equal([@"C:\"], PathUtil.GetAncestry(@"C:\"));

    [Fact]
    public void AncestryUnc()
        => Assert.Equal([@"\\server\share", @"\\server\share\a", @"\\server\share\a\b"], PathUtil.GetAncestry(@"\\server\share\a\b"));
}
