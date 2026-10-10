using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FileDock.Core.Text;

namespace FileDock.Core.FileSystem;

/// <summary>
/// フォルダの中身の合計（再帰）。Inaccessible = 開けなかったサブフォルダの数（その中身は数えていない）。
/// Completed = 最後まで数え終えた（途中経過なら false）。
/// </summary>
public sealed record FolderSizeResult(long Bytes, int Files, int Folders, int Inaccessible, bool Completed)
{
    public static readonly FolderSizeResult Empty = new(0, 0, 0, 0, false);
}

/// <summary>
/// フォルダの合計サイズを数える（DESIGN 4.14。プレビューのフォルダ表示）。
/// リパースポイント（ジャンクション・シンボリックリンク）は数えるが辿らない（ループと二重計上を避ける）。
/// 隠し・システムの項目も数える（ディスク上の中身の合計なので）。
/// </summary>
public static class FolderSizeCalculator
{
    /// <summary>
    /// path 以下を数える（呼び出したスレッドで同期的に。UI からは Task.Run で）。
    /// 途中経過は reportInterval ごとに progress へ渡す（最後の結果は渡さず戻り値で返す）。
    /// path 自体を開けなければ Inaccessible = 1。取り消されたら OperationCanceledException。
    /// </summary>
    public static FolderSizeResult Calculate(
        string path,
        IProgress<FolderSizeResult>? progress = null,
        TimeSpan? reportInterval = null,
        CancellationToken cancellationToken = default)
    {
        var interval = reportInterval ?? TimeSpan.FromMilliseconds(150);
        var watch = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        long bytes = 0;
        int files = 0, folders = 0, inaccessible = 0;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };

        var pending = new Stack<string>();
        pending.Push(path);
        var isRoot = true;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            // 開けないフォルダは件数だけ注記する（途中で読めなくなったら、それまでに数えた分は残す）
            var children = new List<string>();
            try
            {
                foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attributes = info.Attributes;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        folders++;
                        if ((attributes & FileAttributes.ReparsePoint) == 0) children.Add(info.FullName);
                    }
                    else
                    {
                        files++;
                        if (info is FileInfo file) bytes += SafeLength(file);
                    }

                    if (progress is not null && watch.Elapsed - lastReport >= interval)
                    {
                        lastReport = watch.Elapsed;
                        progress.Report(new FolderSizeResult(bytes, files, folders, inaccessible, false));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                inaccessible++;
            }
            if (isRoot && inaccessible > 0)
                return new FolderSizeResult(0, 0, 0, inaccessible, true);
            isRoot = false;
            // 名前順に近い順で辿る（スタックなので逆に積む）
            for (var i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        }
        return new FolderSizeResult(bytes, files, folders, inaccessible, true);
    }

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>"1.2 GB（3,400 ファイル）"（途中経過の表示）。</summary>
    public static string FormatProgress(FolderSizeResult r) =>
        string.Format(CultureInfo.InvariantCulture, "{0}（{1:N0} ファイル）", SizeFormatter.FormatShort(r.Bytes), r.Files);

    /// <summary>"ファイル 3,400 個、フォルダー 12 個"。</summary>
    public static string FormatCounts(FolderSizeResult r) =>
        string.Format(CultureInfo.InvariantCulture, "ファイル {0:N0} 個、フォルダー {1:N0} 個", r.Files, r.Folders);
}

/// <summary>
/// フォルダの合計のセッション中のキャッシュ。フォルダ自体の更新日時が変わったら無効
/// （直下の追加・削除・名前変更で変わる。深い階層の変更は拾えないが、選び直しの度に数え直す重さを避ける）。
/// </summary>
public sealed class FolderSizeCache
{
    private readonly ConcurrentDictionary<string, (DateTime LastWriteUtc, FolderSizeResult Result)> _entries =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly int _capacity;

    public FolderSizeCache(int capacity = 500) => _capacity = capacity;

    public bool TryGet(string path, DateTime lastWriteUtc, out FolderSizeResult result)
    {
        if (_entries.TryGetValue(Normalize(path), out var entry) && entry.LastWriteUtc == lastWriteUtc)
        {
            result = entry.Result;
            return true;
        }
        result = FolderSizeResult.Empty;
        return false;
    }

    /// <summary>数え終えた結果だけ覚える。</summary>
    public void Set(string path, DateTime lastWriteUtc, FolderSizeResult result)
    {
        if (!result.Completed) return;
        if (_entries.Count >= _capacity) _entries.Clear();
        _entries[Normalize(path)] = (lastWriteUtc, result);
    }

    private static string Normalize(string path) => path.TrimEnd('\\', '/');
}
