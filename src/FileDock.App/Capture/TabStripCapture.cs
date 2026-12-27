using System.IO;
using System.Windows;
using System.Windows.Media;
using FileDock.App.Views;

namespace FileDock.App.Capture;

/// <summary>
/// タブ帯（DESIGN 4.1）の確認用の --capture-ui:
/// tabstrip = 各グループのタブ帯の行数・タブの幅・あふれを標準出力へ、
/// tabsearch[:文字] = タブの検索（Ctrl+E）を開いて絞り込む（本体の PNG に写る）、
/// overflow[:文字] = アクティブなグループの「▾」の一覧を開いて絞り込み、&lt;出力名&gt;-overflow.png に保存する
/// tabhover:on|off・tabclose:番号 = タブのいちばん多いグループで、タブ帯にマウスがある状態・タブを閉じる操作を試す
/// （一覧は Popup なので、画面の外ではなく screen:x:y で指定した画面の位置（物理ピクセル）に出す。省略時は (-1000,-1300)）。
/// </summary>
internal static class TabStripCapture
{
    public static async Task<bool> TryApply(MainWindow window, string state, string output)
    {
        var parts = state.Split(':', 2);
        switch (parts[0].ToLowerInvariant())
        {
            case "tabstrip":
                window.UpdateLayout();
                Report(window);
                return true;
            case "tabhover":
                // tabhover:on|off = アクティブなグループのタブ帯にマウスを載せた・離れたのと同じ
                LargestGroup(window)?.SetPointerOverForCapture(parts.Length < 2 || parts[1] != "off");
                await Task.Delay(100);
                window.UpdateLayout();
                Report(window);
                return true;
            case "tabclose":
                // tabclose:番号 = アクティブなグループの、その番号（1 から）のタブを閉じる
                if (LargestGroup(window) is { } target && parts.Length > 1 && int.TryParse(parts[1], out var index) && index >= 1 && index <= target.Group.Items.Count)
                    window.DockManager.RequestClose(target.Group.Items[index - 1]);
                await Task.Delay(200);
                window.UpdateLayout();
                Report(window);
                return true;
            case "tabsearch":
                window.ToggleTabSearch(window);
                await Task.Delay(300);
                if (parts.Length > 1) window.TabSearch?.SetQuery(parts[1]);
                Console.Out.WriteLine($"tabsearch: {(window.TabSearch is null ? "閉じています" : "開いています")}");
                return true;
            case "overflow":
            {
                var host = window.DockManager.MainHost;
                var active = window.DockManager.ActiveGroup;
                var control = host.GroupControls.FirstOrDefault(c => ReferenceEquals(c.Group, active))
                              ?? host.GroupControls.OrderByDescending(c => c.Group.Items.Count).FirstOrDefault();
                if (control is null) return true;
                var dpi = VisualTreeHelper.GetDpi(window);
                var at = new Point(-1000 / dpi.DpiScaleX, -1300 / dpi.DpiScaleY);
                var menu = control.OpenOverflowMenuForCapture(parts.Length > 1 ? parts[1] : null, at);
                await Task.Delay(600);
                var path = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "-overflow.png");
                CaptureRunner.SaveElement(menu, path, ThemeBackground(window));
                Console.Out.WriteLine($"保存しました: {path}");
                menu.IsOpen = false;
                return true;
            }
        }
        return false;
    }

    private static Docking.DockGroupControl? LargestGroup(MainWindow window) =>
        window.DockManager.MainHost.GroupControls.OrderByDescending(c => c.Group.Items.Count).FirstOrDefault();

    private static Brush ThemeBackground(MainWindow window) =>
        window.TryFindResource("MenuBackgroundBrush") as Brush ?? Brushes.White;

    private static void Report(MainWindow window)
    {
        var n = 0;
        foreach (var control in window.DockManager.MainHost.GroupControls)
        {
            n++;
            var tabs = control.TabBoundsIn(control);
            if (tabs.Count == 0) continue;
            var rows = tabs.Select(r => Math.Round(r.Top)).Distinct().Count();
            var widths = tabs.Select(r => Math.Round(r.Width)).Distinct().OrderBy(w => w).ToList();
            var strip = control.StripBoundsIn(control);
            Console.Out.WriteLine($"tabstrip グループ{n}: タブ {tabs.Count} 個、帯 {strip.Width:0}x{strip.Height:0}、行 {rows}、幅 {string.Join("/", widths)}、"
                                  + $"右端 {string.Join("/", tabs.GroupBy(r => Math.Round(r.Top)).Select(g => Math.Round(g.Max(r => r.Right))))}");
        }
    }
}
