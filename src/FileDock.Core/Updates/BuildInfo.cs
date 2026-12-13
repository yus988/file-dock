using System.Globalization;
using System.Text.Json;

namespace FileDock.Core.Updates;

/// <summary>
/// 入っている FileDock の版（DESIGN 8.1）。ビルドが exe と同じフォルダーに書く version.txt（表示用の文字列）と
/// source.json（比べるための版の数字・開発版かどうか・commit）から読む。
/// </summary>
/// <param name="Display">表示用の版（version.txt の中身。無ければ null）。</param>
/// <param name="Number">比べるための版（2026.12.13 / 2026.12.13.2）。分からなければ null。</param>
/// <param name="IsDevBuild">ローカルのビルド（tools\install.ps1・-Version なしの build-setup.ps1）。タグの版のビルドなら false。</param>
/// <param name="Commit">ビルドした commit（完全な hash。分からなければ null）。</param>
public sealed record BuildInfo(string? Display, Version? Number, bool IsDevBuild, string? Commit)
{
    public const string VersionFileName = "version.txt";
    public const string SourceFileName = "source.json";

    /// <summary>版が分からない（ビルドの出力をそのまま動かしているなど）。</summary>
    public static BuildInfo Unknown { get; } = new(null, null, IsDevBuild: true, null);

    public bool IsKnown => Number is not null;

    /// <summary>exe のフォルダーから読む。読めなければ Unknown。</summary>
    public static BuildInfo Load(string directory)
    {
        string? Read(string name)
        {
            try
            {
                var path = Path.Combine(directory, name);
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return Parse(Read(VersionFileName), Read(SourceFileName));
    }

    /// <summary>
    /// version.txt と source.json の中身から作る。source.json の version / dev を優先し、無ければ version.txt から読む
    /// （source.json より前の版: タグの版なら "2026.12.13"、ローカルのビルドなら "2026.12.13 (abc1234+)"）。
    /// </summary>
    public static BuildInfo Parse(string? versionText, string? sourceJson)
    {
        var display = string.IsNullOrWhiteSpace(versionText) ? null : versionText.Trim();
        Version? number = null;
        bool? dev = null;
        string? commit = null;

        if (!string.IsNullOrWhiteSpace(sourceJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(sourceJson);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String) number = ReleaseVersion.TryParse(v.GetString());
                    if (root.TryGetProperty("dev", out var d) && d.ValueKind is JsonValueKind.True or JsonValueKind.False) dev = d.GetBoolean();
                    if (root.TryGetProperty("commit", out var c) && c.ValueKind == JsonValueKind.String) commit = c.GetString();
                }
            }
            catch (JsonException)
            {
                // 壊れた source.json は無いものとして version.txt から読む
            }
        }

        if (number is null && display is not null)
        {
            // "2026.12.13" はタグの版、"2026.12.13 (abc1234+)" はローカルのビルド
            var space = display.IndexOf(' ');
            number = ReleaseVersion.TryParse(space < 0 ? display : display[..space]);
            dev ??= space >= 0;
        }

        if (number is null) return display is null ? Unknown : Unknown with { Display = display };
        return new BuildInfo(display ?? ReleaseVersion.Format(number), number, dev ?? true, commit);
    }
}

/// <summary>版の数字（タグ vYYYY.M.D、同じ日の 2 つ目以降は vYYYY.M.D.N。DESIGN 8.1）。</summary>
public static class ReleaseVersion
{
    /// <summary>"v2026.12.13" / "2026.12.13" / "2026.12.13.2" を読む。読めなければ null。</summary>
    public static Version? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var parts = s.Split('.');
        if (parts.Length is < 3 or > 4) return null;
        var n = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !parts[i].All(char.IsAsciiDigit)
                || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i]) || n[i] > 65534)
                return null;
        }
        if (n[1] is < 1 or > 12 || n[2] is < 1 or > 31) return null;
        return parts.Length == 3 ? new Version(n[0], n[1], n[2]) : new Version(n[0], n[1], n[2], n[3]);
    }

    /// <summary>表示用（"2026.12.13" / "2026.12.13.2"）。</summary>
    public static string Format(Version v) => v.Revision > 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{v.Build}";

    /// <summary>日付の部分（同じ日の何番目かを除く）。</summary>
    public static Version DatePart(Version v) => new(v.Major, v.Minor, v.Build);
}
