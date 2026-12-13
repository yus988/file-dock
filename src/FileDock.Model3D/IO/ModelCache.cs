using System.IO;

namespace FileDock.Model3D.IO;

/// <summary>
/// STEP・IGES の変換結果のキャッシュ（既定は %LOCALAPPDATA%\FileDock\model-cache\）。名前は元のファイルのパス・大きさ・更新日時のハッシュ。
/// 合計が上限（既定 1 GB）を超えたら、使った日時（キャッシュから出すたびに更新日時を今にする）の古い順に消す。
/// </summary>
public sealed class ModelCache
{
    public const long DefaultMaxBytes = 1L << 30;
    private const string Extension = ".fdmesh";

    public ModelCache(string? directory = null, long maxBytes = DefaultMaxBytes)
    {
        Directory = directory ?? DefaultDirectory;
        MaxBytes = maxBytes;
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileDock", "model-cache");

    public string Directory { get; }

    public long MaxBytes { get; }

    public string PathFor(string key) => Path.Combine(Directory, key + Extension);

    public string? TryGet(string key)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 別のプロセスが読んでいる: 日時は次の機会に
        }
        return path;
    }

    /// <summary>書き終えたファイルをキャッシュに入れ（移動）、上限を超えたら古いものを消す。キャッシュの中のパスを返す。</summary>
    public string Put(string key, string completedFile)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(key);
        File.Move(completedFile, path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        Trim(keep: path);
        return path;
    }

    /// <summary>合計が上限を超えていたら、古い順に消す（keep は消さない）。</summary>
    public void Trim(string? keep = null)
    {
        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(Directory).GetFiles("*" + Extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        var total = files.Sum(f => f.Length);
        if (total <= MaxBytes) return;
        foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= MaxBytes) break;
            if (keep is not null && string.Equals(f.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var length = f.Length;
                f.Delete();
                total -= length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 読んでいる途中のもの: 次の機会に
            }
        }
    }
}
