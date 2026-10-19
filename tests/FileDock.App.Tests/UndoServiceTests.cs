using System.IO;
using System.Windows;
using FileDock.App.Services;
using FileDock.Core.FileSystem;
using FileDock.Shell;

namespace FileDock.App.Tests;

public class UndoServiceTests
{
    /// <summary>呼ばれた操作を記録し、名前の変更・移動はそのとおりの対応を返す（ファイルには触らない）。</summary>
    private sealed class FakeOperations : IFileOperations
    {
        public List<string> Calls { get; } = [];

        public Task<FileOperationResult> CopyAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
        {
            Calls.Add($"copy {string.Join(",", sources)} -> {destinationFolder}");
            return Ok(sources.Select(s => new PathMapping(FileOperationKind.Copy, s, Path.Combine(destinationFolder, Path.GetFileName(s)))));
        }

        public Task<FileOperationResult> MoveAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder)
        {
            Calls.Add($"move {string.Join(",", sources)} -> {destinationFolder}");
            return Ok(sources.Select(s => new PathMapping(FileOperationKind.Move, s, Path.Combine(destinationFolder, Path.GetFileName(s)))));
        }

        public Task<FileOperationResult> DeleteAsync(Window owner, IReadOnlyList<string> paths, bool permanent)
        {
            Calls.Add($"delete {string.Join(",", paths)} permanent={permanent}");
            return Ok(paths.Select(p => new PathMapping(FileOperationKind.Delete, p, null)));
        }

        public Task<FileOperationResult> RenameAsync(Window owner, string path, string newName)
        {
            Calls.Add($"rename {path} -> {newName}");
            return Ok([new PathMapping(FileOperationKind.Rename, path, Path.Combine(Path.GetDirectoryName(path)!, newName))]);
        }

        public string CreateFolder(string parentFolder, string baseName = "新しいフォルダー") => Path.Combine(parentFolder, baseName);
        public string CreateFile(string parentFolder, string baseName = "新しいテキスト ドキュメント.txt") => Path.Combine(parentFolder, baseName);

        private static Task<FileOperationResult> Ok(IEnumerable<PathMapping> mappings) => Task.FromResult(new FileOperationResult(true, false, mappings.ToList()));
    }

    [Fact]
    public async Task UndoAndRedoRename()
    {
        var inner = new FakeOperations();
        var undo = new UndoService(inner);
        var ops = new UndoRecordingFileOperations(inner, undo);
        await ops.RenameAsync(null!, @"C:\d\a.txt", "b.txt");

        var (label, error) = await undo.UndoAsync(null!);
        Assert.Equal("名前の変更", label);
        Assert.Null(error);
        Assert.Equal(@"rename C:\d\b.txt -> a.txt", inner.Calls[^1]);
        Assert.False(undo.CanUndo);
        Assert.True(undo.CanRedo);

        await undo.RedoAsync(null!);
        Assert.Equal(@"rename C:\d\a.txt -> b.txt", inner.Calls[^1]);
        Assert.True(undo.CanUndo);
    }

    [Fact]
    public async Task UndoMoveReturnsToOriginalFolders()
    {
        var inner = new FakeOperations();
        var undo = new UndoService(inner);
        var ops = new UndoRecordingFileOperations(inner, undo);
        await ops.MoveAsync(null!, [@"C:\x\a.txt", @"C:\y\b.txt"], @"C:\dest");

        await undo.UndoAsync(null!);
        Assert.Contains(@"move C:\dest\a.txt -> C:\x", inner.Calls);
        Assert.Contains(@"move C:\dest\b.txt -> C:\y", inner.Calls);
    }

    [Fact]
    public async Task PermanentDeleteIsNotRecordedAndNewOperationClearsRedo()
    {
        var inner = new FakeOperations();
        var undo = new UndoService(inner);
        var ops = new UndoRecordingFileOperations(inner, undo);
        await ops.DeleteAsync(null!, [@"C:\d\a.txt"], permanent: true);
        Assert.False(undo.CanUndo);

        await ops.RenameAsync(null!, @"C:\d\a.txt", "b.txt");
        await undo.UndoAsync(null!);
        Assert.True(undo.CanRedo);
        await ops.RenameAsync(null!, @"C:\d\c.txt", "e.txt");
        Assert.False(undo.CanRedo);
    }

    [Fact]
    public void RecycleBinInfoRoundTrip()
    {
        var when = new DateTime(2026, 10, 19, 1, 2, 3, DateTimeKind.Utc);
        var info = RecycleBinInfo.TryParse(RecycleBinInfo.Build(@"C:\Users\x\新しいフォルダー", when, 1234));
        Assert.NotNull(info);
        Assert.Equal(@"C:\Users\x\新しいフォルダー", info.OriginalPath);
        Assert.Equal(when, info.DeletedUtc);
        Assert.Equal(1234, info.Size);
        Assert.Null(RecycleBinInfo.TryParse([1, 2, 3]));
    }
}
