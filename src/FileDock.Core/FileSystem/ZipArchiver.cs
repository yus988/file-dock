using System.IO.Compression;

namespace FileDock.Core.FileSystem;

/// <summary>右クリックの「ZIP に圧縮」（DESIGN 4.6.3）。エクスプローラーの「ZIP ファイルに圧縮する」と同じ名前・中身にする。</summary>
public static class ZipArchiver
{
    /// <summary>
    /// 作る ZIP のパス: 先頭の項目の名前（ファイルは拡張子を除く）+ .zip を folder に。重なれば「名前 (2).zip」（エクスプローラーと同じ）。
    /// </summary>
    public static string ChooseName(string folder, IReadOnlyList<string> sources)
    {
        if (sources.Count == 0) throw new ArgumentException("圧縮する項目がありません", nameof(sources));
        var first = Path.TrimEndingDirectorySeparator(sources[0]);
        var name = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        if (string.IsNullOrEmpty(name)) name = "圧縮";
        var path = Path.Combine(folder, name + ".zip");
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
            path = Path.Combine(folder, $"{name} ({n}).zip");
        return path;
    }

    /// <summary>
    /// sources（ファイル・フォルダー）を zipPath に圧縮する。フォルダーは中身ごと（空のフォルダーも入れる）、項目は名前で最上位に置く。
    /// zipPath が既にあれば IOException（上書きしない）。途中で失敗・取り消したら作りかけの ZIP を消す。
    /// </summary>
    public static void Create(string zipPath, IReadOnlyList<string> sources, CancellationToken cancellationToken = default)
    {
        // 開くのに失敗したときは消さない（既にある別のファイルを消してしまうため）
        var stream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var source in sources)
            {
                var full = Path.TrimEndingDirectorySeparator(source);
                var name = Path.GetFileName(full);
                if (Directory.Exists(full)) AddDirectory(archive, full, name, cancellationToken);
                else if (File.Exists(full)) AddFile(archive, full, name);
                else throw new FileNotFoundException("見つかりません", full);
            }
        }
        catch
        {
            stream.Dispose(); // ZipArchive を作る前に失敗したときも閉じてから消す
            try { File.Delete(zipPath); } catch { /* 消せなくても元の例外を返す */ }
            throw;
        }
        finally
        {
            stream.Dispose();
        }
    }

    private static void AddDirectory(ZipArchive archive, string directory, string entryPrefix, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var children = Directory.EnumerateFileSystemEntries(directory).ToList();
        if (children.Count == 0)
        {
            archive.CreateEntry(entryPrefix + "/");
            return;
        }
        foreach (var child in children)
        {
            var entry = entryPrefix + "/" + Path.GetFileName(child);
            // ジャンクション・シンボリックリンクのフォルダーはたどらない（外の中身や循環を拾わない）
            var attributes = File.GetAttributes(child);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                if ((attributes & FileAttributes.ReparsePoint) == 0) AddDirectory(archive, child, entry, cancellationToken);
            }
            else
            {
                AddFile(archive, child, entry);
            }
        }
    }

    private static void AddFile(ZipArchive archive, string file, string entryName)
        => archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
}
