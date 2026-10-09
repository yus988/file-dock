using FileDock.Core.Models;

namespace FileDock.Core.FileSystem;

public interface IDirectoryLister
{
    /// <summary>
    /// 直下の子を列挙する（隠し・システムも含めて全部返す。表示の絞り込みは UI 側）。
    /// フォルダ自体が無い / 権限が無い場合は DirectoryNotFoundException / UnauthorizedAccessException / IOException を投げる。
    /// 個々の子の読み取り失敗はスキップする。
    /// </summary>
    Task<IReadOnlyList<FileEntry>> ListAsync(string folderPath, CancellationToken cancellationToken = default);

    /// <summary>1 件取得。無ければ null。</summary>
    FileEntry? TryGetEntry(string fullPath);
}

public enum FolderChangeKind { Created, Deleted, Changed, Renamed }

/// <summary>Renamed のとき OldFullPath に旧パス。</summary>
public sealed record FolderChange(FolderChangeKind Kind, string FullPath, string? OldFullPath = null);

/// <summary>
/// デバウンス済みの変更のまとまり。
/// RequiresFullRescan=true なら Changes は信用せずフォルダを再列挙すること（バッファあふれ・ポーリングで差分検知など）。
/// FolderMissing=true なら監視対象フォルダ自体が消えた / 名前が変わった。
/// </summary>
public sealed record FolderChangeBatch(
    string FolderPath,
    IReadOnlyList<FolderChange> Changes,
    bool RequiresFullRescan,
    bool FolderMissing);

/// <summary>1 フォルダ（直下のみ）の変更監視。</summary>
public interface IFolderWatcher : IDisposable
{
    string FolderPath { get; }

    /// <summary>バックグラウンドスレッドで発火する。購読側が UI スレッドへ戻すこと。</summary>
    event EventHandler<FolderChangeBatch>? Changed;

    void Start();
}

public interface IFolderWatcherFactory
{
    IFolderWatcher Create(string folderPath);
}

public sealed record ListingDiffResult(
    IReadOnlyList<FileEntry> Added,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<FileEntry> Updated);
