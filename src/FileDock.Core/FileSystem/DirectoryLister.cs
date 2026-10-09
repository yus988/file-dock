using FileDock.Core.Models;

namespace FileDock.Core.FileSystem;

/// <summary>直下の子の列挙。列挙はスレッドプールで行う（UI スレッドを止めない）。スレッドセーフ。</summary>
public sealed class DirectoryLister : IDirectoryLister
{
    private static readonly EnumerationOptions ChildOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    // IgnoreInaccessible=true だとフォルダ自体の「アクセス拒否」も黙って空になるため、
    // 最初の 1 件だけこちらで読んで、フォルダ自体の失敗は例外として表に出す。
    private static readonly EnumerationOptions ProbeOptions = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    public Task<IReadOnlyList<FileEntry>> ListAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folderPath);
        return Task.Run(() => List(folderPath, cancellationToken), cancellationToken);
    }

    public FileEntry? TryGetEntry(string fullPath)
    {
        try
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            var dir = new DirectoryInfo(fullPath);
            if (dir.Exists) return ToEntry(dir);
            var file = new FileInfo(fullPath);
            return file.Exists ? ToEntry(file) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IReadOnlyList<FileEntry> List(string folderPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dir = new DirectoryInfo(folderPath);
        if (!dir.Exists) throw new DirectoryNotFoundException($"フォルダが見つかりません: {folderPath}");

        using (var probe = dir.EnumerateFileSystemInfos("*", ProbeOptions).GetEnumerator())
        {
            probe.MoveNext();
        }

        var result = new List<FileEntry>();
        var n = 0;
        foreach (var info in dir.EnumerateFileSystemInfos("*", ChildOptions))
        {
            if ((++n & 0xFF) == 0) ct.ThrowIfCancellationRequested();
            try
            {
                result.Add(ToEntry(info));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 列挙中に消えた等、個々の子の失敗は飛ばす
            }
        }
        ct.ThrowIfCancellationRequested();
        return result;
    }

    internal static FileEntry ToEntry(FileSystemInfo info)
    {
        var attributes = info.Attributes;
        var isDirectory = (attributes & FileAttributes.Directory) != 0;
        var size = !isDirectory && info is FileInfo f ? f.Length : 0;
        return new FileEntry(info.FullName, info.Name, isDirectory, size, info.LastWriteTime, info.CreationTime, attributes);
    }
}
