namespace FileDock.App.Services;

/// <summary>ファイルを手放すよう求められたパス（そのもの、またはその配下）。</summary>
public sealed class FileLockReleaseEventArgs(IReadOnlyList<string> paths) : EventArgs
{
    public IReadOnlyList<string> Paths { get; } = paths;

    /// <summary>ハンドラーが実際に何かを手放したら true にする（呼び出し側は少し待ってから操作する）。</summary>
    public bool Released { get; set; }
}

public sealed partial class AppServices
{
    /// <summary>
    /// 名前変更・移動・削除の前（UI スレッド）。プレビュー パネルなど、ファイルを開いているものはここで閉じる（DESIGN 4.14）。
    /// </summary>
    public event EventHandler<FileLockReleaseEventArgs>? FileLocksReleaseRequested;

    /// <summary>ファイル操作が終わった（成否を問わない。UI スレッド）。手放したプレビューを開き直すために使う。</summary>
    public event EventHandler<IReadOnlyList<string>>? FileOperationFinished;

    /// <summary>paths（とその配下）を開いているものに手放させる。何か手放したら true。</summary>
    public bool ReleaseFileLocks(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || FileLocksReleaseRequested is null) return false;
        var args = new FileLockReleaseEventArgs(paths);
        FileLocksReleaseRequested.Invoke(this, args);
        return args.Released;
    }

    internal void NotifyFileOperationFinished(IReadOnlyList<string> paths) => FileOperationFinished?.Invoke(this, paths);
}
