using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using FileDock.App.Services;

namespace FileDock.App.Capture;

/// <summary>
/// --capture-ui の「エクスプローラーで表示」の確認（DESIGN 4.11 / 6）:
/// shellwindows[:x:y:w:h] = レジストリの設定に関係なくタブを ShellWindows に登録し、シェルから選択させられたら
/// 1.5 秒後のそのタブの選択を標準出力へ出す。生かしておく時間は --capture-delay-ms で決める。
/// x:y:w:h（物理ピクセル）を渡すと先にその位置へ置く（SetForegroundWindow で前に出るので、画面のどこに出すかは呼び出し側が決める）。
/// </summary>
internal static class ShellWindowsCapture
{
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public static async Task<bool> TryApply(MainWindow window, string state)
    {
        var parts = state.ToLowerInvariant().Split(':');
        if (parts[0] != "shellwindows") return false;
        if (parts.Length == 5 && TryInt(parts[1], out var x) && TryInt(parts[2], out var y) && TryInt(parts[3], out var w) && TryInt(parts[4], out var h))
        {
            SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, x, y, w, h, SwpNoZOrder | SwpNoActivate);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        window.ShellWindows.Revealed += (_, e) =>
        {
            Console.Out.WriteLine($"shellwindows: 選択の要求 {e.Path}");
            _ = ReportSelectionLater(e);
        };
        window.ShellWindows.SetEnabled(true);
        foreach (var view in window.Tabs.AllFolderViews)
            Console.Out.WriteLine($"shellwindows: 登録 {view.ViewModel.CurrentPath ?? "（フォルダ以外）"}");
        Console.Out.Flush();
        return true;
    }

    private static async Task ReportSelectionLater(ShellRevealEventArgs e)
    {
        await Task.Delay(1500);
        var selected = e.View.ViewModel.SelectedItems.Select(i => i.FullPath).ToList();
        Console.Out.WriteLine($"shellwindows: 選択 {selected.Count} 件 [{string.Join(", ", selected)}] アクティブ={ReferenceEquals(App.Current.MainWindow is MainWindow m ? m.Tabs.ActiveFolderView : null, e.View)}");
        Console.Out.Flush();
    }

    private static bool TryInt(string s, out int value) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
