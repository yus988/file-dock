using System.Security.Cryptography;
using FileDock.Core.Updates;

namespace FileDock.Core.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("v2026.12.13", 2026, 12, 13, -1)]
    [InlineData("2026.12.3", 2026, 12, 3, -1)]
    [InlineData("v2026.12.13.2", 2026, 12, 13, 2)]
    [InlineData(" V2026.1.5 ", 2026, 1, 5, -1)]
    public void Parses(string text, int y, int m, int d, int n)
    {
        var v = ReleaseVersion.TryParse(text);
        Assert.NotNull(v);
        Assert.Equal((y, m, d, n), (v!.Major, v.Minor, v.Build, v.Revision));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1.2")]
    [InlineData("v2026.13.1")]
    [InlineData("v2026.12.0")]
    [InlineData("2026.12.13-beta")]
    [InlineData("2026.12.13.2.1")]
    [InlineData("latest")]
    public void RejectsOtherForms(string? text) => Assert.Null(ReleaseVersion.TryParse(text));

    [Fact]
    public void SecondReleaseOfTheDayIsNewer()
    {
        Assert.True(ReleaseVersion.TryParse("v2026.12.13.2") > ReleaseVersion.TryParse("v2026.12.13"));
        Assert.True(ReleaseVersion.TryParse("v2026.12.14") > ReleaseVersion.TryParse("v2026.12.13.5"));
        Assert.Equal(ReleaseVersion.TryParse("2026.12.03"), ReleaseVersion.TryParse("v2026.12.3"));
    }

    [Fact]
    public void Formats()
    {
        Assert.Equal("2026.12.13", ReleaseVersion.Format(new Version(2026, 12, 13)));
        Assert.Equal("2026.12.13.2", ReleaseVersion.Format(new Version(2026, 12, 13, 2)));
    }
}

public class BuildInfoTests
{
    [Fact]
    public void ReadsSourceJson()
    {
        var info = BuildInfo.Parse("2026.12.13 (fd9c4a8+)",
            """{"version":"2026.12.13","dev":true,"commit":"fd9c4a87c9692b7e6311fd79307f2ab1a8d48980","branch":"master","dirty":true,"built":"2026-12-13T16:07:54+09:00"}""");
        Assert.Equal("2026.12.13 (fd9c4a8+)", info.Display);
        Assert.Equal(new Version(2026, 12, 13), info.Number);
        Assert.True(info.IsDevBuild);
        Assert.Equal("fd9c4a87c9692b7e6311fd79307f2ab1a8d48980", info.Commit);
    }

    [Fact]
    public void ReleaseBuildFromSourceJson()
    {
        var info = BuildInfo.Parse("2026.12.13.2", """{"version":"2026.12.13.2","dev":false}""");
        Assert.False(info.IsDevBuild);
        Assert.Equal(new Version(2026, 12, 13, 2), info.Number);
    }

    [Theory]
    [InlineData("2026.12.13 (abc1234+)", true)] // source.json より前のローカルのビルド
    [InlineData("2026.12.13", false)] // タグの版
    public void FallsBackToVersionText(string text, bool dev)
    {
        var info = BuildInfo.Parse(text, null);
        Assert.Equal(new Version(2026, 12, 13), info.Number);
        Assert.Equal(dev, info.IsDevBuild);
        Assert.Equal(text, info.Display);
    }

    [Fact]
    public void BrokenSourceJsonFallsBackToVersionText()
    {
        var info = BuildInfo.Parse("2026.12.13", "{ broken");
        Assert.Equal(new Version(2026, 12, 13), info.Number);
        Assert.False(info.IsDevBuild);
    }

    [Fact]
    public void UnknownWithoutFiles()
    {
        Assert.False(BuildInfo.Parse(null, null).IsKnown);
        var odd = BuildInfo.Parse("不明な版", null);
        Assert.False(odd.IsKnown);
        Assert.Equal("不明な版", odd.Display);
    }

    [Fact]
    public void LoadsFromDirectory()
    {
        using var dir = new TempDir();
        Assert.False(BuildInfo.Load(dir.Path).IsKnown);
        dir.File(BuildInfo.VersionFileName, "2026.12.20");
        dir.File(BuildInfo.SourceFileName, """{"version":"2026.12.20","dev":false}""");
        var info = BuildInfo.Load(dir.Path);
        Assert.Equal(new Version(2026, 12, 20), info.Number);
        Assert.False(info.IsDevBuild);
    }
}

public class ReleaseInfoTests
{
    private const string Digest = "sha256:0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef";

    private static string Json(string tag = "v2026.12.20", bool prerelease = false, bool draft = false, string assets = "") => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "FileDock {{tag}}",
          "body": "## 変更点\r\n- 直した",
          "html_url": "https://github.com/yus988/file-dock/releases/tag/{{tag}}",
          "prerelease": {{(prerelease ? "true" : "false")}},
          "draft": {{(draft ? "true" : "false")}},
          "assets": [{{assets}}]
        }
        """;

    private const string SetupAsset = $$"""
        {"name":"FileDock-Setup.exe","size":125829120,"digest":"{{Digest}}",
         "browser_download_url":"https://github.com/yus988/file-dock/releases/download/v2026.12.20/FileDock-Setup.exe"}
        """;

    [Fact]
    public void ParsesRelease()
    {
        var r = ReleaseInfo.Parse(Json(assets: """{"name":"other.zip","size":1,"browser_download_url":"https://example.com/o"},""" + SetupAsset));
        Assert.NotNull(r);
        Assert.Equal("v2026.12.20", r!.TagName);
        Assert.Equal(new Version(2026, 12, 20), r.Version);
        Assert.Equal("## 変更点\r\n- 直した", r.Body);
        Assert.False(r.IsPrerelease);
        Assert.NotNull(r.Setup);
        Assert.Equal(125829120, r.Setup!.Size);
        Assert.Equal(Digest["sha256:".Length..].ToLowerInvariant(), r.Setup.Sha256);
        Assert.EndsWith("/FileDock-Setup.exe", r.Setup.DownloadUrl);
    }

    [Fact]
    public void MissingAssetAndDigest()
    {
        Assert.Null(ReleaseInfo.Parse(Json())!.Setup);
        var noDigest = ReleaseInfo.Parse(Json(assets: """{"name":"FileDock-Setup.exe","size":10,"browser_download_url":"https://github.com/yus988/file-dock/releases/download/v1/FileDock-Setup.exe"}"""));
        Assert.Null(noDigest!.Setup!.Sha256);
    }

    [Theory]
    [InlineData("https://github.com/yus988/file-dock/releases/download/v2026.12.20/FileDock-Setup.exe", true)]
    [InlineData("http://github.com/yus988/file-dock/releases/download/v2026.12.20/FileDock-Setup.exe", false)]
    [InlineData("https://example.com/yus988/file-dock/releases/download/v1/FileDock-Setup.exe", false)]
    [InlineData("https://github.com.example.com/releases/download/v1/FileDock-Setup.exe", false)]
    [InlineData("https://github.com/yus988/file-dock/archive/main.zip", false)]
    [InlineData("", false)]
    public void AcceptsOnlyGitHubReleaseDownloads(string url, bool expected)
    {
        Assert.Equal(expected, ReleaseInfo.IsGitHubDownloadUrl(url));
        var r = ReleaseInfo.Parse(Json(assets: $$"""{"name":"FileDock-Setup.exe","size":10,"browser_download_url":"{{url}}"}"""));
        Assert.Equal(expected, r!.Setup is not null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"message\":\"Not Found\"}")]
    [InlineData("not json")]
    public void RejectsNonRelease(string json) => Assert.Null(ReleaseInfo.Parse(json));

    [Theory]
    [InlineData("sha512:abcd", null)]
    [InlineData("sha256:short", null)]
    [InlineData(null, null)]
    public void ParsesOnlySha256(string? digest, string? expected) => Assert.Equal(expected, ReleaseInfo.ParseSha256(digest));

    private static BuildInfo Installed(string version, bool dev) => new(version, ReleaseVersion.TryParse(version), dev, null);

    [Theory]
    [InlineData("2026.12.13", false, "v2026.12.20", UpdateStatus.Available)]
    [InlineData("2026.12.20", false, "v2026.12.20", UpdateStatus.UpToDate)]
    [InlineData("2026.12.20", false, "v2026.12.20.2", UpdateStatus.Available)]
    [InlineData("2026.12.21", false, "v2026.12.20", UpdateStatus.UpToDate)]
    // 開発版は日付で比べ、リリースの日付の方が新しいときだけ知らせる（同じ日・新しい日は知らせない）
    [InlineData("2026.12.21", true, "v2026.12.20.3", UpdateStatus.UpToDate)]
    [InlineData("2026.12.20", true, "v2026.12.20", UpdateStatus.UpToDate)]
    [InlineData("2026.12.20", true, "v2026.12.20.2", UpdateStatus.UpToDate)]
    [InlineData("2026.12.13", true, "v2026.12.20", UpdateStatus.Available)]
    public void Decides(string installed, bool dev, string tag, UpdateStatus expected)
    {
        var release = ReleaseInfo.Parse(Json(tag, assets: SetupAsset))!;
        Assert.Equal(expected, UpdateDecision.Evaluate(Installed(installed, dev), release));
    }

    [Fact]
    public void IgnoresUnusableReleases()
    {
        var installed = Installed("2026.12.13", false);
        Assert.Equal(UpdateStatus.NoUsableRelease, UpdateDecision.Evaluate(installed, ReleaseInfo.Parse(Json(prerelease: true, assets: SetupAsset))!));
        Assert.Equal(UpdateStatus.NoUsableRelease, UpdateDecision.Evaluate(installed, ReleaseInfo.Parse(Json(draft: true, assets: SetupAsset))!));
        Assert.Equal(UpdateStatus.NoUsableRelease, UpdateDecision.Evaluate(installed, ReleaseInfo.Parse(Json())!));
        Assert.Equal(UpdateStatus.NoUsableRelease, UpdateDecision.Evaluate(installed, ReleaseInfo.Parse(Json("nightly", assets: SetupAsset))!));
    }

    [Fact]
    public void UnknownInstalledIsNotNotified()
    {
        var status = UpdateDecision.Evaluate(BuildInfo.Unknown, ReleaseInfo.Parse(Json(assets: SetupAsset))!);
        Assert.Equal(UpdateStatus.UnknownInstalled, status);
        Assert.False(UpdateDecision.ShouldNotify(status));
        Assert.True(UpdateDecision.ShouldNotify(UpdateStatus.Available));
    }
}

public class SetupDownloadVerifierTests
{
    [Fact]
    public void ChecksSizeAndHash()
    {
        using var dir = new TempDir();
        var path = dir.File("FileDock-Setup.exe", "installer-bytes");
        var bytes = File.ReadAllBytes(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        Assert.Null(SetupDownloadVerifier.Verify(path, new ReleaseAsset("FileDock-Setup.exe", "u", bytes.Length, hash)));
        Assert.Null(SetupDownloadVerifier.Verify(path, new ReleaseAsset("FileDock-Setup.exe", "u", bytes.Length, null)));
        Assert.NotNull(SetupDownloadVerifier.Verify(path, new ReleaseAsset("FileDock-Setup.exe", "u", bytes.Length + 1, hash)));
        Assert.NotNull(SetupDownloadVerifier.Verify(path, new ReleaseAsset("FileDock-Setup.exe", "u", bytes.Length, new string('0', 64))));
        Assert.NotNull(SetupDownloadVerifier.Verify(dir.Combine("none.exe"), new ReleaseAsset("FileDock-Setup.exe", "u", 1, null)));
    }
}
