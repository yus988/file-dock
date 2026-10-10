using System.IO;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui のプレビュー用の状態（DESIGN 4.14 の確認用）:
/// select:名前|名前… = 最初のタブでその項目を選ぶ（複数選択の確認）、
/// previewpause = 再生を一時停止、previewrelease = 再生中のファイルを手放させ、名前を変えて戻せるか（ロックが外れたか）を出力する。
/// </summary>
public static partial class CaptureRunner
{
    private static async Task<bool> TryApplyPreviewUiState(MainWindow window, FolderView view, string state)
    {
        if (state.StartsWith("select:", StringComparison.OrdinalIgnoreCase))
        {
            view.SelectByNames(state["select:".Length..].Split('|', StringSplitOptions.RemoveEmptyEntries));
            await Task.Delay(400);
            return true;
        }
        switch (state.ToLowerInvariant())
        {
            case "previewpause":
                window.PreviewPanel.PausePlayback();
                await Task.Delay(300);
                return true;
            case "previewrelease":
                await CheckRelease(window);
                return true;
            default:
                return false;
        }
    }

    private static async Task CheckRelease(MainWindow window)
    {
        var panel = window.PreviewPanel;
        if (panel.MediaPath is not { } path)
        {
            Console.Error.WriteLine("previewrelease: 再生中のファイルがありません");
            return;
        }
        // 手放す前: 名前を変えられないことが多い（再生エンジンが開いている）
        Console.Out.WriteLine($"previewrelease: 手放す前の名前変更 = {(TryRenameAndBack(path) ? "成功" : "失敗（使用中）")}");
        var released = window.Services.ReleaseFileLocks([path]);
        await Task.Delay(250);
        Console.Out.WriteLine($"previewrelease: 手放した = {released}、手放した後の名前変更 = {(TryRenameAndBack(path) ? "成功" : "失敗（使用中）")}");
    }

    private static bool TryRenameAndBack(string path)
    {
        var temp = path + ".renamed-check";
        try
        {
            File.Move(path, temp);
            File.Move(temp, path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
