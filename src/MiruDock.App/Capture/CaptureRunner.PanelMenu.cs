using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MiruDock.App.Capture;

public static partial class CaptureRunner
{
    /// <summary>
    /// panelmenu:&lt;fav|drive&gt;:N[:properties] … 左の欄の行の右クリックのメニューを &lt;出力名&gt;-panelmenu.png に保存する。
    /// properties を付けると「プロパティ」を実際に押し、開いたシェルの窓の題名と中の文字を標準出力へ出して閉じる
    /// （窓が前に出るので、使っている画面では走らせず、別のデスクトップで走らせる）。
    /// </summary>
    private static async Task ApplyPanelMenu(MainWindow window, string spec)
    {
        var parts = spec.Split(':');
        if (parts.Length < 2) throw new ArgumentException($"--capture-ui panelmenu は 種類:番号 の形式で指定します: {spec}");
        var (panel, section, index) = await PanelRowFor(window.DockManager, parts[0], parts[1], spec);
        var menu = panel.MenuAt(section, index) ?? throw new ArgumentException($"パネルの項目がありません: {spec}");
        menu.PlacementTarget = panel;
        menu.Placement = PlacementMode.Relative;
        menu.IsOpen = true;
        await Task.Delay(600);
        var output = Path.Combine(Path.GetDirectoryName(_output!)!, Path.GetFileNameWithoutExtension(_output) + "-panelmenu.png");
        SaveElement(menu, output, Brushes.White);
        Console.Out.WriteLine($"保存しました: {output}");
        Console.Out.WriteLine($"panelmenu: {string.Join(" / ", menu.Items.OfType<MenuItem>().Select(m => m.Header))}");
        menu.IsOpen = false;
        if (parts.Length < 3 || !parts[2].Equals("properties", StringComparison.OrdinalIgnoreCase)) return;

        var before = ShellDialogs();
        menu.Items.OfType<MenuItem>().Single(m => m.Header is "プロパティ").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        for (var i = 0; i < 100; i++)
        {
            await Task.Delay(100);
            if (ShellDialogs().Except(before).FirstOrDefault() is not (var dialog and not 0)) continue;
            await Task.Delay(1500); // 容量などは開いた後に入る
            var texts = new List<string>();
            EnumChildWindows(dialog, (h, _) =>
            {
                if (WindowTextOf(h) is { Length: > 0 } t) texts.Add(t);
                return true;
            }, 0);
            Console.Out.WriteLine($"properties: 「{WindowTextOf(dialog)}」 {string.Join(" | ", texts)}");
            PostMessage(dialog, WmClose, 0, 0);
            return;
        }
        Console.Error.WriteLine("properties: 10 秒待っても窓が出ませんでした");
    }

    private const uint WmClose = 0x0010;
    private const uint WmGetText = 0x000D;

    /// <summary>このプロセスの、見えているダイアログ（プロパティの窓・エラーの窓）。</summary>
    private static List<nint> ShellDialogs()
    {
        var found = new List<nint>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            var name = new StringBuilder(64);
            if (pid == Environment.ProcessId && IsWindowVisible(h) && GetClassName(h, name, name.Capacity) > 0 && name.ToString() == "#32770") found.Add(h);
            return true;
        }, 0);
        return found;
    }

    private static string WindowTextOf(nint hwnd)
    {
        var text = new StringBuilder(512);
        SendMessage(hwnd, WmGetText, text.Capacity, text);
        return text.ToString();
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, StringBuilder lParam);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
