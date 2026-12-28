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
/// 3D モデル: model3d:パス[:方位角:仰角] = そのファイルを選んでプレビューに出し（読み終わるまで待つ）、向きを決めて描き終わるまで待ち、状態を出力する。
/// drawing:パス[|倍率:横:縦] = その DXF を選んでプレビューに出し、全体を収めた倍率 × 倍率で、全体の中の (横, 縦)（0〜1、左下が 0）を中央にして、描き終わるまで待つ。
/// doc:パス = その文書を選んでプレビューに出し、変換と描画が終わるまで待って状態を出力する。page:番号・page:next・page:prev = ページを送る、
/// pagezoom:倍率|width|page|auto = ページの大きさ、pagelist:on|off = ページの一覧、pagebutton = 「ページを表示」を押す、mode:first|second = 上端の切り替え。
/// 頭に ql を付けると（qlpage・qlpagezoom・qlpagelist）クイックルックの側。
/// model3dperf = 出している 3D モデルを 1280x800 で描く時間を測って出力する。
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
        if (state.StartsWith("model3d:", StringComparison.OrdinalIgnoreCase))
        {
            await ShowModelForCapture(window, view, state["model3d:".Length..]);
            return true;
        }
        if (state.StartsWith("drawing:", StringComparison.OrdinalIgnoreCase))
        {
            await ShowDrawingForCapture(window, view, state["drawing:".Length..]);
            return true;
        }
        if (await TryApplyDocumentUiState(window, view, state)) return true;
        switch (state.ToLowerInvariant())
        {
            case "model3dperf":
                MeasureModelForCapture(window);
                return true;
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

    private static async Task ShowModelForCapture(MainWindow window, FolderView view, string spec)
    {
        // 末尾の 2 つが数なら方位角・仰角（パスの "C:" の ":" と区別するため後ろから見る）
        float? azimuth = null, elevation = null;
        var parts = spec.Split(':');
        if (parts.Length >= 3
            && float.TryParse(parts[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var az)
            && float.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var el))
        {
            azimuth = az;
            elevation = el;
            spec = string.Join(':', parts[..^2]);
        }
        var path = Path.GetFullPath(spec);
        var folder = Path.GetDirectoryName(path)!;
        if (!string.Equals(view.ViewModel.CurrentPath?.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            await view.NavigateTo(folder);
        await Task.Delay(300);
        view.SelectByNames([Path.GetFileName(path)]);
        var panel = window.PreviewPanel;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(200);
        while (sw.Elapsed < TimeSpan.FromSeconds(60) && panel.ModelState is "loading" or "-") await Task.Delay(50);
        var loadMs = sw.ElapsedMilliseconds;
        if (panel.ModelView is { } model && panel.ModelState == "shown")
        {
            if (azimuth is { } a && elevation is { } e) model.SetView(a, e);
            await Task.Delay(100);
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (wait.Elapsed < TimeSpan.FromSeconds(10) && !model.IsRenderIdle) await Task.Delay(30);
            var m = model.Model!;
            Console.Out.WriteLine(FormattableString.Invariant(
                $"model3d: shown {Path.GetFileName(path)} tris={m.Mesh.TriangleCount:N0} verts={m.Mesh.VertexCount:N0} edges={m.Mesh.EdgeCount:N0} parts={m.PartCount} read={m.ReadTime.TotalMilliseconds:0}ms prepare={m.PrepareTime.TotalMilliseconds:0}ms untilShown~{loadMs}ms render={model.LastRenderDescription}"));
        }
        else
        {
            Console.Out.WriteLine($"model3d: {panel.ModelState} {Path.GetFileName(path)}（{loadMs} ms）");
        }
    }

    private static async Task ShowDrawingForCapture(MainWindow window, FolderView view, string spec)
    {
        var parts = spec.Split('|');
        var path = Path.GetFullPath(parts[0]);
        var folder = Path.GetDirectoryName(path)!;
        if (!string.Equals(view.ViewModel.CurrentPath?.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            await view.NavigateTo(folder);
        await Task.Delay(300);
        view.SelectByNames([Path.GetFileName(path)]);
        var panel = window.PreviewPanel;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(200);
        while (sw.Elapsed < TimeSpan.FromSeconds(60) && panel.DrawingState is "loading" or "-") await Task.Delay(50);
        if (panel.DrawingView is not { } drawing || panel.DrawingState != "shown")
        {
            Console.Out.WriteLine($"drawing: {panel.DrawingState} {Path.GetFileName(path)}");
            return;
        }
        if (parts.Length > 1 && parts[1].Split(':') is { Length: 3 } v
            && double.TryParse(v[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var factor)
            && double.TryParse(v[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var fx)
            && double.TryParse(v[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var fy))
            drawing.SetViewForCapture(factor, fx, fy);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromSeconds(10) && !drawing.IsRenderIdle) await Task.Delay(30);
        Console.Out.WriteLine($"drawing: shown {Path.GetFileName(path)} entities={drawing.Drawing!.EntityCount} render={drawing.LastRenderDescription}");
    }

    private static void MeasureModelForCapture(MainWindow window)
    {
        if (window.PreviewPanel.ModelView?.Model is not { } model)
        {
            Console.Error.WriteLine("model3dperf: 3D モデルを出していません");
            return;
        }
        var camera = window.PreviewPanel.ModelView.Camera;
        var mesh = model.Mesh;
        var cam = camera.Fit(mesh, 1280 / 800.0);
        var style = FileDock.Model3D.Rendering.RenderStyle.Light;
        var (drag, dragMax) = FileDock.Model3D.Rendering.RenderBenchmark.Measure(mesh, cam, 1280, 800, 1, style, 30);
        var (half, halfMax) = FileDock.Model3D.Rendering.RenderBenchmark.Measure(mesh, cam, 640, 400, 1, style, 30);
        var (still, stillMax) = FileDock.Model3D.Rendering.RenderBenchmark.Measure(mesh, cam, 1280, 800, 2, style, 10);
        Console.Out.WriteLine(FormattableString.Invariant(
            $"model3dperf: tris={mesh.TriangleCount:N0} 1280x800 x1 avg {drag:0.0} ms (max {dragMax:0.0})、640x400 avg {half:0.0} ms (max {halfMax:0.0})、1280x800 x2 avg {still:0.0} ms (max {stillMax:0.0})"));
    }

    /// <summary>target にフォーカスがあるときにそのキーを押したのと同じ（PreviewKeyDown → KeyDown を target から流す）。</summary>
    internal static void PressKey(UIElement target, Key key)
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
