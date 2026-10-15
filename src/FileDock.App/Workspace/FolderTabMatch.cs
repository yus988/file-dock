using FileDock.Core.Paths;

namespace FileDock.App.Workspace;

/// <summary>同じフォルダを表示しているタブを探す（DESIGN 4.10 のタブの再利用。テスト対象）。</summary>
public static class FolderTabMatch
{
    /// <summary>正規化したパスを大文字小文字無視で比べる。どちらかが空・解釈できなければ一致しない。</summary>
    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return PathUtil.PathEquals(a, b);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>path を表示している候補。preferred（アクティブなタブ）が一致すればそれ、無ければ候補の順で最初のもの。</summary>
    public static T? Find<T>(IEnumerable<T> candidates, Func<T, string?> pathOf, string path, T? preferred = null) where T : class
    {
        if (preferred is not null && SamePath(pathOf(preferred), path)) return preferred;
        return candidates.FirstOrDefault(c => SamePath(pathOf(c), path));
    }
}
