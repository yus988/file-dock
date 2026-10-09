namespace FileDock.Core.Models;

/// <summary>ある時点のファイル / フォルダ 1 件のスナップショット（一覧したフォルダの直下の子）。</summary>
public sealed record FileEntry(
    string FullPath,
    string Name,
    bool IsDirectory,
    long Size,
    DateTime LastWriteTime,
    DateTime CreationTime,
    FileAttributes Attributes)
{
    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;
    public bool IsSystem => (Attributes & FileAttributes.System) != 0;
    public string Extension => IsDirectory ? string.Empty : Path.GetExtension(Name);
}
