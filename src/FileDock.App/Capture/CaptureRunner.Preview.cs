using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using FileDock.App.Services;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui のプレビュー用の状態（DESIGN 4.14 の確認用）:
/// select:名前|名前… = 最初のタブでその項目を選ぶ（複数選択の確認）、
/// previewpause = 再生を一時停止、previewrelease = 再生中のファイルを手放させ、名前を変えて戻せるか（ロックが外れたか）を出力する。
/// hoverplay:名前 = その項目にマウスを載せたときの ▶ を出す、playitem:名前 = 一覧の ▶ を押したのと同じ（選んで再生）、
/// previewseek:秒 = 再生位置を移す、waveclick:比 = 波形のその位置（0〜1）をクリック、pdfscroll:比 = PDF をその位置（0〜1）までスクロール、textscroll:比 = テキストをその位置（0〜1）までスクロール、textselect = テキストをすべて選択、mdmode:preview|source = Markdown の「プレビュー」「ソース」を押す、previewhide = プレビューを隠す、previewstate = プレビューの状態を出力する。
/// クイックルック（DESIGN 4.15）: qlspace = 一覧で Space を押したのと同じ、qlspace:filter = 絞り込みの入力欄で Space（開かないこと）、
/// previewspace = プレビュー パネルで Space（再生 / 一時停止）、qlkey:キー名 = クイックルックでそのキー（Right・Left・Space・Escape など）、
/// qlstate = クイックルックとプレビュー パネルの状態を出力する。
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
        if (state.StartsWith("textscroll:", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(state["textscroll:".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
                window.PreviewPanel.ScrollTextForCapture(fraction);
            await Task.Delay(300);
            return true;
        }
        if (state.StartsWith("mdmode:", StringComparison.OrdinalIgnoreCase))
        {
            window.PreviewPanel.SetMarkdownModeForCapture(!string.Equals(state["mdmode:".Length..], "source", StringComparison.OrdinalIgnoreCase));
            await Task.Delay(400);
            return true;
        }
        if (state.StartsWith("previewseek:", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(state["previewseek:".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                window.PreviewPanel.SeekForCapture(seconds);
            await Task.Delay(400);
            return true;
        }
        if (state.StartsWith("qlkey:", StringComparison.OrdinalIgnoreCase))
        {
            if (window.QuickLook is { } ql && Enum.TryParse<Key>(state["qlkey:".Length..], ignoreCase: true, out var key)) PressKey(ql, key);
            else Console.Error.WriteLine($"qlkey: クイックルックが開いていないか、キー名が不明です: {state}");
            await Task.Delay(900);
            return true;
        }
        switch (state.ToLowerInvariant())
        {
            case "qlspace":
                PressKey(view.List, Key.Space);
                await Task.Delay(1500);
                return true;
            case "qlspace:filter":
                PressKey(view.FilterBox, Key.Space);
                // 入力欄の Space は文字として入る（クイックルックは開かない）
                Console.Out.WriteLine($"qlspace:filter: 絞り込み = '{view.FilterBox.Text}'、クイックルック = {window.QuickLook?.IsOpen ?? false}");
                await Task.Delay(600);
                return true;
            case "previewspace":
                PressKey(window.PreviewPanel, Key.Space);
                await Task.Delay(400);
                return true;
            case "qlstate":
                var ql2 = window.QuickLook;
                var main = window.PreviewPanel;
                Console.Out.WriteLine($"qlstate: open={ql2?.IsOpen ?? false} item={ql2?.Item?.Name ?? "-"} selected={view.CurrentItem?.Name ?? "-"} "
                                      + $"qlPlaying={ql2?.Panel.IsPlaying ?? false} qlMedia={ql2?.Panel.MediaPath ?? "-"} qlWaveform={ql2?.Panel.HasWaveform ?? false} qlPdfPages={ql2?.Panel.RenderedPdfPages ?? 0} "
                                      + $"previewSuspended={main.Suspended} previewPlaying={main.IsPlaying} previewMedia={main.MediaPath ?? "-"}");
                return true;
            case "previewhide":
                window.HidePreviewForCapture();
                await Task.Delay(300);
                return true;
            case "textselect":
                window.PreviewPanel.SelectAllTextForCapture();
                await Task.Delay(200);
                return true;
            case "previewstate":
                var panel = window.PreviewPanel;
                Console.Out.WriteLine($"previewstate: playing={panel.IsPlaying} fallback={panel.IsFallbackPlayer} media={panel.MediaPath ?? "-"} waveform={panel.HasWaveform} pdfPages={panel.RenderedPdfPages} "
                                      + $"textLines={panel.TextLineCount} markdown={panel.MarkdownMode ?? "-"} thumbnail={panel.ThumbnailDescription} hubPlaying={MediaPlaybackHub.PlayingPath ?? "-"}");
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

    /// <summary>target にフォーカスがあるときにそのキーを押したのと同じ（PreviewKeyDown → KeyDown を target から流す）。</summary>
    private static void PressKey(UIElement target, Key key)
    {
        if (PresentationSource.FromVisual(target) is not { } source) return;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (preview.Handled) return;
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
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
