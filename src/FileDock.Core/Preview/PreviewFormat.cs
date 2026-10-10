using System.Globalization;
using FileDock.Core.Text;

namespace FileDock.Core.Preview;

/// <summary>フォルダの中身の数（上限で打ち切ったら Truncated）。</summary>
public sealed record FolderCounts(int Folders, int Files, bool Truncated);

/// <summary>プレビュー パネルの表示用の文字列と、フォルダの数え上げ。</summary>
public static class PreviewFormat
{
    /// <summary>再生位置・長さ（"0:05"、"12:34"、"1:02:03"）。</summary>
    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.Zero || double.IsNaN(t.TotalSeconds)) t = TimeSpan.Zero;
        var total = (long)Math.Floor(t.TotalSeconds);
        var h = total / 3600;
        var m = total / 60 % 60;
        var s = total % 60;
        return h > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", h, m, s)
            : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", m, s);
    }

    /// <summary>"1.2 MB（1,234,567 バイト）"。1 KB 未満はバイト数だけ。</summary>
    public static string Size(long bytes)
    {
        var exact = bytes.ToString("N0", CultureInfo.InvariantCulture) + " バイト";
        return bytes < 1024 ? exact : $"{SizeFormatter.FormatShort(bytes)}（{exact}）";
    }

    /// <summary>"1920 × 1080 ピクセル"。</summary>
    public static string Pixels(int width, int height) =>
        string.Format(CultureInfo.InvariantCulture, "{0:N0} × {1:N0} ピクセル", width, height);

    /// <summary>"フォルダー 3 個、ファイル 12 個"（打ち切ったら「以上」）。</summary>
    public static string Counts(FolderCounts c)
    {
        if (c.Folders == 0 && c.Files == 0) return c.Truncated ? "数えられませんでした" : "空のフォルダー";
        var suffix = c.Truncated ? " 以上" : string.Empty;
        var parts = new List<string>();
        if (c.Folders > 0) parts.Add(string.Format(CultureInfo.InvariantCulture, "フォルダー {0:N0} 個", c.Folders));
        if (c.Files > 0) parts.Add(string.Format(CultureInfo.InvariantCulture, "ファイル {0:N0} 個", c.Files));
        return string.Join("、", parts) + suffix;
    }

    /// <summary>
    /// フォルダ直下の数を数える（limit 件で打ち切り）。隠し・システム属性の項目は includeHidden=false なら数えない。
    /// アクセスできなければ (0, 0, Truncated=true)。
    /// </summary>
    public static FolderCounts CountFolder(string path, int limit, bool includeHidden, CancellationToken cancellationToken = default)
    {
        var folders = 0;
        var files = 0;
        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                AttributesToSkip = includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
                ReturnSpecialDirectories = false,
            };
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((info.Attributes & FileAttributes.Directory) != 0) folders++;
                else files++;
                if (folders + files >= limit) return new FolderCounts(folders, files, true);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new FolderCounts(folders, files, true);
        }
        return new FolderCounts(folders, files, false);
    }

    /// <summary>
    /// ファイルパスの file: URI（動画・音声の再生用）。new Uri(path) はファイル名の "%41" などを
    /// 文字に戻してしまう（pct%41.wav → pctA.wav）ので、各部分を自分でエスケープして作る。
    /// </summary>
    public static Uri FileUri(string path)
    {
        var full = path.Replace('/', '\\');
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // UNC: \\server\share\... → file://server/share/...
            var parts = full[2..].Split('\\');
            var host = parts[0];
            return new Uri("file://" + host + "/" + string.Join('/', parts.Skip(1).Select(Uri.EscapeDataString)));
        }
        var segments = full.Split('\\');
        // 先頭はドライブ（"C:"）。コロンはエスケープしない
        return new Uri("file:///" + segments[0] + "/" + string.Join('/', segments.Skip(1).Select(Uri.EscapeDataString)));
    }
}
