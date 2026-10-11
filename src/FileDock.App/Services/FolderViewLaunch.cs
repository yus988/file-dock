using FileDock.App.ViewModels;
using FileDock.Core.Preview;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>
/// 画像・動画・音声を、エクスプローラーの一覧から開いたときと同じ形で開くための判定と一覧の状態（DESIGN 4.3）。
/// 実行は IShellLauncher.TryOpenFromFolderView。フォトなどの左右キーで、一覧と同じ並びの前後のファイルへ移れる。
/// </summary>
public static class FolderViewLaunch
{
    /// <summary>一覧の状態を付けて開く対象か。フォルダのタブの画像・動画・音声だけ。</summary>
    internal static bool ShouldUse(ItemSourceKind mode, string path)
        => mode == ItemSourceKind.Folder
           && PreviewClassifier.FromExtension(path) is PreviewKind.Image or PreviewKind.Video or PreviewKind.Audio;

    /// <summary>一覧の並べ替えの列に当たるシェルのプロパティ。当たるものが無い列（タグ・場所）は名前。</summary>
    internal static ShellSortProperty ToShellSort(SortColumn column) => column switch
    {
        SortColumn.Date => ShellSortProperty.DateModified,
        SortColumn.Created => ShellSortProperty.DateCreated,
        SortColumn.Type => ShellSortProperty.Type,
        SortColumn.Size => ShellSortProperty.Size,
        SortColumn.Extension => ShellSortProperty.Extension,
        _ => ShellSortProperty.Name,
    };

    /// <summary>folder の一覧（itemPaths は表示順）で path を開くときの状態。path が一覧に無ければフォーカスなし（-1）。</summary>
    internal static FolderViewInfo CreateInfo(string folder, IReadOnlyList<string> itemPaths, string path, SortColumn column, bool descending)
    {
        int focused = -1;
        for (int i = 0; i < itemPaths.Count; i++)
        {
            if (!string.Equals(itemPaths[i], path, StringComparison.OrdinalIgnoreCase)) continue;
            focused = i;
            break;
        }
        return new FolderViewInfo(folder, itemPaths, focused, ToShellSort(column), descending);
    }
}
