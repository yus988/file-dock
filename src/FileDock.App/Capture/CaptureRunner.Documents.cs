using System.Globalization;
using System.IO;
using FileDock.App.Views;
using FileDock.App.Views.Paged;

namespace FileDock.App.Capture;

/// <summary>--capture-ui の文書用の状態（DESIGN 4.14.3・4.14.4 の確認用。書き方は CaptureRunner.Preview.cs の説明）。</summary>
public static partial class CaptureRunner
{
    private static async Task<bool> TryApplyDocumentUiState(MainWindow window, FolderView view, string state)
    {
        if (state.StartsWith("doc:", StringComparison.OrdinalIgnoreCase))
        {
            var path = Path.GetFullPath(state["doc:".Length..]);
            var folder = Path.GetDirectoryName(path)!;
            if (!string.Equals(view.ViewModel.CurrentPath?.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) await view.NavigateTo(folder);
            await Task.Delay(300);
            view.SelectByNames([Path.GetFileName(path)]);
            await WaitForDocument(window.PreviewPanel, Path.GetFileName(path));
            return true;
        }
        var quickLook = state.StartsWith("ql", StringComparison.OrdinalIgnoreCase) && window.QuickLook is { IsOpen: true };
        var panel = quickLook ? window.QuickLook!.Panel : window.PreviewPanel;
        var text = quickLook ? state[2..] : state;
        var (name, value) = text.Split(':', 2) is { Length: 2 } parts ? (parts[0].ToLowerInvariant(), parts[1]) : (text.ToLowerInvariant(), string.Empty);
        switch (name)
        {
            case "docwait":
                break;
            case "originalwait":
                // Word・PowerPoint の「原本どおり」に差し替わるまで（自動で替えないときは、ボタンが出るまで）
                for (var i = 0; i < 600 && panel.DocumentState == "pages: FileDock" && panel.OriginalHint.Length == 0; i++) await Task.Delay(100);
                break;
            case "original":
                panel.RequestOriginalForCapture();
                for (var i = 0; i < 600 && panel.DocumentState == "pages: FileDock"; i++) await Task.Delay(100);
                break;
            case "page":
                if (value == "next") panel.PagesView.MovePage(1);
                else if (value == "prev") panel.PagesView.MovePage(-1);
                else if (int.TryParse(value, out var page)) panel.PagesView.GoToPage(page - 1);
                break;
            case "pagezoom":
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom)) panel.PagesView.SetZoomForCapture(zoom);
                else panel.PagesView.SetModeForCapture(value switch { "width" => PageZoomMode.FitWidth, "page" => PageZoomMode.FitPage, _ => PageZoomMode.Auto });
                break;
            case "pagelist":
                panel.PagesView.ShowPageList = value != "off";
                break;
            case "pagebutton":
                panel.PressDocumentButtonForCapture();
                break;
            case "key":
                // 例: key:PageDown、key:Ctrl+PageDown（パネルにフォーカスがあるときのページ・シートの操作）
                var control = value.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase);
                if (Enum.TryParse<System.Windows.Input.Key>(control ? value[5..] : value, ignoreCase: true, out var key))
                    Console.Out.WriteLine($"key:{value}: 扱った = {panel.HandleDocumentKey(key, control ? System.Windows.Input.ModifierKeys.Control : System.Windows.Input.ModifierKeys.None)}");
                break;
            case "mode":
                panel.ChooseModeForCapture(value != "second");
                break;
            default:
                return false;
        }
        await WaitForDocument(panel, state);
        return true;
    }

    private static async Task WaitForDocument(PreviewPanel panel, string label)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(350);
        while (watch.Elapsed < TimeSpan.FromSeconds(60) && panel.DocumentState is "loading" or "converting" or "converted") await Task.Delay(50);
        while (watch.Elapsed < TimeSpan.FromSeconds(70) && !panel.IsPagesIdle) await Task.Delay(30);
        await Task.Delay(100);
        Console.Out.WriteLine($"document: {label}: {panel.DocumentState} mode={panel.ModeDescription} pages={panel.PagesState} viewer={panel.ViewerState} original={panel.OriginalHint}（{watch.ElapsedMilliseconds} ms）");
    }
}
