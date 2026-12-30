using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiruDock.App.Services;
using MiruDock.Documents;
using MiruDock.Documents.Sheets;

namespace MiruDock.App.Views.Sheets;

/// <summary>
/// 表（Excel・CSV）を見る表示部品。上に選んだセルの中身の帯、中央に格子、下にシートのタブと情報の行。
/// 操作: ホイールで縦・Shift + ホイールで横・Ctrl + ホイールで拡大縮小（Ctrl+0 で 100%）、ドラッグで選択、Ctrl+C でコピー、
/// Ctrl+PageUp / PageDown でシートの切り替え。矢印キーと Space は扱わない（親の前後の項目・開閉に使うため）。
/// </summary>
public sealed class SheetView : UserControl
{
    // この時間より早く読み終わるなら「読み込み中…」を出さない（ちらつかせない）
    private static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(200);

    private readonly SheetGrid _grid;
    private readonly ScrollBar _vertical;
    private readonly ScrollBar _horizontal;
    private readonly TextBlock _address;
    private readonly TextBlock _content;
    private readonly TextBlock _summary;
    private readonly Border _summaryHost;
    private readonly TextBlock _status;
    private readonly TextBlock _info;
    private readonly TextBlock _zoomText;
    private readonly Grid _tabBar;
    private readonly ScrollViewer _tabScroller;
    private readonly StackPanel _tabs;
    private readonly Button _tabsLeft;
    private readonly Button _tabsRight;

    private readonly Dictionary<int, (Vector Offset, (int Row, int Column) Anchor, CellRange Selection)> _places = [];
    private Workbook? _workbook;
    private int _index = -1;
    private int _generation;
    private CancellationTokenSource? _switching;
    private bool _updatingBars;

    public SheetView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;

        _address = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
        _address.SetResourceReference(TextBlock.ForegroundProperty, "TextMediumBrush");
        _content = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _content.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(12, 0, 10, 0) };
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "TextMediumBrush");
        // 集計は中身の文字の右側に重ねる（出し入れで中身の位置・幅を動かさない）
        _summaryHost = new Border { Child = _summary, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
        _summaryHost.SetResourceReference(Border.BackgroundProperty, "StatusBackgroundBrush");
        var addressHost = new Border { Child = _address, BorderThickness = new Thickness(0, 0, 1, 0), Width = 84 };
        addressHost.SetResourceReference(Border.BorderBrushProperty, "ChromeBorderBrush");
        var bar = new Grid { Height = 24 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        Add(bar, addressHost, 0, 0);
        Add(bar, _content, 0, 1);
        Add(bar, _summaryHost, 0, 1);

        _grid = new SheetGrid();
        _grid.SetResourceReference(SheetGrid.HeaderBackgroundProperty, "StatusBackgroundBrush");
        _grid.SetResourceReference(SheetGrid.HeaderForegroundProperty, "ColumnHeaderTextBrush");
        _grid.SetResourceReference(SheetGrid.HeaderSelectedProperty, "SelectedBrush");
        _grid.SetResourceReference(SheetGrid.HeaderLineProperty, "ChromeBorderBrush");
        _grid.SetResourceReference(SheetGrid.AccentProperty, "AccentBrush");
        _grid.SetResourceReference(SheetGrid.OutsideProperty, "PdfBackgroundBrush");
        _grid.ScrollChanged += UpdateBars;
        _grid.SelectionChanged += UpdateContent;
        _grid.ZoomChanged += UpdateZoomText;
        _grid.ContextMenu = CreateMenu();

        _vertical = CreateBar(Orientation.Vertical);
        _horizontal = CreateBar(Orientation.Horizontal);
        _status = new TextBlock
        {
            FontSize = 13,
            Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Add(body, _grid, 0, 0);
        Add(body, _status, 0, 0);
        Add(body, _vertical, 0, 1);
        Add(body, _horizontal, 1, 0);

        _tabs = new StackPanel { Orientation = Orientation.Horizontal };
        _tabScroller = new ScrollViewer
        {
            Content = _tabs,
            Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _tabScroller.ScrollChanged += (_, _) => UpdateTabButtons();
        _tabScroller.PreviewMouseWheel += (_, e) =>
        {
            _tabScroller.ScrollToHorizontalOffset(_tabScroller.HorizontalOffset - e.Delta / 2.0);
            e.Handled = true;
        };
        _tabsLeft = CreateTabButton("\uE76B", "シートのタブを左へ", -1);
        _tabsRight = CreateTabButton("\uE76C", "シートのタブを右へ", 1);
        _tabBar = new Grid { Height = 26, Visibility = Visibility.Collapsed };
        _tabBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tabBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tabBar.ColumnDefinitions.Add(new ColumnDefinition());
        Add(_tabBar, _tabsLeft, 0, 0);
        Add(_tabBar, _tabsRight, 0, 1);
        Add(_tabBar, _tabScroller, 0, 2);

        _info = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _info.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        _zoomText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Width = 40, Margin = new Thickness(0, 0, 8, 0) };
        _zoomText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        var infoBar = new Grid { Height = 22 };
        infoBar.ColumnDefinitions.Add(new ColumnDefinition());
        infoBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Add(infoBar, _info, 0, 0);
        Add(infoBar, _zoomText, 0, 1);

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "StatusBackgroundBrush");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Add(root, Lined(bar, new Thickness(0, 0, 0, 1)), 0, 0);
        Add(root, body, 1, 0);
        Add(root, _tabBar, 2, 0);
        Add(root, Lined(infoBar, new Thickness(0, 1, 0, 0)), 3, 0);
        Content = root;
        UpdateContent();
        UpdateZoomText();
    }

    // ---- 公開の操作 ----

    /// <summary>コピーの書き込み先（クリップボード）。</summary>
    public Action<string>? CopyText { get; set; }

    /// <summary>
    /// ファイルを読んで最初のシートを出す（読み取りは UI スレッドの外）。UI スレッドで呼ぶ。
    /// 新しい呼び出し・Clear が先に来ていれば、結果は捨てて取り消し扱いにする。
    /// </summary>
    public async Task<PreviewLoadResult> LoadAsync(string path, CancellationToken ct)
    {
        Clear();
        var generation = _generation;
        try
        {
            var (workbook, layout) = await Task.Run(() =>
            {
                var opened = SheetReader.Open(path, ct);
                return (opened, SheetLayout.Create(opened.ReadSheet(0, ct), ct));
            }, ct);
            if (generation != _generation || ct.IsCancellationRequested) return PreviewLoadResult.Cancelled;
            Show(workbook, layout);
            return PreviewLoadResult.Ok;
        }
        catch (OperationCanceledException)
        {
            return PreviewLoadResult.Cancelled;
        }
        catch (DocumentReadException ex)
        {
            return PreviewLoadResult.Failed(ex.Message);
        }
        catch (Exception ex)
        {
            // 外部のファイルの想定外の形で、アプリごと落とさない。原因はログで追う
            AppLog.Error($"表を表示できません: {path}", ex);
            return PreviewLoadResult.Failed("表を表示できません");
        }
    }

    /// <summary>表示を空にして、読み込みを取り消す。</summary>
    public void Clear()
    {
        _generation++;
        _switching?.Cancel();
        _switching = null;
        _workbook = null;
        _index = -1;
        _places.Clear();
        _tabs.Children.Clear();
        _tabBar.Visibility = Visibility.Collapsed;
        _status.Visibility = Visibility.Collapsed;
        _info.Text = string.Empty;
        _grid.SetLayout(null);
    }

    /// <summary>シートを delta だけ移す（端で止まる）。移れば true。</summary>
    public bool MoveSheet(int delta)
    {
        if (_workbook is null) return false;
        var next = Math.Clamp(_index + delta, 0, _workbook.SheetNames.Count - 1);
        if (next == _index) return false;
        _ = SelectSheetAsync(next);
        return true;
    }

    /// <summary>確認用: 今の状態を一行で。</summary>
    public string StateDescription
    {
        get
        {
            if (_workbook is null) return "表: なし";
            var name = $"表: シート「{_workbook.SheetNames[_index]}」（{_index + 1}/{_workbook.SheetNames.Count}）";
            if (_grid.Layout is not { } layout) return name + " 未読み込み";
            var sheet = layout.Sheet;
            var top = _grid.HitTest(new Point(double.MaxValue, 0)).Row;
            return $"{name} {sheet.RowCount} 行 × {sheet.ColumnCount} 列 固定 {sheet.FrozenRows}/{sheet.FrozenColumns} 画像 {layout.Images.Count} 倍率 {_grid.Zoom:P0} 選択 {DescribeSelection()} 先頭の行 {top + 1}";
        }
    }

    // ---- シートの切り替え ----

    internal SheetGrid Cells => _grid;

    internal string InfoText => _info.Text;

    internal string ContentText => new TextRange(_content.ContentStart, _content.ContentEnd).Text;

    internal string SummaryText => _summaryHost.Visibility == Visibility.Visible ? _summary.Text : string.Empty;

    internal bool HasTabs => _tabBar.Visibility == Visibility.Visible;

    internal void Show(Workbook workbook, SheetLayout layout, int index = 0)
    {
        _workbook = workbook;
        _index = index;
        BuildTabs(workbook.SheetNames);
        ShowLayout(layout);
        HighlightTab();
    }

    private void ShowLayout(SheetLayout layout)
    {
        _status.Visibility = Visibility.Collapsed;
        _grid.SetLayout(layout);
        if (_places.TryGetValue(_index, out var place))
        {
            _grid.Select(place.Anchor, place.Selection);
            _grid.Offset = place.Offset;
        }
        var sheet = layout.Sheet;
        List<string> parts = [sheet.RowCount == 0 ? "空のシート" : $"{sheet.RowCount:N0} 行 × {sheet.ColumnCount:N0} 列"];
        if (sheet.RowCount == 0 && sheet.HasChart) parts.Clear();
        if (sheet.Truncated) parts.Add("大きいため途中までを表示しています");
        if (sheet.HasChart) parts.Add("グラフは表示していません");
        if (layout.HasUnreadableImage) parts.Add("表示できない画像があります");
        if (sheet.HasUncalculatedFormula) parts.Add("計算結果が保存されていない数式は空欄です");
        _info.Text = string.Join("　", parts);
        _info.ToolTip = parts.Count > 1 ? _info.Text : null;
    }

    private async Task SelectSheetAsync(int index)
    {
        if (_workbook is not { } workbook || index == _index) return;
        if (_grid.Layout is not null) _places[_index] = (_grid.Offset, _grid.ActiveCell, _grid.Selection);
        _index = index;
        HighlightTab();
        _switching?.Cancel();
        var cancellation = _switching = new CancellationTokenSource();
        var generation = _generation;
        var token = cancellation.Token;
        try
        {
            var reading = Task.Run(() => SheetLayout.Create(workbook.ReadSheet(index, token), token), token);
            if (await Task.WhenAny(reading, Task.Delay(BusyDelay, token)) != reading && !token.IsCancellationRequested) ShowStatus("読み込み中…");
            var layout = await reading;
            if (generation == _generation && index == _index) ShowLayout(layout);
        }
        catch (OperationCanceledException)
        {
            // 別のシートか別のファイルに移った
        }
        catch (DocumentReadException ex)
        {
            if (generation == _generation && index == _index) ShowStatus(ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error($"シートを表示できません: {workbook.SheetNames[index]}", ex);
            if (generation == _generation && index == _index) ShowStatus("シートを表示できません");
        }
        finally
        {
            if (_switching == cancellation) _switching = null;
            cancellation.Dispose();
        }
    }

    private void ShowStatus(string text)
    {
        _grid.SetLayout(null);
        _info.Text = string.Empty;
        _status.Text = text;
        _status.Visibility = Visibility.Visible;
    }

    private void BuildTabs(IReadOnlyList<string> names)
    {
        _tabs.Children.Clear();
        _tabBar.Visibility = names.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (names.Count <= 1) return;
        for (var i = 0; i < names.Count; i++)
        {
            var index = i;
            var text = new TextBlock { Text = names[i], FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 };
            var tab = new Border { Child = text, Padding = new Thickness(12, 0, 12, 0), BorderThickness = new Thickness(0, 0, 0, 2), ToolTip = names[i] };
            tab.MouseLeftButtonDown += (_, e) =>
            {
                _grid.Focus();
                _ = SelectSheetAsync(index);
                e.Handled = true;
            };
            _tabs.Children.Add(tab);
        }
    }

    private void HighlightTab()
    {
        for (var i = 0; i < _tabs.Children.Count; i++)
        {
            var tab = (Border)_tabs.Children[i];
            var active = i == _index;
            tab.SetResourceReference(Border.BackgroundProperty, active ? "ContentBackgroundBrush" : "StatusBackgroundBrush");
            tab.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "StatusBackgroundBrush");
            ((TextBlock)tab.Child).SetResourceReference(TextBlock.ForegroundProperty, active ? "TextBrush" : "SecondaryTextBrush");
            if (active) tab.BringIntoView();
        }
    }

    private void UpdateTabButtons()
    {
        _tabsLeft.IsEnabled = _tabScroller.HorizontalOffset > 0.5;
        _tabsRight.IsEnabled = _tabScroller.HorizontalOffset < _tabScroller.ScrollableWidth - 0.5;
    }

    // ---- 帯・スクロールバー ----

    private void UpdateContent()
    {
        _summaryHost.Visibility = Visibility.Collapsed;
        _content.Inlines.Clear();
        _content.ToolTip = null;
        if (_grid.Layout is not { } layout)
        {
            _address.Text = string.Empty;
            return;
        }
        _address.Text = DescribeSelection();
        var (row, column) = _grid.ActiveCell;
        var value = OneLine(layout.Sheet.RawText(row, column));
        var formula = layout.Sheet.FormulaAt(row, column);
        _content.Inlines.Add(new Run(value));
        if (formula is not null)
        {
            var run = new Run((value.Length > 0 ? "　" : "") + OneLine(formula));
            run.SetResourceReference(TextElement.ForegroundProperty, "SecondaryTextBrush");
            _content.Inlines.Add(run);
        }
        if (value.Length + (formula?.Length ?? 0) > 40)
        {
            var full = layout.Sheet.RawText(row, column) + (formula is null ? "" : "\n" + formula);
            _content.ToolTip = new ToolTip { Content = new TextBlock { Text = full.Length > 2000 ? full[..2000] + "…" : full, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 } };
        }
        if (IsOneCell(_grid.Selection)) return;
        var summary = SheetSelection.Summarize(layout, _grid.Selection).Describe();
        if (summary.Length == 0) return;
        _summary.Text = summary;
        _summaryHost.Visibility = Visibility.Visible;
    }

    // 帯は 1 行の固定の高さなので、改行は空白にする。とても長い文章は、見えない分まで組まない
    private static string OneLine(string text) => (text.Length > 1000 ? text[..1000] + "…" : text).Replace("\r", "").Replace('\n', ' ');

    /// <summary>「B3」、範囲なら「A1:C5」、行・列の全体は「3:5」「B:D」。</summary>
    private string DescribeSelection()
    {
        var s = _grid.Selection;
        var wholeRows = s.Left == 0 && s.Right == CellAddress.MaxColumns - 1;
        var wholeColumns = s.Top == 0 && s.Bottom == CellAddress.MaxRows - 1;
        if (wholeRows && wholeColumns) return "全体";
        if (wholeRows) return $"{s.Top + 1}:{s.Bottom + 1}";
        if (wholeColumns) return $"{CellAddress.ColumnName(s.Left)}:{CellAddress.ColumnName(s.Right)}";
        var (row, column) = _grid.ActiveCell;
        if (IsOneCell(s)) return CellAddress.Of(row, column);
        return $"{CellAddress.Of(s.Top, s.Left)}:{CellAddress.Of(s.Bottom, s.Right)}";
    }

    /// <summary>セル 1 つか、結合したセル 1 つ。</summary>
    private bool IsOneCell(CellRange range) => range.IsSingle || (_grid.Layout is { } layout && layout.Sheet.Merges.Contains(range));

    private void UpdateZoomText() => _zoomText.Text = $"{Math.Round(_grid.Zoom * 100)}%";

    private void UpdateBars()
    {
        _updatingBars = true;
        Set(_vertical, _grid.Extent.Height, _grid.Viewport.Height, _grid.Offset.Y);
        Set(_horizontal, _grid.Extent.Width, _grid.Viewport.Width, _grid.Offset.X);
        _updatingBars = false;

        static void Set(ScrollBar bar, double extent, double viewport, double offset)
        {
            var maximum = Math.Max(0, extent - viewport);
            bar.Maximum = maximum;
            bar.ViewportSize = viewport;
            bar.LargeChange = Math.Max(20, viewport - 20);
            bar.Value = offset;
            // 送る必要が無い時も場所は空けておく（出し入れで表の幅を動かさない）
            bar.Visibility = maximum > 0.5 ? Visibility.Visible : Visibility.Hidden;
        }
    }

    private ScrollBar CreateBar(Orientation orientation)
    {
        var bar = new ScrollBar { Orientation = orientation, Minimum = 0, SmallChange = 20, Visibility = Visibility.Hidden, Focusable = false };
        bar.ValueChanged += (_, e) =>
        {
            if (_updatingBars) return;
            _grid.Offset = orientation == Orientation.Vertical ? new Vector(_grid.Offset.X, e.NewValue) : new Vector(e.NewValue, _grid.Offset.Y);
        };
        return bar;
    }

    private Button CreateTabButton(string glyph, string toolTip, int direction)
    {
        var button = new Button { Content = glyph, ToolTip = toolTip, Focusable = false, IsEnabled = false };
        button.SetResourceReference(StyleProperty, "ToolButton");
        button.Width = 24;
        button.Height = 24;
        button.FontSize = 10;
        button.Click += (_, _) => _tabScroller.ScrollToHorizontalOffset(_tabScroller.HorizontalOffset + direction * Math.Max(80, _tabScroller.ViewportWidth * 0.6));
        return button;
    }

    // ---- コピー・キー ----

    private ContextMenu CreateMenu()
    {
        var copy = new MenuItem { Header = "コピー", InputGestureText = "Ctrl+C" };
        copy.Click += (_, _) => Copy();
        var all = new MenuItem { Header = "すべて選択", InputGestureText = "Ctrl+A" };
        all.Click += (_, _) => _grid.SelectAll();
        var menu = new ContextMenu();
        menu.Items.Add(copy);
        menu.Items.Add(all);
        menu.Opened += (_, _) => copy.IsEnabled = all.IsEnabled = _grid.Layout is not null;
        return menu;
    }

    internal void Copy()
    {
        if (_grid.Layout is { } layout) CopyText?.Invoke(SheetSelection.ToText(layout, _grid.Selection));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled) e.Handled = HandleKey(e.Key, Keyboard.Modifiers);
    }

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        var page = Math.Max(20, _grid.Viewport.Height - 20);
        switch (key, modifiers)
        {
            case (Key.C or Key.Insert, ModifierKeys.Control):
                Copy();
                return true;
            case (Key.A, ModifierKeys.Control):
                _grid.SelectAll();
                return true;
            case (Key.PageUp, ModifierKeys.Control):
                MoveSheet(-1);
                return true;
            case (Key.PageDown, ModifierKeys.Control):
                MoveSheet(1);
                return true;
            case (Key.PageUp, ModifierKeys.None):
                _grid.Offset -= new Vector(0, page);
                return true;
            case (Key.PageDown, ModifierKeys.None):
                _grid.Offset += new Vector(0, page);
                return true;
            case (Key.Home, ModifierKeys.Control):
                _grid.Offset = default;
                return true;
            case (Key.End, ModifierKeys.Control):
                _grid.Offset = new Vector(_grid.Offset.X, double.MaxValue);
                return true;
            case (Key.D0 or Key.NumPad0, ModifierKeys.Control):
                _grid.SetZoom(1);
                return true;
            default:
                return false;
        }
    }

    // ---- 確認用 ----

    /// <summary>
    /// 画面を出さずに描く（確認用）。width × height（DIP）、scale は物理ピクセルの倍率、topRow・leftColumn は送る先のセル。
    /// theme は色と部品の見た目のリソース（アプリの外で呼ぶ時）。
    /// </summary>
    internal static BitmapSource Capture(string path, int width, int height, int sheet = 0, int topRow = 0, int leftColumn = 0, double zoom = 1,
        CellRange? selection = null, double scale = 1, ResourceDictionary? theme = null)
    {
        var workbook = SheetReader.Open(path, CancellationToken.None);
        var view = new SheetView { Width = width, Height = height };
        if (theme is not null) view.Resources = theme;
        view.Show(workbook, SheetLayout.Create(workbook.ReadSheet(sheet, CancellationToken.None), CancellationToken.None), sheet);
        VisualTreeHelper.SetRootDpi(view, new DpiScale(scale, scale));
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        view._grid.SetZoom(zoom);
        if (view._grid.Layout is { } layout)
        {
            var (frozenRows, frozenColumns) = view._grid.EffectiveFrozen;
            view._grid.Offset = new Vector(
                (layout.Columns.PositionOf(leftColumn) - layout.Columns.PositionOf(frozenColumns)) * zoom,
                (layout.Rows.PositionOf(topRow) - layout.Rows.PositionOf(frozenRows)) * zoom);
        }
        if (selection is { } range) view._grid.SelectCells((range.Top, range.Left), range.Bottom, range.Right);
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(view);
        bitmap.Freeze();
        return bitmap;
    }

    // ---- 組み立ての小道具 ----

    private static void Add(Grid grid, UIElement child, int row, int column)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static Border Lined(UIElement child, Thickness thickness)
    {
        var border = new Border { Child = child, BorderThickness = thickness };
        border.SetResourceReference(Border.BorderBrushProperty, "ChromeBorderBrush");
        return border;
    }
}
