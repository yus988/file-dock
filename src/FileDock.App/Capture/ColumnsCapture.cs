using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui の列関係（DESIGN 4.3「列の追加・切替」の確認用）:
/// columnmenu = 見出しの右クリックの列の一覧を &lt;出力名&gt;-columnmenu.png に保存、
/// colmove:from:to = 見出しのドラッグと同じ並べ替え（一覧に出ている列の番号、0 始まり）、
/// colwidth:key:幅 = 列の幅の変更（保存は 500 ms 後）、
/// columns = 今の列の設定を標準出力へ。
/// </summary>
internal static class ColumnsCapture
{
    public static async Task<bool> TryApply(MainWindow window, FolderView view, string state, string output)
    {
        var lower = state.ToLowerInvariant();
        var parts = lower.Split(':');
        if (parts[0] == "colmove" && parts.Length == 3 && int.TryParse(parts[1], out var from) && int.TryParse(parts[2], out var to))
        {
            view.MoveColumnForCapture(from, to);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Console.Out.WriteLine($"colmove: {view.ColumnLayoutForCapture}");
            return true;
        }
        if (parts[0] == "colwidth" && parts.Length == 3 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
        {
            view.SetColumnWidthForCapture(parts[1], width);
            await Task.Delay(800);
            Console.Out.WriteLine($"colwidth: {view.ColumnLayoutForCapture}");
            return true;
        }
        switch (lower)
        {
            case "columns":
                Console.Out.WriteLine($"columns: {view.ColumnLayoutForCapture}");
                return true;
            case "columnmenu":
            {
                var menu = view.BuildColumnMenu();
                menu.PlacementTarget = (UIElement)view.FindName("List");
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
                await Task.Delay(500);
                var path = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "-columnmenu.png");
                CaptureRunner.SaveElement(menu, path, Brushes.White);
                Console.Out.WriteLine($"保存しました: {path}");
                menu.IsOpen = false;
                return true;
            }
        }
        return false;
    }
}
