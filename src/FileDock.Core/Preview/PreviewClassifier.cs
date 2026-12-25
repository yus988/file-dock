namespace FileDock.Core.Preview;

/// <summary>プレビュー パネルでの表示の種類（DESIGN 4.14）。</summary>
public enum PreviewKind
{
    /// <summary>シェルのサムネイル（取れなければ大きなアイコン）。</summary>
    Other,
    Image,
    Video,
    Audio,
    Text,
    /// <summary>PDF（ページを描画する）。</summary>
    Pdf,
    /// <summary>3D モデル（STL・OBJ・3MF・STEP・IGES。回して見る）。</summary>
    Model3D,
    /// <summary>2 次元の図面（DXF。動かして・拡大して見る）。</summary>
    Drawing,
}

/// <summary>拡張子・中身の先頭からプレビューの種類を決める。</summary>
public static class PreviewClassifier
{
    private static readonly HashSet<string> ImageExtensions = Set(
        "jpg", "jpeg", "jpe", "jfif", "png", "gif", "bmp", "dib", "tif", "tiff", "ico", "webp", "heic", "heif", "avif", "jxr", "wdp");

    private static readonly HashSet<string> VideoExtensions = Set(
        "mp4", "m4v", "mov", "wmv", "avi", "mkv", "mpg", "mpeg", "m2ts", "mts", "webm", "3gp", "3g2", "asf", "flv");

    private static readonly HashSet<string> AudioExtensions = Set(
        "mp3", "wav", "m4a", "aac", "wma", "flac", "ogg", "oga", "opus", "aif", "aiff", "mid", "midi");

    private static readonly HashSet<string> TextExtensions = Set(
        "txt", "text", "md", "markdown", "csv", "tsv", "json", "jsonc", "xml", "xaml", "yaml", "yml", "toml", "ini", "cfg", "conf",
        "log", "cs", "csproj", "props", "targets", "sln", "cpp", "cc", "cxx", "c", "h", "hpp", "hh", "py", "js", "mjs", "cjs", "tsx",
        "jsx", "html", "htm", "css", "scss", "less", "ps1", "psm1", "psd1", "bat", "cmd", "sh", "bash", "zsh", "rs", "go", "java", "kt",
        "swift", "rb", "php", "lua", "sql", "r", "m", "vb", "fs", "gitignore", "gitattributes", "editorconfig", "env", "svg", "srt", "vtt",
        "tex", "rst", "adoc", "gradle", "cmake", "mk", "makefile", "dockerfile", "reg", "inf", "nfo", "diff", "patch", "ino", "kicad_sch",
        "kicad_pcb", "kicad_pro", "hlsl", "glsl", "shader", "uxml", "uss", "asmdef", "meta", "unity", "prefab");

    // 中身を見るまでもなくテキストではないもの（サムネイルを出す）
    private static readonly HashSet<string> BinaryExtensions = Set(
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "psd", "ai", "fbx", "zip", "7z", "rar", "gz", "exe", "dll",
        "msi", "iso", "lnk", "url", "db", "sqlite", "bin", "dat", "ttf", "otf", "woff", "woff2", "blend");

    // 3D モデル（回して見る）。".obj" は C / C++ のオブジェクト ファイル（バイナリ）とも重なるので中身で分ける（Classify）
    private static readonly HashSet<string> Model3DExtensions = Set("stl", "3mf", "step", "stp", "iges", "igs");

    /// <summary>拡張子で決まれば種類を返す。決まらなければ null（中身の先頭を LooksLikeText で調べる）。</summary>
    public static PreviewKind? FromExtension(string path)
    {
        var ext = ExtensionOf(path);
        if (ext.Length == 0) return null;
        if (ImageExtensions.Contains(ext)) return PreviewKind.Image;
        if (VideoExtensions.Contains(ext)) return PreviewKind.Video;
        if (AudioExtensions.Contains(ext)) return PreviewKind.Audio;
        if (TextExtensions.Contains(ext)) return PreviewKind.Text;
        if (ext == "pdf") return PreviewKind.Pdf;
        if (Model3DExtensions.Contains(ext)) return PreviewKind.Model3D;
        if (ext == "dxf") return PreviewKind.Drawing;
        if (BinaryExtensions.Contains(ext)) return PreviewKind.Other;
        return null;
    }

    /// <summary>
    /// 拡張子で決まらないものは中身の先頭で決める。".ts" は TypeScript と MPEG-TS の両方があるので中身で分ける。
    /// </summary>
    public static PreviewKind Classify(string path, ReadOnlySpan<byte> head)
    {
        if (FromExtension(path) is { } kind) return kind;
        // Wavefront OBJ はテキスト。バイナリなら C / C++ のオブジェクト ファイル
        if (ExtensionOf(path) == "obj") return LooksLikeText(head) ? PreviewKind.Model3D : PreviewKind.Other;
        if (LooksLikeText(head)) return PreviewKind.Text;
        return ExtensionOf(path) == "ts" ? PreviewKind.Video : PreviewKind.Other;
    }

    public static bool IsMedia(PreviewKind kind) => kind is PreviewKind.Video or PreviewKind.Audio;

    /// <summary>
    /// 中身の先頭がテキストらしいか。BOM があればテキスト。NUL を含めばバイナリ。
    /// それ以外は制御文字（タブ・改行・ESC 以外）が 2% 未満ならテキストとみなす。
    /// </summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> head)
    {
        if (head.IsEmpty) return true;
        if (TextPreviewDecoder.DetectBom(head) is not null) return true;
        var control = 0;
        foreach (var b in head)
        {
            if (b == 0) return false;
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0D or 0x0C or 0x1B)) control++;
        }
        return control * 50 < head.Length;
    }

    /// <summary>3D ビューアーで開ける拡張子か（.obj は中身を見ないので C / C++ のオブジェクト ファイルも含む）。</summary>
    public static bool IsModel3DExtension(string path)
    {
        var ext = ExtensionOf(path);
        return ext == "obj" || Model3DExtensions.Contains(ext);
    }

    /// <summary>単体のビューアーで開ける 2 次元の図面（DXF）か。</summary>
    public static bool IsDrawingExtension(string path) => ExtensionOf(path) == "dxf";

    /// <summary>Markdown（.md .markdown）か。プレビューで「プレビュー | ソース」を切り替えられる。</summary>
    public static bool IsMarkdown(string path) => ExtensionOf(path) is "md" or "markdown";

    internal static string ExtensionOf(string path)
    {
        var name = Path.GetFileName(path);
        var dot = name.LastIndexOf('.');
        // ".gitignore" のような名前全体が拡張子のもの、"Makefile" "Dockerfile" のような拡張子なしも見る
        if (dot < 0) return name.ToLowerInvariant() is "makefile" or "dockerfile" ? name.ToLowerInvariant() : string.Empty;
        return name[(dot + 1)..].ToLowerInvariant();
    }

    private static HashSet<string> Set(params string[] items) => new(items, StringComparer.OrdinalIgnoreCase);
}
