using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FileDock.App.Docking;
using FileDock.Core.Text;

namespace FileDock.App.Views;

/// <summary>
/// タブの検索（Ctrl+E、DESIGN 4.1）。ウィンドウの中身に重ねる（別ウィンドウ・層付きウィンドウにしない）。
/// 開いているフォルダ・タグのタブ（フローティングを含む）を名前とフルパスで並べ、入力で絞り込む。
/// ↑↓ で選び Enter で切り替え、Esc・外側のクリック・フォーカスが外れたら閉じる。
/// </summary>
internal sealed class TabSearchView : Grid
{
    public sealed record Entry(DockItem Item, string Title, string? Path, ImageSource? Icon);

    private const double RowHeight = 28;

    private readonly Border _panel;
    private readonly TextBox _filter;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _rows;
    private readonly TextBlock _empty;
    private readonly List<(Entry Entry, Border Row)> _shown = [];
    private IReadOnlyList<Entry> _entries = [];
    private int _selected;
    private bool _closing;

    public TabSearchView()
    {
        // 外側のクリックで閉じるため、全体で当たり判定を取る（見た目は透明）
        Background = Brushes.Transparent;

        _filter = new TextBox { Padding = new Thickness(6, 4, 6, 4), FontSize = 13 };
        _filter.TextChanged += (_, _) => Refresh();
        _filter.PreviewKeyDown += OnFilterKeyDown;

        var hint = new TextBlock { Text = "タブを検索（名前・パス）  ↑↓ で選択、Enter で切り替え、Esc で閉じる", Margin = new Thickness(2, 0, 2, 6), FontSize = 12 };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");

        _rows = new StackPanel();
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Margin = new Thickness(0, 6, 0, 0),
            Content = _rows,
        };
        _empty = new TextBlock { Text = "一致するタブはありません", Margin = new Thickness(6, 8, 6, 4), Visibility = Visibility.Collapsed };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");

        var layout = new DockPanel();
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(_filter, Dock.Top);
        DockPanel.SetDock(_empty, Dock.Top);
        layout.Children.Add(hint);
        layout.Children.Add(_filter);
        layout.Children.Add(_empty);
        layout.Children.Add(_scroll);

        _panel = new Border
        {
            Width = 600,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 48, 16, 16),
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = layout,
        };
        _panel.SetResourceReference(Border.BackgroundProperty, "MenuBackgroundBrush");
        _panel.SetResourceReference(Border.BorderBrushProperty, "MenuBorderBrush");
        _panel.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        Children.Add(_panel);
        MouseDown += (_, e) =>
        {
            if (_panel.IsMouseOver) return;
            e.Handled = true;
            Dismiss();
        };

        // 狭いウィンドウでも収まるように、幅・高さをウィンドウに合わせる
        SizeChanged += (_, _) =>
        {
            _panel.Width = Math.Max(200, Math.Min(600, ActualWidth - 32));
            _panel.MaxHeight = Math.Max(160, ActualHeight - 64);
        };
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (!(bool)e.NewValue) Dispatcher.InvokeAsync(() =>
            {
                if (!IsKeyboardFocusWithin) Dismiss();
            });
        };
    }

    /// <summary>選んだタブ（呼び出し側が閉じてから切り替える）。</summary>
    public event EventHandler<DockItem>? Chosen;

    /// <summary>選ばずに閉じた（Esc・外側のクリック・フォーカスが外れた）。</summary>
    public event EventHandler? Dismissed;

    public void Open(IReadOnlyList<Entry> entries, string? query = null)
    {
        _closing = false;
        _entries = entries;
        _filter.Text = query ?? string.Empty;
        Refresh();
        Dispatcher.InvokeAsync(() =>
        {
            if (_closing) return;
            Keyboard.Focus(_filter);
            _filter.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>確認用（キャプチャモード）: 絞り込みの文字を入れる。</summary>
    internal void SetQuery(string query) => _filter.Text = query;

    /// <summary>確認用（キャプチャモード）: 選択を動かす。</summary>
    internal void MoveSelection(int delta) => Select(_selected + delta);

    private void Refresh()
    {
        _rows.Children.Clear();
        _shown.Clear();
        foreach (var entry in _entries)
        {
            if (!TabFilter.Matches(entry.Title, entry.Path, _filter.Text)) continue;
            var row = CreateRow(entry);
            _shown.Add((entry, row));
            _rows.Children.Add(row);
        }
        _empty.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _selected = 0;
        UpdateRows();
        _scroll.ScrollToTop();
    }

    private Border CreateRow(Entry entry)
    {
        var icon = new Image { Source = entry.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var title = new TextBlock { Text = entry.Title, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0, 0, 12, 0) };
        var path = new TextBlock { Text = entry.Path ?? string.Empty, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        path.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(title, Dock.Left);
        line.Children.Add(icon);
        line.Children.Add(title);
        line.Children.Add(path);
        // パスは中央を省略する（末尾のフォルダ名が見えるように）。幅は 12px の文字で半角 1 文字 ≈ 6.5 DIP として見積もる
        line.SizeChanged += (_, _) =>
        {
            if (entry.Path is not { } full) return;
            var room = line.ActualWidth - icon.ActualWidth - icon.Margin.Right - title.ActualWidth - title.Margin.Right;
            path.Text = TitleAbbreviator.Abbreviate(full, Math.Max(12, (int)(room / 6.5)));
        };

        var row = new Border
        {
            Height = RowHeight,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1),
            Child = line,
            ToolTip = entry.Path,
        };
        row.MouseEnter += (_, _) => UpdateRows();
        row.MouseLeave += (_, _) => UpdateRows();
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Choose(entry);
        };
        return row;
    }

    private void UpdateRows()
    {
        for (var i = 0; i < _shown.Count; i++)
        {
            var row = _shown[i].Row;
            if (i == _selected)
            {
                row.SetResourceReference(Border.BackgroundProperty, "SelectedBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "SelectedBorderBrush");
            }
            else
            {
                if (row.IsMouseOver) row.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                else row.Background = Brushes.Transparent;
                row.BorderBrush = Brushes.Transparent;
            }
        }
    }

    private void Select(int index)
    {
        if (_shown.Count == 0) return;
        _selected = Math.Clamp(index, 0, _shown.Count - 1);
        UpdateRows();
        _shown[_selected].Row.BringIntoView();
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                Select(_selected + 1);
                e.Handled = true;
                break;
            case Key.Up:
                Select(_selected - 1);
                e.Handled = true;
                break;
            case Key.PageDown:
                Select(_selected + Math.Max(1, (int)(_scroll.ViewportHeight / RowHeight) - 1));
                e.Handled = true;
                break;
            case Key.PageUp:
                Select(_selected - Math.Max(1, (int)(_scroll.ViewportHeight / RowHeight) - 1));
                e.Handled = true;
                break;
            case Key.Enter:
                if (_selected < _shown.Count) Choose(_shown[_selected].Entry);
                e.Handled = true;
                break;
            case Key.Escape:
                Dismiss();
                e.Handled = true;
                break;
        }
    }

    private void Choose(Entry entry)
    {
        if (_closing) return;
        _closing = true;
        Chosen?.Invoke(this, entry.Item);
    }

    private void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }
}
