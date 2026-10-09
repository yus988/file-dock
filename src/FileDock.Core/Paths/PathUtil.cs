namespace FileDock.Core.Paths;

public static class PathUtil
{
    /// <summary>Path.GetFullPath + 末尾の区切り除去（ルート "C:\" と UNC ルート "\server\share" は保つ）。</summary>
    public static string NormalizeFullPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;

        // UNC のルートは GetPathRoot が "\\server\share"（区切りなし）を返すので、それより長ければ末尾を削れる
        if (full.Length > root.Length)
        {
            var trimmed = full.TrimEnd('\\', '/');
            return trimmed.Length < root.Length ? root : trimmed;
        }
        return full;
    }

    /// <summary>大文字小文字無視でのパス等価。</summary>
    public static bool PathEquals(string a, string b)
        => string.Equals(NormalizeFullPath(a), NormalizeFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>child が parent 自身か配下か（区切り境界を考慮。C:\foo は C:\foobar の親ではない）。</summary>
    public static bool IsSameOrDescendant(string parent, string child)
    {
        var p = NormalizeFullPath(parent);
        var c = NormalizeFullPath(child);
        if (string.Equals(p, c, StringComparison.OrdinalIgnoreCase)) return true;
        if (c.Length <= p.Length || !c.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return false;
        return p.EndsWith('\\') || c[p.Length] == '\\';
    }

    /// <summary>表示名。通常はフォルダ名、ドライブルートは "C:"、UNC ルートは "share"。</summary>
    public static string GetDisplayName(string path)
    {
        var n = NormalizeFullPath(path);
        var root = Path.GetPathRoot(n) ?? string.Empty;
        if (string.Equals(n.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            var r = root.TrimEnd('\\');
            if (r.StartsWith(@"\\", StringComparison.Ordinal))
            {
                var share = r[(r.LastIndexOf('\\') + 1)..];
                return share.Length > 0 ? share : r;
            }
            return r;
        }
        return Path.GetFileName(n);
    }

    /// <summary>ルートから自身までの祖先列（C:\a\b → [C:\, C:\a, C:\a\b]）。パンくず用。</summary>
    public static IReadOnlyList<string> GetAncestry(string path)
    {
        var list = new List<string>();
        string? current = NormalizeFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            list.Add(current);
            current = Path.GetDirectoryName(current);
        }
        list.Reverse();
        return list;
    }

    /// <summary>ネットワーク上のパス（UNC またはネットワークドライブ）か。判定できなければ false。</summary>
    public static bool IsNetworkPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
