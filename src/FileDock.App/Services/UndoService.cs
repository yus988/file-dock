using System.IO;
using System.Security.Principal;
using System.Windows;
using FileDock.Core.FileSystem;
using FileDock.Core.Paths;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>
/// 元に戻す（Ctrl+Z）・やり直す（Ctrl+Y）（エクスプローラーと同じ。DESIGN 4.6）。アプリ全体で 1 つ（どのタブで押しても最後の操作から）。
/// FolderView の操作（UndoRecordingFileOperations を通るもの）を記録する: 名前の変更・移動・コピー・新しいフォルダー / ファイル・ごみ箱への削除。
/// 完全な削除とシェルのメニューが自分で行う操作（「新規作成」など）は記録しない。
/// 戻す操作の結果を逆向きの記録として、やり直しの側へ積む（やり直すとまた元に戻す側へ）。新しい操作でやり直しの側は空にする。
/// </summary>
internal sealed class UndoService(IFileOperations inner)
{
    private const int Capacity = 50;

    private readonly List<UndoEntry> _undo = [];
    private readonly List<UndoEntry> _redo = [];
    private bool _busy;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>新しい操作を記録する（やり直しの側は空にする）。</summary>
    public void Record(IReadOnlyList<PathMapping> mappings)
    {
        var entry = UndoEntry.From(mappings);
        if (entry is null) return;
        Push(_undo, entry);
        _redo.Clear();
    }

    /// <summary>最後の操作を元に戻す。戻した操作の名前（何も無い・失敗なら null と理由）。</summary>
    public Task<(string? Label, string? Error)> UndoAsync(Window owner) => RunAsync(owner, _undo, _redo);

    public Task<(string? Label, string? Error)> RedoAsync(Window owner) => RunAsync(owner, _redo, _undo);

    private async Task<(string? Label, string? Error)> RunAsync(Window owner, List<UndoEntry> from, List<UndoEntry> to)
    {
        if (_busy || from.Count == 0) return (null, null);
        var entry = from[^1];
        from.RemoveAt(from.Count - 1);
        _busy = true;
        try
        {
            var (inverse, error) = await ApplyInverseAsync(owner, entry);
            if (inverse is not null) Push(to, inverse);
            return (inverse is null ? null : entry.Label, error);
        }
        catch (Exception ex)
        {
            AppLog.Error("元に戻す操作に失敗", ex);
            return (null, ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private static void Push(List<UndoEntry> list, UndoEntry entry)
    {
        list.Add(entry);
        if (list.Count > Capacity) list.RemoveAt(0);
    }

    /// <summary>entry を打ち消す操作を行い、その結果（さらに打ち消すための記録）を返す。</summary>
    private async Task<(UndoEntry? Inverse, string? Error)> ApplyInverseAsync(Window owner, UndoEntry entry)
    {
        var done = new List<PathMapping>();
        string? error = null;
        switch (entry.Kind)
        {
            case FileOperationKind.Rename:
                foreach (var m in entry.Mappings)
                {
                    if (m.DestinationPath is null) continue;
                    var r = await inner.RenameAsync(owner, m.DestinationPath, Path.GetFileName(m.SourcePath));
                    if (r.Aborted) return (null, null);
                    done.AddRange(r.Mappings);
                    error ??= r.ErrorMessage;
                }
                break;
            case FileOperationKind.Move:
                // 元のフォルダーごとに戻す。移動先で名前が変わっていたら（衝突時の自動の名前）元の名前へ
                foreach (var group in entry.Mappings.Where(m => m.DestinationPath is not null).GroupBy(m => Path.GetDirectoryName(m.SourcePath) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                {
                    var r = await inner.MoveAsync(owner, group.Select(m => m.DestinationPath!).ToList(), group.Key);
                    if (r.Aborted) return (null, null);
                    error ??= r.ErrorMessage;
                    foreach (var moved in r.Mappings)
                    {
                        var original = group.FirstOrDefault(m => PathUtil.PathEquals(m.DestinationPath!, moved.SourcePath))?.SourcePath;
                        if (original is not null && moved.DestinationPath is { } now && !PathUtil.PathEquals(now, original) && !Exists(original))
                        {
                            var renamed = await inner.RenameAsync(owner, now, Path.GetFileName(original));
                            done.Add(renamed.Succeeded && renamed.Mappings.Count > 0 ? new PathMapping(FileOperationKind.Move, moved.SourcePath, original) : moved);
                        }
                        else
                        {
                            done.Add(moved);
                        }
                    }
                }
                break;
            case FileOperationKind.Copy:
            case FileOperationKind.Create:
            {
                // コピー・作成したものをごみ箱へ（完全には消さない）
                var targets = entry.Mappings.Select(m => m.DestinationPath).OfType<string>().Where(Exists).ToList();
                if (targets.Count == 0) return (null, "元に戻す対象が見つかりません");
                var r = await inner.DeleteAsync(owner, targets, permanent: false);
                if (r.Aborted) return (null, null);
                done.AddRange(r.Mappings);
                error ??= r.ErrorMessage;
                break;
            }
            case FileOperationKind.Delete:
                // ごみ箱から元の場所へ
                foreach (var m in entry.Mappings)
                {
                    if (RecycleBinRestore.TryRestore(m.SourcePath, out var restoreError)) done.Add(new PathMapping(FileOperationKind.Create, m.SourcePath, m.SourcePath));
                    else error ??= restoreError;
                }
                break;
        }
        var inverse = UndoEntry.From(done);
        return (inverse, inverse is null ? error ?? "元に戻せませんでした" : error);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}

/// <summary>元に戻す単位（1 回の操作）。種類は 1 つ（混ざっていたら最初のものに揃える）。</summary>
internal sealed record UndoEntry(FileOperationKind Kind, IReadOnlyList<PathMapping> Mappings)
{
    public string Label => Kind switch
    {
        FileOperationKind.Rename => "名前の変更",
        FileOperationKind.Move => "移動",
        FileOperationKind.Copy => "コピー",
        FileOperationKind.Create => "作成",
        _ => "削除",
    };

    public static UndoEntry? From(IReadOnlyList<PathMapping> mappings)
    {
        if (mappings.Count == 0) return null;
        var kind = mappings[0].Kind;
        var same = mappings.Where(m => m.Kind == kind).ToList();
        return new UndoEntry(kind, same);
    }
}

/// <summary>ごみ箱の項目を元の場所へ戻す（&lt;ドライブ&gt;:\$Recycle.Bin\&lt;SID&gt;\ の $I を読み、対の $R を移す）。</summary>
internal static class RecycleBinRestore
{
    public static bool TryRestore(string originalPath, out string? error)
    {
        error = null;
        try
        {
            var root = Path.GetPathRoot(originalPath);
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(root) || sid is null)
            {
                error = "ごみ箱の場所が分かりません";
                return false;
            }
            var bin = Path.Combine(root, "$Recycle.Bin", sid);
            if (!Directory.Exists(bin))
            {
                error = "ごみ箱が見つかりません（このドライブではごみ箱を使わない削除だった可能性があります）";
                return false;
            }
            // 同じパスが何度も捨てられていたら、いちばん新しいもの
            string? info = null;
            var newest = DateTime.MinValue;
            foreach (var file in Directory.EnumerateFiles(bin, "$I*"))
            {
                var parsed = RecycleBinInfo.TryParse(File.ReadAllBytes(file));
                if (parsed is null || !PathUtil.PathEquals(parsed.OriginalPath, originalPath) || parsed.DeletedUtc < newest) continue;
                newest = parsed.DeletedUtc;
                info = file;
            }
            if (info is null)
            {
                error = $"ごみ箱に {Path.GetFileName(originalPath)} が見つかりません";
                return false;
            }
            var content = Path.Combine(bin, "$R" + Path.GetFileName(info)[2..]);
            if (File.Exists(originalPath) || Directory.Exists(originalPath))
            {
                error = $"同じ名前の {Path.GetFileName(originalPath)} があるため戻せません";
                return false;
            }
            if (Path.GetDirectoryName(originalPath) is { } parent) Directory.CreateDirectory(parent);
            if (Directory.Exists(content)) Directory.Move(content, originalPath);
            else File.Move(content, originalPath);
            File.Delete(info);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>FolderView の操作を UndoService に記録する（完全な削除は記録しない）。</summary>
internal sealed class UndoRecordingFileOperations(IFileOperations inner, UndoService undo) : IFileOperations
{
    public async Task<FileOperationResult> CopyAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
        => Recorded(await inner.CopyAsync(owner, sources, destinationFolder));

    public async Task<FileOperationResult> MoveAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
        => Recorded(await inner.MoveAsync(owner, sources, destinationFolder));

    public async Task<FileOperationResult> DeleteAsync(Window owner, IReadOnlyList<string> paths, bool permanent)
    {
        var result = await inner.DeleteAsync(owner, paths, permanent);
        return permanent ? result : Recorded(result);
    }

    public async Task<FileOperationResult> RenameAsync(Window owner, string path, string newName)
        => Recorded(await inner.RenameAsync(owner, path, newName));

    public string CreateFolder(string parentFolder, string baseName = "新しいフォルダー")
    {
        var path = inner.CreateFolder(parentFolder, baseName);
        undo.Record([new PathMapping(FileOperationKind.Create, path, path)]);
        return path;
    }

    public string CreateFile(string parentFolder, string baseName = "新しいテキスト ドキュメント.txt")
    {
        var path = inner.CreateFile(parentFolder, baseName);
        undo.Record([new PathMapping(FileOperationKind.Create, path, path)]);
        return path;
    }

    private FileOperationResult Recorded(FileOperationResult result)
    {
        if (result.Succeeded && !result.Aborted) undo.Record(result.Mappings);
        return result;
    }
}
