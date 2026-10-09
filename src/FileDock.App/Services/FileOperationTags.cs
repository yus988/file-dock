using System.IO;
using FileDock.Core.Tags;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>IFileOperations の結果（Mappings）をタグ DB に伝え、タグを移動・コピー先へ追従させる。</summary>
public static class FileOperationTags
{
    /// <summary>
    /// コピー・移動の前に呼ぶ。転送先に同名のファイルが既にある元の項目の、転送先パス（上書きされうるもの）。
    /// 「ファイルを置き換える」を選ばれたとき、置き換えられたファイルのタグを残さないために使う。
    /// </summary>
    public static HashSet<string> ExistingDestinations(IEnumerable<string> sources, string destinationFolder)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sources)
        {
            try
            {
                var dest = Path.Combine(destinationFolder, Path.GetFileName(Path.TrimEndingDirectorySeparator(s)));
                if (File.Exists(dest)) set.Add(Path.GetFullPath(dest));
            }
            catch (Exception)
            {
                // 解釈できないパスは対象外
            }
        }
        return set;
    }

    public static void Follow(ITagStore store, FileOperationResult result, IReadOnlySet<string>? existingDestinations = null)
    {
        foreach (var m in result.Mappings)
        {
            if (m.DestinationPath is null) continue;
            try
            {
                var replaces = existingDestinations is not null && existingDestinations.Contains(Path.GetFullPath(m.DestinationPath));
                switch (m.Kind)
                {
                    case FileOperationKind.Move:
                    case FileOperationKind.Rename:
                        store.NotifyMoved(m.SourcePath, m.DestinationPath, replaces);
                        break;
                    case FileOperationKind.Copy:
                        store.NotifyCopied(m.SourcePath, m.DestinationPath, replaces);
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error($"タグの追従に失敗: {m.SourcePath} → {m.DestinationPath}", ex);
            }
        }
    }
}
