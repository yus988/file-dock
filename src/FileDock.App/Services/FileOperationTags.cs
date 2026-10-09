using FileDock.Core.Tags;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>IFileOperations の結果（Mappings）をタグ DB に伝え、タグを移動・コピー先へ追従させる。</summary>
public static class FileOperationTags
{
    public static void Follow(ITagStore store, FileOperationResult result)
    {
        foreach (var m in result.Mappings)
        {
            if (m.DestinationPath is null) continue;
            try
            {
                switch (m.Kind)
                {
                    case FileOperationKind.Move:
                    case FileOperationKind.Rename:
                        store.NotifyMoved(m.SourcePath, m.DestinationPath);
                        break;
                    case FileOperationKind.Copy:
                        store.NotifyCopied(m.SourcePath, m.DestinationPath);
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
