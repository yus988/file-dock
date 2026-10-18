using System.Windows;
using System.Windows.Controls;
using FileDock.Core.Settings;

namespace FileDock.App.Views;

/// <summary>設定画面の「マウスジェスチャー」（DESIGN 4.16）。1 行 = ジェスチャー + 操作。変更はその場で保存する。</summary>
public sealed partial class SettingsWindow
{
    private static readonly MouseGestureAction[] GestureActions = Enum.GetValues<MouseGestureAction>();

    private StackPanel? _gestureRows;

    private UIElement BuildGestureSection()
    {
        var panel = new StackPanel();
        panel.Children.Add(Section("マウスジェスチャー"));
        panel.Children.Add(Check("一覧で右ボタンを押したまま動かして操作する", S.MouseGesturesEnabled, v => Update(s => s.MouseGesturesEnabled = v)));
        panel.Children.Add(Note("ジェスチャーは L R U D（左右上下）か ←→↑↓ で書きます（例: UD = 上へ動かしてから下へ）。動かさずに離せば、いつもの右クリックメニューです。"));

        _gestureRows = new StackPanel();
        panel.Children.Add(_gestureRows);
        foreach (var b in S.MouseGestureBindings ?? [.. MouseGestures.Defaults]) _gestureRows.Children.Add(GestureRow(b.Gesture, b.Action));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        buttons.Children.Add(SmallButton("追加", () =>
        {
            var row = GestureRow(string.Empty, nameof(MouseGestureAction.None));
            _gestureRows.Children.Add(row);
            ((DockPanel)row).Children.OfType<TextBox>().First().Focus();
        }));
        buttons.Children.Add(SmallButton("既定に戻す", () =>
        {
            _gestureRows.Children.Clear();
            foreach (var b in MouseGestures.Defaults) _gestureRows.Children.Add(GestureRow(b.Gesture, b.Action));
            Update(s => s.MouseGestureBindings = null);
        }));
        panel.Children.Add(buttons);
        return panel;
    }

    private FrameworkElement GestureRow(string gesture, string action)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = false };
        var box = new TextBox
        {
            Text = MouseGestures.ToArrows(gesture),
            Width = 90,
            Padding = new Thickness(4, 2, 4, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var current = box.Text;
        box.LostFocus += (_, _) =>
        {
            var normalized = MouseGestures.Normalize(box.Text);
            // 解釈できない文字は入力前に戻す（空欄は「未設定の行」として残す）
            if (normalized.Length == 0 && box.Text.Trim().Length > 0) box.Text = current;
            else box.Text = MouseGestures.ToArrows(normalized);
            current = box.Text;
            SaveGestures();
        };
        row.Children.Add(box);

        var combo = new ComboBox { Width = 200, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var a in GestureActions) combo.Items.Add(new ComboBoxItem { Content = MouseGestures.Label(a), Tag = a });
        var selected = Enum.TryParse<MouseGestureAction>(action, ignoreCase: true, out var parsed) ? parsed : MouseGestureAction.None;
        combo.SelectedIndex = Array.IndexOf(GestureActions, selected);
        combo.SelectionChanged += (_, _) => SaveGestures();
        row.Children.Add(combo);

        var remove = new Button { Content = "削除", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0) };
        remove.Click += (_, _) =>
        {
            _gestureRows?.Children.Remove(row);
            SaveGestures();
        };
        row.Children.Add(remove);
        return row;
    }

    /// <summary>画面の行を割り当てにして保存する（ジェスチャーが空の行は保存しない）。</summary>
    private void SaveGestures()
    {
        if (_gestureRows is null) return;
        var list = new List<MouseGestureBinding>();
        foreach (var row in _gestureRows.Children.OfType<DockPanel>())
        {
            var gesture = MouseGestures.Normalize(row.Children.OfType<TextBox>().First().Text);
            if (gesture.Length == 0 || row.Children.OfType<ComboBox>().First().SelectedItem is not ComboBoxItem { Tag: MouseGestureAction a }) continue;
            list.Add(new MouseGestureBinding(gesture, a.ToString()));
        }
        Update(s => s.MouseGestureBindings = list);
    }
}
