namespace FileDock.App.Docking;

/// <summary>タブの絞り込み（Ctrl+E のタブの検索・「▾」の一覧。DESIGN 4.1）。テスト対象。</summary>
public static class TabFilter
{
    /// <summary>空白で区切った語がすべて、タブ名かパス（ツールチップ）のどちらかに含まれる（大文字小文字無視）。空なら常に一致。</summary>
    public static bool Matches(string? title, string? path, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        foreach (var term in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var hit = (title?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                      || (path?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!hit) return false;
        }
        return true;
    }
}
