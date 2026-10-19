using System.Text;

namespace FileDock.Core.FileSystem;

/// <summary>
/// ごみ箱の情報ファイル（&lt;ドライブ&gt;:\$Recycle.Bin\&lt;SID&gt;\$Ixxxxxx）の中身。中身の実体は同じ名前の $Rxxxxxx。
/// 形式: 版（Int64。1 = Vista〜8.1、2 = Windows 10 以降）、元のサイズ（Int64）、削除日時（FILETIME）、
/// 版 1 は元のパス（UTF-16、260 文字の固定長）、版 2 はパスの文字数（Int32。末尾の NUL を含む）+ 元のパス。
/// </summary>
public sealed record RecycleBinInfo(string OriginalPath, DateTime DeletedUtc, long Size)
{
    public static RecycleBinInfo? TryParse(byte[] data)
    {
        try
        {
            if (data.Length < 24) return null;
            var version = BitConverter.ToInt64(data, 0);
            var size = BitConverter.ToInt64(data, 8);
            var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 16));
            string path;
            if (version == 1)
            {
                var length = Math.Min(data.Length - 24, 520);
                path = Encoding.Unicode.GetString(data, 24, length);
            }
            else if (version == 2)
            {
                if (data.Length < 28) return null;
                var chars = BitConverter.ToInt32(data, 24);
                if (chars <= 0 || 28 + (long)chars * 2 > data.Length) return null;
                path = Encoding.Unicode.GetString(data, 28, chars * 2);
            }
            else
            {
                return null;
            }
            var nul = path.IndexOf('\0');
            if (nul >= 0) path = path[..nul];
            return path.Length == 0 ? null : new RecycleBinInfo(path, deleted, size);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>テスト用: 版 2 の情報ファイルの中身を作る。</summary>
    public static byte[] Build(string originalPath, DateTime deletedUtc, long size)
    {
        var path = Encoding.Unicode.GetBytes(originalPath + "\0");
        var data = new byte[28 + path.Length];
        BitConverter.GetBytes(2L).CopyTo(data, 0);
        BitConverter.GetBytes(size).CopyTo(data, 8);
        BitConverter.GetBytes(deletedUtc.ToFileTimeUtc()).CopyTo(data, 16);
        BitConverter.GetBytes(path.Length / 2).CopyTo(data, 24);
        path.CopyTo(data, 28);
        return data;
    }
}
