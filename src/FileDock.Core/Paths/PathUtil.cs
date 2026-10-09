namespace FileDock.Core.Paths;

public static class PathUtil
{
    /// <summary>Path.GetFullPath + 末尾の区切り除去（ルート "C:\" と UNC ルート "\server\share" は保つ）。</summary>
    public static string NormalizeFullPath(string path) => throw new NotImplementedException();

    /// <summary>大文字小文字無視でのパス等価。</summary>
    public static bool PathEquals(string a, string b) => throw new NotImplementedException();

    /// <summary>child が parent 自身か配下か（区切り境界を考慮。C:\foo は C:\foobar の親ではない）。</summary>
    public static bool IsSameOrDescendant(string parent, string child) => throw new NotImplementedException();

    /// <summary>表示名。通常はフォルダ名、ドライブルートは "C:"、UNC ルートは "share"。</summary>
    public static string GetDisplayName(string path) => throw new NotImplementedException();

    /// <summary>ルートから自身までの祖先列（C:\a\b → [C:\, C:\a, C:\a\b]）。パンくず用。</summary>
    public static IReadOnlyList<string> GetAncestry(string path) => throw new NotImplementedException();
}
