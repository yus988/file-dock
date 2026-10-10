using FileDock.Core.Models;

namespace FileDock.Core.FileSystem;

public static class ListingDiff
{
    /// <summary>
    /// 再列挙の前後を比較する（キーはフルパス・大文字小文字無視）。
    /// Updated はサイズ・更新日時・作成日時・属性・名前の大小文字のいずれかが変わったもの。
    /// UI はこれで選択・スクロール位置を保ったまま一覧を差分更新する。
    /// </summary>
    public static ListingDiffResult Compute(IReadOnlyList<FileEntry> before, IReadOnlyList<FileEntry> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var beforeMap = new Dictionary<string, FileEntry>(before.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var e in before) beforeMap.TryAdd(e.FullPath, e);

        var afterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = new List<FileEntry>();
        var updated = new List<FileEntry>();
        foreach (var e in after)
        {
            if (!afterKeys.Add(e.FullPath)) continue;
            if (!beforeMap.TryGetValue(e.FullPath, out var old))
            {
                added.Add(e);
            }
            else if (old.Size != e.Size
                     || old.LastWriteTime != e.LastWriteTime
                     || old.CreationTime != e.CreationTime
                     || old.Attributes != e.Attributes
                     || old.IsDirectory != e.IsDirectory
                     || !string.Equals(old.Name, e.Name, StringComparison.Ordinal)
                     || !string.Equals(old.FullPath, e.FullPath, StringComparison.Ordinal))
            {
                updated.Add(e);
            }
        }

        var removed = beforeMap.Values.Where(e => !afterKeys.Contains(e.FullPath)).Select(e => e.FullPath).ToList();
        return new ListingDiffResult(added, removed, updated);
    }
}
