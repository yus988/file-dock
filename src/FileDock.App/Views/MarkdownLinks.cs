using System.IO;

namespace FileDock.App.Views;

/// <summary>Markdown のリンク・画像の行き先の種類（DESIGN 4.14）。</summary>
internal enum MarkdownLinkKind
{
    /// <summary>何もしない（ページ内の #見出し、知らない方式、見つからないローカルのパス）。</summary>
    None,
    /// <summary>http・https・mailto（既定のブラウザー・メールで開く）。</summary>
    External,
    /// <summary>Markdown のファイルからの相対パス（か C:\ からのパス）で、ファイルがある。</summary>
    LocalFile,
    /// <summary>相対パスで、フォルダがある。</summary>
    LocalFolder,
}

/// <summary>Markdown のリンク・画像の URL を、開き方と開く先に分ける。</summary>
internal static class MarkdownLinks
{
    public static (MarkdownLinkKind Kind, string Target) Resolve(string? url, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(url)) return (MarkdownLinkKind.None, string.Empty);
        url = url.Trim();
        if (url.StartsWith('#')) return (MarkdownLinkKind.None, string.Empty);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !IsDriveLetterPath(url))
        {
            return uri.Scheme is "http" or "https" or "mailto" ? (MarkdownLinkKind.External, uri.AbsoluteUri) : (MarkdownLinkKind.None, string.Empty);
        }
        // 相対パス: #見出し・?クエリを外し、%20 などを戻す
        var path = url;
        var cut = path.IndexOfAny(['#', '?']);
        if (cut >= 0) path = path[..cut];
        if (path.Length == 0) return (MarkdownLinkKind.None, string.Empty);
        try
        {
            path = Uri.UnescapeDataString(path).Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(baseDirectory, path));
            if (File.Exists(full)) return (MarkdownLinkKind.LocalFile, full);
            if (Directory.Exists(full)) return (MarkdownLinkKind.LocalFolder, full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException)
        {
            // パスとして読めない
        }
        return (MarkdownLinkKind.None, string.Empty);
    }

    // "C:\a.png" "C:/a.png" は Uri では file: になるが、ローカルのパスとして扱う（相対パスと同じ道で調べる）
    private static bool IsDriveLetterPath(string url) => url.Length >= 2 && char.IsAsciiLetter(url[0]) && url[1] == ':' && (url.Length == 2 || url[2] is '\\' or '/');
}
