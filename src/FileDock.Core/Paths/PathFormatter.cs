namespace FileDock.Core.Paths;

public static class PathFormatter
{
    /// <summary>複数パスは "\r\n" 区切り。末尾に改行は付けない。</summary>
    public static string Format(IReadOnlyList<string> paths, PathCopyFormat format)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return string.Join("\r\n", paths.Select(p => FormatOne(p, format)));
    }

    private static string FormatOne(string path, PathCopyFormat format) => format switch
    {
        PathCopyFormat.Quoted => "\"" + path + "\"",
        PathCopyFormat.ForwardSlash => path.Replace('\\', '/'),
        PathCopyFormat.NameOnly => NameOf(path),
        _ => path,
    };

    private static string NameOf(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (!string.IsNullOrEmpty(name) && !name.EndsWith(':')) return name;
        try
        {
            return PathUtil.GetDisplayName(path);
        }
        catch (Exception)
        {
            return path;
        }
    }
}
