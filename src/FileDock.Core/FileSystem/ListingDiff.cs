using FileDock.Core.Models;

namespace FileDock.Core.FileSystem;

public static class ListingDiff
{
    /// <summary>
    /// 再列挙の前後を比較する（キーはフルパス・大文字小文字無視）。
    /// Updated はサイズ・更新日時・属性・名前の大小文字のいずれかが変わったもの。
    /// UI はこれで選択・スクロール位置を保ったまま一覧を差分更新する。
    /// </summary>
    public static ListingDiffResult Compute(IReadOnlyList<FileEntry> before, IReadOnlyList<FileEntry> after)
        => throw new NotImplementedException();
}
