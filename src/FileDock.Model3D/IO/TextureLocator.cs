using System.IO;

namespace FileDock.Model3D.IO;

/// <summary>
/// 3D モデルが指す画像のファイルを探す。モデルのファイルは他人が作ったものなので、書いてあるパスをそのまま開かない:
/// ネットワークの場所（\\サーバー\…）やデバイスの名前は見ない（プレビューしただけで外のサーバーへつなぎに行かないように）。
/// 探す順は、書いてある相対パス → モデルと同じフォルダ・よくある画像のフォルダの中の同じ名前 → このPC のドライブの絶対パス。
/// </summary>
public static class TextureLocator
{
    private static readonly string[] ImageFolders =
        ["", "textures", "texture", "tex", "images", "image", "maps", "materials", "../textures", "../texture", "../images", "../materials"];

    /// <param name="modelPath">モデルのファイル（絶対パス）。</param>
    /// <param name="candidates">ファイルに書いてあるパス（相対・絶対。先のものを優先）。</param>
    /// <returns>見つかったファイルの絶対パス。無ければ null。</returns>
    public static string? Find(string modelPath, params string?[] candidates)
    {
        if (Path.GetDirectoryName(modelPath) is not { Length: > 0 } folder) return null;
        var names = new List<string>();
        foreach (var candidate in candidates)
        {
            if (Clean(candidate) is { } c) names.Add(c);
        }
        foreach (var c in names)
        {
            if (!IsRooted(c) && Existing(folder, c) is { } found) return found;
        }
        var embedded = Path.GetFileNameWithoutExtension(modelPath) + ".fbm";
        foreach (var c in names)
        {
            var file = c[(c.LastIndexOf('/') + 1)..];
            if (file.Length == 0) continue;
            foreach (var sub in ImageFolders)
            {
                if (Existing(folder, sub.Length == 0 ? file : sub + "/" + file) is { } found) return found;
            }
            if (Existing(folder, embedded + "/" + file) is { } inFbm) return inFbm;
        }
        foreach (var c in names)
        {
            // C:/… だけ（C:… のような相対や \\… は見ない）
            if (c.Length > 3 && char.IsAsciiLetter(c[0]) && c[1] == ':' && c[2] == '/' && c.IndexOf(':', 2) < 0 && IsLocalDrive(c[0]) && File.Exists(c))
                return Path.GetFullPath(c);
        }
        return null;
    }

    private static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var c = path.Trim().Trim('"').Replace('\\', '/');
        return c.Length == 0 || c.Length > 1024 || c.IndexOfAny(['\0', '\r', '\n', '*', '?', '|', '<', '>']) >= 0 ? null : c;
    }

    private static bool IsRooted(string c) => c[0] == '/' || c.Contains(':');

    private static string? Existing(string folder, string relative)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, relative));
            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsLocalDrive(char letter)
    {
        try
        {
            return new DriveInfo(letter.ToString()).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return false;
        }
    }
}
