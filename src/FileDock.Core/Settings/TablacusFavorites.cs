using System.Xml;
using System.Xml.Linq;
using FileDock.Core.Paths;

namespace FileDock.Core.Settings;

/// <summary>Tablacus Explorer の config\menus.xml の &lt;Favorites&gt; の 1 項目（"開く" 系のみ）。</summary>
public sealed record TablacusFavorite(string Name, string Target);

public enum FavoriteImportSkipReason
{
    /// <summary>"17"（PC）のような番号・"::{GUID}" で表す特殊項目。</summary>
    SpecialItem,

    /// <summary>名前だけの項目で、実パスに解決できなかった。</summary>
    Unresolved,

    /// <summary>フォルダが存在しない。</summary>
    NotFound,

    /// <summary>すでにお気に入りにある（または取り込む項目の中で重複）。</summary>
    Duplicate,
}

public sealed record FavoriteImportSkip(TablacusFavorite Item, FavoriteImportSkipReason Reason, string? ResolvedPath = null);

public sealed record FavoriteImportPlan(IReadOnlyList<FavoriteFolder> ToAdd, IReadOnlyList<FavoriteImportSkip> Skipped)
{
    public int Count(FavoriteImportSkipReason reason) => Skipped.Count(s => s.Reason == reason);
}

/// <summary>Tablacus Explorer のお気に入りの取り込み（DESIGN 4.8）。読み取りと計画だけで、設定の保存は呼び出し側。</summary>
public static class TablacusFavorites
{
    public const string MenusFileName = "menus.xml";

    // 名前だけの項目（Tablacus はシェルの表示名で保存する）→ shell: の正規名
    private static readonly Dictionary<string, string> ShellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["デスクトップ"] = "shell:Desktop",
        ["Desktop"] = "shell:Desktop",
        ["ダウンロード"] = "shell:Downloads",
        ["Downloads"] = "shell:Downloads",
        ["ドキュメント"] = "shell:Personal",
        ["Documents"] = "shell:Personal",
        ["ピクチャ"] = "shell:My Pictures",
        ["Pictures"] = "shell:My Pictures",
        ["ビデオ"] = "shell:My Video",
        ["Videos"] = "shell:My Video",
        ["ミュージック"] = "shell:My Music",
        ["Music"] = "shell:My Music",
        ["ホーム"] = "shell:Profile",
        ["ユーザー"] = "shell:Profile",
    };

    /// <summary>名前だけの項目に対応する shell: 形式（"ダウンロード" → "shell:Downloads"）。無ければ null。</summary>
    public static string? ShellNameFor(string name)
        => ShellNames.TryGetValue(name.Trim(), out var shell) ? shell : null;

    /// <summary>menus.xml の &lt;Favorites&gt; の項目（Type が "Open" で始まるもの）を順に。不正な XML は FormatException。</summary>
    public static IReadOnlyList<TablacusFavorite> Parse(string xml)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"menus.xml を読めません: {ex.Message}", ex);
        }

        var result = new List<TablacusFavorite>();
        var favorites = doc.Root?.Element("Favorites");
        if (favorites is null) return result;
        foreach (var item in favorites.Descendants("Item"))
        {
            var type = (string?)item.Attribute("Type") ?? string.Empty;
            if (!type.StartsWith("Open", StringComparison.OrdinalIgnoreCase)) continue;
            var target = item.Value.Trim();
            if (target.Length == 0) continue;
            result.Add(new TablacusFavorite(CleanName((string?)item.Attribute("Name") ?? string.Empty), target));
        }
        return result;
    }

    public static IReadOnlyList<TablacusFavorite> ParseFile(string path) => Parse(File.ReadAllText(path));

    /// <summary>メニューのアクセスキー（"&amp;F" → "F"、"&amp;&amp;" → "&amp;"）とショートカット表記（"\t$2011"）を除く。</summary>
    public static string CleanName(string name)
    {
        var s = name;
        var tab = s.IndexOf("\\t", StringComparison.Ordinal);
        if (tab >= 0) s = s[..tab];
        tab = s.IndexOf('\t');
        if (tab >= 0) s = s[..tab];
        var sb = new System.Text.StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '&')
            {
                if (i + 1 < s.Length && s[i + 1] == '&')
                {
                    sb.Append('&');
                    i++;
                }
                continue;
            }
            sb.Append(s[i]);
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// 取り込む内容を決める。順序は menus.xml のまま。
    /// resolveName: 名前だけの項目・"shell:…" を実パスへ（解決できなければ null）。directoryExists: フォルダの存在確認。
    /// </summary>
    public static FavoriteImportPlan Plan(
        IEnumerable<TablacusFavorite> items,
        IEnumerable<FavoriteFolder> existing,
        Func<string, string?> resolveName,
        Func<string, bool> directoryExists)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in existing)
        {
            if (TryNormalize(f.Path) is { } p) seen.Add(p);
        }

        var add = new List<FavoriteFolder>();
        var skipped = new List<FavoriteImportSkip>();
        foreach (var item in items)
        {
            var target = item.Target.Trim();
            if (IsSpecialItem(target))
            {
                skipped.Add(new FavoriteImportSkip(item, FavoriteImportSkipReason.SpecialItem));
                continue;
            }

            var path = ResolveTarget(target, resolveName);
            if (path is null)
            {
                skipped.Add(new FavoriteImportSkip(item, FavoriteImportSkipReason.Unresolved));
                continue;
            }
            if (!directoryExists(path))
            {
                skipped.Add(new FavoriteImportSkip(item, FavoriteImportSkipReason.NotFound, path));
                continue;
            }
            if (!seen.Add(path))
            {
                skipped.Add(new FavoriteImportSkip(item, FavoriteImportSkipReason.Duplicate, path));
                continue;
            }
            var name = string.IsNullOrWhiteSpace(item.Name) ? PathUtil.GetDisplayName(path) : item.Name;
            add.Add(new FavoriteFolder(name, path));
        }
        return new FavoriteImportPlan(add, skipped);
    }

    /// <summary>"17" のような番号（CSIDL）と "::{GUID}" の名前空間。</summary>
    private static bool IsSpecialItem(string target)
        => target.All(char.IsAsciiDigit) || target.StartsWith("::", StringComparison.Ordinal);

    private static string? ResolveTarget(string target, Func<string, string?> resolveName)
    {
        var expanded = Environment.ExpandEnvironmentVariables(target).Trim().Trim('"');
        if (expanded.Length == 0) return null;

        string? path;
        if (expanded.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || IsFullyQualified(expanded))
        {
            path = PathInput.Normalize(expanded);
        }
        else
        {
            // 名前だけ（"ダウンロード" "Dropbox"）・shell: 形式
            path = resolveName(expanded);
            if (path is null && !expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && ShellNameFor(expanded) is { } shell)
                path = resolveName(shell);
        }
        return path is null ? null : TryNormalize(path);
    }

    private static bool IsFullyQualified(string s)
    {
        try
        {
            // "C:" 単独もドライブのルートとして扱う
            if (s.Length == 2 && char.IsAsciiLetter(s[0]) && s[1] == ':') return true;
            return Path.IsPathFullyQualified(s);
        }
        catch
        {
            return false;
        }
    }

    private static string? TryNormalize(string path)
    {
        try
        {
            if (path.Length == 2 && path[1] == ':') path += "\\";
            return PathUtil.NormalizeFullPath(path);
        }
        catch
        {
            return null;
        }
    }
}
