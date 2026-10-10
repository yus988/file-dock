using System.Globalization;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Input;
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
/// columns = 今の列の設定を標準出力へ、
/// headerdrag:from:to = 見出し from の文字の上を押し（ドラッグの準備ができたかを出す）、to 番目の境目へドラッグしている途中の見た目にする
/// （行き先の帯・浮いた見出し。マウスなしで描くため GridViewHeaderRowPresenter の内部の状態を直接設定する。確認用）。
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
        if (parts[0] is "headerdrag" or "headerdragvisual" && parts.Length == 3 && int.TryParse(parts[1], out var dragFrom) && int.TryParse(parts[2], out var dragTo))
        {
            SimulateHeaderDrag(view, dragFrom, dragTo, visualHeader: parts[0] == "headerdragvisual");
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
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

    /// <param name="visualHeader">比較用: 見出しの中身を以前と同じ要素（StackPanel + TextBlock）にしてから押す。</param>
    private static void SimulateHeaderDrag(FolderView view, int from, int to, bool visualHeader)
    {
        var list = (ListView)view.FindName("List");
        var presenter = FolderView.FindDescendant<GridViewHeaderRowPresenter>(list);
        if (presenter is null)
        {
            Console.Error.WriteLine("headerdrag: 見出しの行がありません（詳細表示で使う）");
            return;
        }
        var headers = new List<GridViewColumnHeader>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(presenter); i++)
            if (VisualTreeHelper.GetChild(presenter, i) is GridViewColumnHeader { Role: GridViewColumnHeaderRole.Normal, Column: not null } h) headers.Add(h);
        headers.Sort((a, b) => a.TranslatePoint(new Point(), presenter).X.CompareTo(b.TranslatePoint(new Point(), presenter).X));
        if (from < 0 || from >= headers.Count || to < 0 || to > headers.Count) return;

        if (visualHeader && headers[from].Column is { } column)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock { Text = column.Header?.ToString() });
            column.Header = panel;
            presenter.UpdateLayout();
        }
        // 見出しの文字（テンプレートの TextBlock）の上で左ボタンを押したのと同じイベントを送る
        var source = FolderView.FindDescendant<TextBlock>(headers[from]) ?? (UIElement)headers[from];
        var time = Environment.TickCount;
        presenter.AddHandler(UIElement.MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
            Console.Out.WriteLine($"headerdrag: 見出しの行が受け取った Source = {e.Source?.GetType().Name}、OriginalSource = {e.OriginalSource?.GetType().Name}")), handledEventsToo: true);
        source.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, time, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = source });
        source.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, time, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent, Source = source });
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(GridViewHeaderRowPresenter);
        var prepared = (bool)type.GetField("_prepareDragging", flags)!.GetValue(presenter)!;
        Console.Out.WriteLine($"headerdrag: 見出し「{headers[from].Column?.Header}」（中身 {headers[from].Content?.GetType().Name}）の文字の上で押してドラッグの準備 = {prepared}");
        if (!prepared) return;

        // ドラッグの途中: 行き先 to の境目の少し右にマウスがあることにする
        var x = to < headers.Count ? headers[to].TranslatePoint(new Point(), presenter).X : headers[^1].TranslatePoint(new Point(headers[^1].ActualWidth, 0), presenter).X;
        type.GetField("_currentPos", flags)!.SetValue(presenter, new Point(x + 8, presenter.ActualHeight / 2));
        type.GetField("_relativeStartPos", flags)!.SetValue(presenter, new Point(20, presenter.ActualHeight / 2));
        type.GetMethod("StartHeaderDrag", flags)!.Invoke(presenter, null);
        type.GetField("_desColumnIndex", flags)!.SetValue(presenter, to);
        ((UIElement)type.GetField("_indicator", flags)!.GetValue(presenter)!).Visibility = Visibility.Visible;
        ((UIElement)type.GetField("_floatingHeader", flags)!.GetValue(presenter)!).Visibility = Visibility.Visible;
        presenter.InvalidateMeasure();
        Console.Out.WriteLine($"headerdrag: {from} → 境目 {to} へドラッグ中の表示");
    }
}
