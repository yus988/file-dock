using System.Globalization;
using System.IO;
using FileDock.App.Services;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui のプレビュー用の状態（DESIGN 4.14 の確認用）:
/// select:名前|名前… = 最初のタブでその項目を選ぶ（複数選択の確認）、
/// previewpause = 再生を一時停止、previewrelease = 再生中のファイルを手放させ、名前を変えて戻せるか（ロックが外れたか）を出力する。
/// hoverplay:名前 = その項目にマウスを載せたときの ▶ を出す、playitem:名前 = 一覧の ▶ を押したのと同じ（選んで再生）、
/// previewseek:秒 = 再生位置を移す、waveclick:比 = 波形のその位置（0〜1）をクリック、pdfscroll:比 = PDF をその位置（0〜1）までスクロール、folderfreeze = フォルダの合計の途中経過で表示を止める、previewhide = プレビューを隠す、previewstate = プレビューの状態を出力する。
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
        if (state.StartsWith("hoverplay:", StringComparison.OrdinalIgnoreCase))
        {
            var item = view.ViewModel.Items.FirstOrDefault(i => string.Equals(i.Name, state["hoverplay:".Length..], StringComparison.OrdinalIgnoreCase));
            MediaPlaybackHub.SetForcedHover(item?.FullPath);
            await Task.Delay(200);
            return true;
        }
        if (state.StartsWith("playitem:", StringComparison.OrdinalIgnoreCase))
        {
            var item = view.ViewModel.Items.FirstOrDefault(i => string.Equals(i.Name, state["playitem:".Length..], StringComparison.OrdinalIgnoreCase));
            if (item is null) Console.Error.WriteLine($"playitem: 見つかりません: {state}");
            else MediaPlaybackHub.RequestPlay(view, item);
            await Task.Delay(800);
            return true;
        }
        if (state.StartsWith("waveclick:", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(state["waveclick:".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
                window.PreviewPanel.ClickWaveformForCapture(fraction);
            await Task.Delay(600);
            return true;
        }
        if (state.StartsWith("pdfscroll:", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(state["pdfscroll:".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
                window.PreviewPanel.ScrollPdfForCapture(fraction);
            await Task.Delay(1200);
            return true;
        }
        if (state.StartsWith("previewseek:", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(state["previewseek:".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                window.PreviewPanel.SeekForCapture(seconds);
            await Task.Delay(400);
            return true;
        }
        switch (state.ToLowerInvariant())
        {
            case "previewhide":
                window.HidePreviewForCapture();
                await Task.Delay(300);
                return true;
            case "folderfreeze":
                window.PreviewPanel.FreezeFolderProgressForCapture = true;
                return true;
            case "previewstate":
                var panel = window.PreviewPanel;
                Console.Out.WriteLine($"previewstate: playing={panel.IsPlaying} media={panel.MediaPath ?? "-"} waveform={panel.HasWaveform} pdfPages={panel.RenderedPdfPages} hubPlaying={MediaPlaybackHub.PlayingPath ?? "-"}");
                return true;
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
