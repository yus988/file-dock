using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FileDock.Documents.Conversion;

/// <summary>
/// 変換結果のキャッシュ。名前は元のファイルのパス・大きさ・更新日時のハッシュと、変換に使ったプログラム。
/// 文書の中身の写しなので、長く残さない: 合計が上限（既定 500 MB）を超えたら古い順に、30 日使わなければ消す。
/// </summary>
internal sealed class ConversionCache(string directory, long maxBytes = 500L * 1024 * 1024, TimeSpan? maxAge = null)
{
    // 変換のしかたを変えたら上げる（前の結果を使わない）
    private const string Version = "1";
    private readonly TimeSpan _maxAge = maxAge ?? TimeSpan.FromDays(30);

    public string Directory { get; } = directory;

    public static string KeyFor(string path, ConversionTarget target)
    {
        var info = new FileInfo(path);
        var text = string.Create(CultureInfo.InvariantCulture,
            $"{Version}|{Path.GetFullPath(path).ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{target}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..40];
    }

    public string PathFor(string key, string engineId, ConversionTarget target) =>
        Path.Combine(Directory, $"{key}.{engineId}{(target == ConversionTarget.Pdf ? ".pdf" : ".xlsx")}");

    public string? TryGet(string key, string engineId, ConversionTarget target)
    {
        var path = PathFor(key, engineId, target);
        if (!File.Exists(path)) return null;
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ほかで読んでいる: 日時は次の機会に
        }
        return path;
    }

    public string Put(string key, string engineId, ConversionTarget target, string completedFile)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(key, engineId, target);
        File.Move(completedFile, path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        Trim(keep: path);
        return path;
    }

    public void Trim(string? keep = null)
    {
        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(Directory).GetFiles("*.*").Where(f => f.Extension is ".pdf" or ".xlsx").ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        var total = files.Sum(f => f.Length);
        var oldest = DateTime.UtcNow - _maxAge;
        foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= maxBytes && file.LastWriteTimeUtc >= oldest) break;
            if (keep is not null && string.Equals(file.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var length = file.Length;
                file.Delete();
                total -= length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 表示中のもの: 次の機会に
            }
        }
    }
}
