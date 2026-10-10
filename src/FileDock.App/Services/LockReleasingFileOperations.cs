using System.Windows;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>
/// 移動・名前変更・削除の前に、プレビューなどが開いているファイルを手放させる（DESIGN 4.14。ロックで操作が失敗しないように）。
/// FolderView のすべての操作（キー・メニュー・貼り付け・ドロップ・インライン名前変更）がここを通る。
/// </summary>
internal sealed class LockReleasingFileOperations(
    IFileOperations inner,
    Func<IReadOnlyList<string>, bool> release,
    Action<IReadOnlyList<string>> finished,
    TimeSpan? settleDelay = null) : IFileOperations
{
    // メディアの再生エンジンは閉じた後にハンドルを非同期で放すので、手放したときだけ少し待つ
    private readonly TimeSpan _settleDelay = settleDelay ?? TimeSpan.FromMilliseconds(250);

    public LockReleasingFileOperations(IFileOperations inner, AppServices services)
        : this(inner, services.ReleaseFileLocks, services.NotifyFileOperationFinished)
    {
    }

    public Task<FileOperationResult> CopyAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
        => inner.CopyAsync(owner, sources, destinationFolder);

    public Task<FileOperationResult> MoveAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
        => Guarded(sources, () => inner.MoveAsync(owner, sources, destinationFolder));

    public Task<FileOperationResult> DeleteAsync(Window owner, IReadOnlyList<string> paths, bool permanent)
        => Guarded(paths, () => inner.DeleteAsync(owner, paths, permanent));

    public Task<FileOperationResult> RenameAsync(Window owner, string path, string newName)
        => Guarded([path], () => inner.RenameAsync(owner, path, newName));

    public string CreateFolder(string parentFolder, string baseName = "新しいフォルダー") => inner.CreateFolder(parentFolder, baseName);

    public string CreateFile(string parentFolder, string baseName = "新しいテキスト ドキュメント.txt") => inner.CreateFile(parentFolder, baseName);

    private async Task<FileOperationResult> Guarded(IReadOnlyList<string> paths, Func<Task<FileOperationResult>> operation)
    {
        var released = false;
        try
        {
            released = release(paths);
        }
        catch (Exception ex)
        {
            AppLog.Error("プレビューのファイルを手放せませんでした", ex);
        }
        if (released) await Task.Delay(_settleDelay);
        try
        {
            return await operation();
        }
        finally
        {
            if (released) finished(paths);
        }
    }
}
