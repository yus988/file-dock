using System.Text.Json;

namespace FileDock.Core.Updates;

/// <summary>GitHub Releases のインストーラーの asset（DESIGN 8.1）。</summary>
/// <param name="Sha256">asset の digest（"sha256:…"）の hash の部分（小文字の 16 進）。GitHub が出していなければ null。</param>
public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size, string? Sha256);

/// <summary>GitHub の releases/latest の応答から、更新に使う所だけを読んだもの。</summary>
public sealed record ReleaseInfo(
    string TagName,
    Version? Version,
    string? Name,
    string Body,
    string? HtmlUrl,
    bool IsPrerelease,
    bool IsDraft,
    ReleaseAsset? Setup)
{
    /// <summary>インストーラーの asset の名前（tools\build-setup.ps1 が作り、release.yml が付ける）。</summary>
    public const string SetupAssetName = "FileDock-Setup.exe";

    /// <summary>応答の JSON を読む。リリースの形でなければ null。</summary>
    public static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var tag = String(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tag)) return null;

            ReleaseAsset? setup = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    if (a.ValueKind != JsonValueKind.Object) continue;
                    if (!string.Equals(String(a, "name"), SetupAssetName, StringComparison.OrdinalIgnoreCase)) continue;
                    var url = String(a, "browser_download_url");
                    // 落として実行する物なので、GitHub の Release の https の URL だけを受け付ける
                    if (!IsGitHubDownloadUrl(url)) continue;
                    var size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : 0;
                    setup = new ReleaseAsset(SetupAssetName, url, size, ParseSha256(String(a, "digest")));
                    break;
                }
            }

            return new ReleaseInfo(
                tag,
                ReleaseVersion.TryParse(tag),
                String(root, "name"),
                String(root, "body") ?? string.Empty,
                String(root, "html_url"),
                Bool(root, "prerelease"),
                Bool(root, "draft"),
                setup);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"sha256:ABC…" の hash の部分（64 桁の 16 進、小文字）。ほかの形式・別のアルゴリズムは null。</summary>
    /// <summary>https://github.com/…/releases/download/… の URL か（ほかのホスト・http は受け付けない）。</summary>
    public static bool IsGitHubDownloadUrl(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal);

    public static string? ParseSha256(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[prefix.Length..].Trim();
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex.ToLowerInvariant() : null;
    }

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>更新の確認の結果の種類。</summary>
public enum UpdateStatus
{
    /// <summary>新しい版があり、インストーラーを落とせる。</summary>
    Available,

    /// <summary>入っている版が最新（か、開発版でリリースより新しい）。</summary>
    UpToDate,

    /// <summary>入っている版が分からない（比べられない）。インストーラーがあれば更新は選べる。</summary>
    UnknownInstalled,

    /// <summary>リリースが使えない（タグが版の形でない・インストーラーが付いていない・プレリリース・draft）。</summary>
    NoUsableRelease,
}

/// <summary>入っている版とリリースを比べて、知らせるかを決める（DESIGN 8.1）。</summary>
public static class UpdateDecision
{
    public static UpdateStatus Evaluate(BuildInfo installed, ReleaseInfo release)
    {
        if (release.IsDraft || release.IsPrerelease || release.Version is null || release.Setup is null) return UpdateStatus.NoUsableRelease;
        if (installed.Number is not { } current) return UpdateStatus.UnknownInstalled;
        if (installed.IsDevBuild)
        {
            // ローカルのビルドは、リリースの日付の方が新しいときだけ知らせる（同じ日のビルドは、リリースと同じかより新しいコードの見込み）
            return ReleaseVersion.DatePart(release.Version) > ReleaseVersion.DatePart(current)
                ? UpdateStatus.Available
                : UpdateStatus.UpToDate;
        }
        return release.Version > current ? UpdateStatus.Available : UpdateStatus.UpToDate;
    }

    /// <summary>起動時の確認でタイトルバーに知らせるか（版が分からないときは知らせない。手動の確認では更新を選べる）。</summary>
    public static bool ShouldNotify(UpdateStatus status) => status == UpdateStatus.Available;
}
