using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>
/// 選択済みの項目の名前をもう一度クリックすると名前の変更（エクスプローラーと同じ。2026-10-18 ユーザー指示）。
/// 名前の文字の上を、一覧にフォーカスがあり、その項目だけが選ばれている状態で押して離し、ダブルクリックの時間内に
/// 2 回目が来なければ始める。動かした（ドラッグ）・キーを押した・選択が変わった・ダブルクリックになったら取りやめる。
/// </summary>
public partial class FolderView
{
    private FileItemViewModel? _clickRenameItem;
    private Point _clickRenameStart;
    private DispatcherTimer? _clickRenameTimer;

    private void InitializeClickRename()
    {
        List.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnClickRenameDown), handledEventsToo: true);
        List.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnClickRenameUp), handledEventsToo: true);
        List.PreviewMouseMove += (_, e) =>
        {
            if (_clickRenameItem is null || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(List);
            if (Math.Abs(p.X - _clickRenameStart.X) >= SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(p.Y - _clickRenameStart.Y) >= SystemParameters.MinimumVerticalDragDistance) CancelClickRename();
        };
        List.PreviewKeyDown += (_, _) => CancelClickRename();
        List.SelectionChanged += (_, _) =>
        {
            if (_clickRenameItem is not null && !(List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItem, _clickRenameItem))) CancelClickRename();
        };
        ViewModel.Navigated += (_, _) => CancelClickRename();
    }

    private void OnClickRenameDown(object sender, MouseButtonEventArgs e)
    {
        CancelClickRename();
        // 2 回目の押し下げ（ダブルクリック）は開く方
        if (e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject d) return;
        if (!IsOnNameText(d) || ItemFromSource(d) is not { IsMissing: false, IsRenaming: false } item) return;
        // 押す前から一覧にフォーカスがあり、その項目だけが選ばれていたときだけ（1 回目のクリックは選ぶだけ）
        if (!List.IsKeyboardFocusWithin || List.SelectedItems.Count != 1 || !ReferenceEquals(List.SelectedItem, item)) return;
        _clickRenameItem = item;
        _clickRenameStart = e.GetPosition(List);
    }

    private void OnClickRenameUp(object sender, MouseButtonEventArgs e)
    {
        if (_clickRenameItem is not { } item) return;
        _clickRenameTimer ??= CreateClickRenameTimer();
        _clickRenameTimer.Stop();
        _clickRenameTimer.Tag = item;
        _clickRenameTimer.Start();
    }

    private DispatcherTimer CreateClickRenameTimer()
    {
        // ダブルクリックの時間（コントロール パネルの設定）を過ぎても 2 回目が来なければ始める
        var timer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime() + 50) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var item = timer.Tag as FileItemViewModel;
            CancelClickRename();
            if (item is null || item.IsRenaming || !IsVisible) return;
            if (List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItem, item) && List.IsKeyboardFocusWithin) BeginRename(item);
        };
        return timer;
    }

    private void CancelClickRename()
    {
        _clickRenameItem = null;
        _clickRenameTimer?.Stop();
    }

    /// <summary>名前の文字（テンプレートの NameText）の上か。アイコン・名前の右の空きでは名前の変更を始めない（エクスプローラーと同じ）。</summary>
    private static bool IsOnNameText(DependencyObject source)
    {
        for (var d = source; d is not null and not ListViewItem; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is TextBlock { Name: "NameText" }) return true;
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}
