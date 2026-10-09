using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed class FileOperations : IFileOperations
{
    private const uint FOF_RENAMEONCOLLISION = 0x0008;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;
    private const uint FOFX_ADDUNDORECORD = 0x20000000;

    private const int HRESULT_ERROR_CANCELLED = unchecked((int)0x800704C7);
    private const int COPYENGINE_E_USER_CANCELLED = unchecked((int)0x80270000);

    public Task<FileOperationResult> CopyAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
    {
        uint flags = FOF_ALLOWUNDO | FOFX_ADDUNDORECORD | FOF_NOCONFIRMMKDIR;
        if (sources.Any(s => SameFolder(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), destinationFolder)))
            flags |= FOF_RENAMEONCOLLISION;
        return RunAsync(owner, flags, FileOperationKind.Copy, sources, (op, skipped) =>
        {
            var dest = RequireItem(destinationFolder);
            foreach (var item in ResolveSources(sources, skipped)) op.CopyItem(item, dest, null, null);
        });
    }

    public Task<FileOperationResult> MoveAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
    {
        return RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD | FOF_NOCONFIRMMKDIR, FileOperationKind.Move, sources, (op, skipped) =>
        {
            var dest = RequireItem(destinationFolder);
            foreach (var item in ResolveSources(sources, skipped)) op.MoveItem(item, dest, null, null);
        });
    }

    public Task<FileOperationResult> DeleteAsync(Window owner, IReadOnlyList<string> paths, bool permanent)
    {
        uint flags = permanent
            ? FOF_NOCONFIRMMKDIR
            : FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD | FOF_NOCONFIRMMKDIR;
        return RunAsync(owner, flags, FileOperationKind.Delete, paths, (op, skipped) =>
        {
            foreach (var item in ResolveSources(paths, skipped)) op.DeleteItem(item, null);
        });
    }

    public Task<FileOperationResult> RenameAsync(Window owner, string path, string newName)
    {
        return RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD | FOF_NOCONFIRMMKDIR, FileOperationKind.Rename, new[] { path }, (op, skipped) =>
        {
            op.RenameItem(RequireItem(path), newName, null);
        });
    }

    public string CreateFolder(string parentFolder, string baseName = "新しいフォルダー")
    {
        for (int i = 1; ; i++)
        {
            var name = i == 1 ? baseName : $"{baseName} ({i})";
            var full = Path.Combine(parentFolder, name);
            if (Directory.Exists(full) || File.Exists(full)) continue;
            Directory.CreateDirectory(full);
            return full;
        }
    }

    public string CreateFile(string parentFolder, string baseName = "新しいテキスト ドキュメント.txt")
    {
        var stem = Path.GetFileNameWithoutExtension(baseName);
        var ext = Path.GetExtension(baseName);
        for (int i = 1; ; i++)
        {
            var name = i == 1 ? baseName : $"{stem} ({i}){ext}";
            var full = Path.Combine(parentFolder, name);
            if (Directory.Exists(full) || File.Exists(full)) continue;
            try
            {
                using (new FileStream(full, FileMode.CreateNew, FileAccess.Write)) { }
                return full;
            }
            catch (IOException) when (File.Exists(full) || Directory.Exists(full))
            {
                // 他から同名が作られた。次の番号へ
            }
        }
    }

    /// <summary>
    /// IFileOperation を専用の STA スレッドで実行する。PerformOperations は呼び出し元のスレッドの
    /// メッセージ（投函・入力）を処理しないため、UI スレッドで呼ぶとコピー中アプリ全体が固まる。
    /// owner の HWND は呼び出し元（UI スレッド）で読む。シンクと IShellItem はワーカー上だけで扱う。
    /// </summary>
    private static Task<FileOperationResult> RunAsync(Window owner, uint flags, FileOperationKind kind, IReadOnlyList<string> requested,
        Action<IFileOperation, List<string>> queue)
    {
        var hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
        var tcs = new TaskCompletionSource<FileOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(Run(hwnd, flags, kind, requested, queue)); }
            catch (Exception ex) { tcs.SetResult(new FileOperationResult(false, false, Array.Empty<PathMapping>(), ex.Message)); }
        })
        {
            IsBackground = true,
            Name = "FileDock FileOperation",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static FileOperationResult Run(IntPtr hwnd, uint flags, FileOperationKind kind, IReadOnlyList<string> requested,
        Action<IFileOperation, List<string>> queue)
    {
        var sink = new ProgressSink(kind, requested);
        var skipped = new List<string>();
        IFileOperation? op = null;
        uint cookie = 0;
        bool advised = false;
        try
        {
            var type = Type.GetTypeFromCLSID(ComIids.CLSID_FileOperation, true)!;
            op = (IFileOperation)Activator.CreateInstance(type)!;
            if (hwnd != IntPtr.Zero) op.SetOwnerWindow(hwnd);
            op.SetOperationFlags(flags);
            cookie = op.Advise(sink);
            advised = true;
            queue(op, skipped);
            if (skipped.Count > 0 && skipped.Count == requested.Count)
                return new FileOperationResult(false, false, sink.Mappings, SkippedMessage(skipped));
            op.PerformOperations();
            bool aborted = op.GetAnyOperationsAborted();
            return new FileOperationResult(!aborted, aborted, sink.Mappings, skipped.Count > 0 ? SkippedMessage(skipped) : null);
        }
        catch (COMException ex) when (ex.HResult == HRESULT_ERROR_CANCELLED || ex.HResult == COPYENGINE_E_USER_CANCELLED)
        {
            return new FileOperationResult(false, true, sink.Mappings);
        }
        catch (Exception ex)
        {
            return new FileOperationResult(false, false, sink.Mappings, ex.Message);
        }
        finally
        {
            if (op != null)
            {
                if (advised)
                {
                    try { op.Unadvise(cookie); } catch { /* 無視 */ }
                }
                NativeMethods.ReleaseCom(op);
            }
        }
    }

    /// <summary>見つからない元の項目は飛ばして skipped に記録する（1 つ欠けても残りは処理する。エクスプローラーと同じ）。</summary>
    private static IEnumerable<IShellItem> ResolveSources(IReadOnlyList<string> sources, List<string> skipped)
    {
        foreach (var s in sources)
        {
            var item = NativeMethods.CreateShellItem(s);
            if (item is null) skipped.Add(s);
            else yield return item;
        }
    }

    private static string SkippedMessage(IReadOnlyList<string> skipped)
        => skipped.Count == 1
            ? $"項目が見つかりません: {skipped[0]}"
            : $"{skipped.Count:N0} 個の項目が見つかりません: {string.Join(", ", skipped.Take(3))}{(skipped.Count > 3 ? " …" : string.Empty)}";

    private static IShellItem RequireItem(string path)
    {
        return NativeMethods.CreateShellItem(path)
            ?? throw new FileNotFoundException($"項目が見つかりません: {path}", path);
    }

    private static bool SameFolder(string? a, string? b)
    {
        if (a == null || b == null) return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Post* の成功を記録する。配下の項目のコールバックは、要求した最上位の項目だけに絞る。</summary>
    [ComVisible(true)]
    internal sealed class ProgressSink : IFileOperationProgressSink
    {
        private readonly FileOperationKind _kind;
        private readonly HashSet<string> _requested;
        private readonly List<PathMapping> _mappings = new();

        public ProgressSink(FileOperationKind kind, IReadOnlyList<string> requested)
        {
            _kind = kind;
            _requested = new HashSet<string>(requested.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyList<PathMapping> Mappings => _mappings.ToArray();

        private void Record(FileOperationKind kind, IShellItem item, int hr, IShellItem? created, bool needDestination)
        {
            try
            {
                if (hr < 0 || kind != _kind) return;
                var src = NativeMethods.GetShellItemPath(item);
                if (src == null || !_requested.Contains(Normalize(src))) return;
                string? dest = null;
                if (needDestination)
                {
                    dest = NativeMethods.GetShellItemPath(created);
                    if (dest == null) return; // スキップされた項目など
                }
                _mappings.Add(new PathMapping(kind, src, dest));
            }
            catch
            {
                // コールバックから例外を返さない
            }
        }

        private static string Normalize(string p)
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
            catch { return p; }
        }

        public void StartOperations() { }
        public void FinishOperations(int hrResult) { }
        public void PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName) { }
        public void PostRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName, int hrRename, IShellItem? psiNewlyCreated)
            => Record(FileOperationKind.Rename, psiItem, hrRename, psiNewlyCreated, true);
        public void PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) { }
        public void PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated)
            => Record(FileOperationKind.Move, psiItem, hrMove, psiNewlyCreated, true);
        public void PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) { }
        public void PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated)
            => Record(FileOperationKind.Copy, psiItem, hrCopy, psiNewlyCreated, true);
        public void PreDeleteItem(uint dwFlags, IShellItem psiItem) { }
        public void PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
            => Record(FileOperationKind.Delete, psiItem, hrDelete, null, false);
        public void PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName) { }
        public void PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) { }
        public void UpdateProgress(uint iWorkTotal, uint iWorkSoFar) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}
