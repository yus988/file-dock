namespace FileDock.Core.Paths;

/// <summary>移動先。入力がファイルを指していた場合 FolderPath は親フォルダ、ItemToSelect はそのファイル。</summary>
public sealed record PathTarget(string FolderPath, string? ItemToSelect);

public enum PathCopyFormat
{
    /// <summary>C:\foo\bar.txt</summary>
    Plain,
    /// <summary>"C:\foo\bar.txt"</summary>
    Quoted,
    /// <summary>C:/foo/bar.txt</summary>
    ForwardSlash,
    /// <summary>bar.txt</summary>
    NameOnly,
}
