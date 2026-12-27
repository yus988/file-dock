using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FileDock.App.Docking;

/// <summary>
/// タブ見出し 1 つ: アイコン + 表示名 + 閉じるボタン（アクティブ・ホバー時に表示。幅は常に確保）。
/// ロック中は閉じるボタンの場所に錠の字形を常に出す（同じ幅。DESIGN 4.1）。
/// アクティブなタブは上端に線（アクティブなグループならアクセント色、それ以外は灰色）。
/// </summary>
internal sealed class DockTabHeader : Border
{
    private readonly Rectangle _topLine;
    private readonly TextBlock _text;
    private readonly Button _close;
    private readonly TextBlock _lock;
    private bool _isActive;
    private bool _isGroupActive;

    public DockTabHeader(DockItem item, DockGroupControl owner)
    {
        Item = item;
        Owner = owner;
        Height = 30;
        Padding = new Thickness(10, 0, 4, 0);
        BorderThickness = new Thickness(0, 0, 1, 0);
        SetResourceReference(BorderBrushProperty, "DockBorderBrush");
        Background = Brushes.Transparent;
        SnapsToDevicePixels = true;

        var grid = new Grid();
        // 名前の列だけが縮む（タブ帯に収まらず同じ幅に縮めたとき。DockTabPanel）
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(DockItem.Icon)) { Source = item });
        grid.Children.Add(icon);

        _text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        _text.SetBinding(TextBlock.TextProperty, new Binding(nameof(DockItem.Title)) { Source = item });
        Grid.SetColumn(_text, 1);
        grid.Children.Add(_text);

        _close = new Button { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Hidden };
        _close.SetResourceReference(StyleProperty, "DockTabCloseButton");
        _close.Click += (_, _) => owner.Manager.RequestClose(item);
        Grid.SetColumn(_close, 2);
        grid.Children.Add(_close);

        // 閉じるボタンと同じ大きさ・余白（切り替えてもタブの幅を変えない）
        _lock = new TextBlock
        {
            Text = "\uE72E",
            Width = 18,
            Height = 18,
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 4, 0, 0),
            ToolTip = "ロック中のタブ",
            Visibility = Visibility.Hidden,
        };
        _lock.SetResourceReference(TextBlock.FontFamilyProperty, "GlyphFont");
        _lock.SetResourceReference(TextBlock.ForegroundProperty, "DockGlyphBrush");
        Grid.SetColumn(_lock, 2);
        grid.Children.Add(_lock);

        _topLine = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-10, 0, -4, 0), IsHitTestVisible = false };
        Grid.SetColumnSpan(_topLine, 3);
        grid.Children.Add(_topLine);

        Child = grid;
        SetBinding(ToolTipProperty, new Binding(nameof(DockItem.ToolTip)) { Source = item });

        MouseEnter += (_, _) => UpdateVisual();
        MouseLeave += (_, _) => UpdateVisual();
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DockItem.IsLocked)) UpdateVisual();
        };
        UpdateVisual();
    }

    public DockItem Item { get; }

    public DockGroupControl Owner { get; }

    public void SetState(bool isActive, bool isGroupActive)
    {
        if (_isActive == isActive && _isGroupActive == isGroupActive) return;
        _isActive = isActive;
        _isGroupActive = isGroupActive;
        UpdateVisual();
    }

    private void UpdateVisual()
    {
        var hover = IsMouseOver;
        if (_isActive) SetResourceReference(BackgroundProperty, "DockTabActiveBrush");
        else if (hover) SetResourceReference(BackgroundProperty, "DockTabHoverBrush");
        else Background = Brushes.Transparent;

        if (_isActive) _topLine.SetResourceReference(Shape.FillProperty, _isGroupActive ? "DockAccentBrush" : "DockInactiveLineBrush");
        else _topLine.Fill = Brushes.Transparent;
        // アクティブなグループの枠（2px）の上端と重ならないよう、その内側に引く
        _topLine.Margin = new Thickness(-10, _isActive && _isGroupActive ? 2 : 0, -4, 0);

        _text.SetResourceReference(TextBlock.ForegroundProperty, _isActive ? "DockTabActiveTextBrush" : "DockTabTextBrush");
        _lock.Visibility = Item.IsLocked ? Visibility.Visible : Visibility.Hidden;
        _close.Visibility = !Item.IsLocked && (_isActive || hover) ? Visibility.Visible : Visibility.Hidden;
    }
}

/// <summary>
/// グループ 1 つ（DESIGN 4.1）: タブ帯（1 行 30px。同じ幅の格子に並べて折り返し、最大行数を超えたらホイールで横スクロール + 右端の「▾」）+ 中身。
/// 中身は全タブの View を子に持ち、アクティブ以外は Collapsed にする（作り直さない）。
/// </summary>
internal sealed class DockGroupControl : Grid
{
    public const double StripHeight = 30;

    private readonly Grid _strip;
    private readonly DockTabPanel _tabs;
    private readonly Button _overflow;
    private readonly Button _newTab;
    private readonly Border _activeFrame;
    private readonly Grid _content;
    private readonly Dictionary<DockItem, DockTabHeader> _headers = new();

    public DockGroupControl(DockManager manager, DockGroup group)
    {
        Manager = manager;
        Group = group;
        // タブ帯の高さは行数で変わる（DockTabPanel。行数は幅だけで決まる）
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _strip = new Grid();
        _strip.SetResourceReference(BackgroundProperty, "DockBackgroundBrush");
        _strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        // タブ帯の下端の線（アクティブなタブの白い背景で隠れ、中身とつながって見える）
        var baseLine = new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        baseLine.SetResourceReference(Shape.FillProperty, "DockBorderBrush");
        SetColumnSpan(baseLine, 3);
        _strip.Children.Add(baseLine);

        _tabs = new DockTabPanel { Wrap = manager.WrapTabs, MaxRows = manager.MaxTabRows, TabWidth = manager.TabWidth, MinHeight = StripHeight };
        _tabs.PreviewMouseWheel += OnStripWheel;
        _tabs.Arranged += (_, _) => UpdateOverflow();
        _strip.Children.Add(_tabs);
        // 離れてすぐ戻ることがあるので、少し待ってから並べ直す
        var leave = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(300) };
        leave.Tick += (_, _) =>
        {
            leave.Stop();
            _tabs.IsPointerOver = _strip.IsMouseOver;
        };
        _strip.MouseEnter += (_, _) =>
        {
            leave.Stop();
            _tabs.IsPointerOver = true;
        };
        _strip.MouseLeave += (_, _) => leave.Start();

        _overflow = new Button { Visibility = Visibility.Hidden, Height = StripHeight, VerticalAlignment = VerticalAlignment.Top };
        _overflow.SetResourceReference(StyleProperty, "DockOverflowButton");
        _overflow.Click += OnOverflowClick;
        SetColumn(_overflow, 2);
        _strip.Children.Add(_overflow);

        // 新しいタブ（フォルダ・タグのタブのグループだけ。DESIGN 4.1）。ツールチップのとおり、タブ帯の上で Ctrl+V でもクリップボードのパスを開く
        _newTab = new Button
        {
            Content = "",
            Width = 24,
            FontSize = 11,
            Height = StripHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            ToolTip = "新しいタブ（Ctrl+T）\nタブ帯の上で Ctrl+V: クリップボードのパスを新しいタブで開く",
        };
        _newTab.SetResourceReference(StyleProperty, "DockOverflowButton");
        _newTab.Click += (_, _) => Manager.NewTabRequested?.Invoke(Group);
        SetColumn(_newTab, 1);
        _strip.Children.Add(_newTab);
        Children.Add(_strip);

        _content = new Grid { ClipToBounds = true };
        var contentBorder = new Border { BorderThickness = new Thickness(1, 0, 1, 1), Child = _content };
        contentBorder.SetResourceReference(Border.BackgroundProperty, "ContentBackgroundBrush");
        contentBorder.SetResourceReference(Border.BorderBrushProperty, "DockBorderBrush");
        SetRow(contentBorder, 1);
        Children.Add(contentBorder);
        ContentBorder = contentBorder;

        // アクティブなグループの枠（2026-10-18 ユーザー指示: どのペインで操作するのか分かりやすく）。重ねて描くだけで、配置は動かさない
        _activeFrame = new Border { BorderThickness = new Thickness(2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _activeFrame.SetResourceReference(Border.BorderBrushProperty, ActivePaneFrameBrushKey);
        SetRowSpan(_activeFrame, 2);
        Children.Add(_activeFrame);

        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if ((bool)e.NewValue) Manager.SetActiveGroup(Group, fromFocus: true);
        };
        contentBorder.PreviewMouseDown += (_, _) => Manager.SetActiveGroup(Group, fromFocus: true);
        // クリックでアクティブにしたのにキーボードのフォーカスが別のグループに残ると、キー操作（Ctrl+Shift+N など）が
        // 枠の出ていない方で行われる。押した処理が済んだ後、フォーカスがこのグループに無ければ、アクティブなタブへ移す
        PreviewMouseDown += (_, _) => Dispatcher.InvokeAsync(SyncKeyboardFocus, System.Windows.Threading.DispatcherPriority.Input);

        // 右ボタンを押したままのホイールでタブを切り替える（DESIGN 4.9。タブ帯・中身のどちらの上でも）
        PreviewMouseRightButtonDown += (_, _) => Manager.TabWheelSwitchedWhileRightDown = false;
        PreviewMouseWheel += OnRightButtonWheel;
        PreviewMouseRightButtonUp += OnRightButtonUpAfterWheel;
    }

    public DockManager Manager { get; }

    public DockGroup Group { get; }

    public FrameworkElement Strip => _strip;

    public FrameworkElement ContentBorder { get; }

    public IEnumerable<DockTabHeader> Headers => Group.Items.Select(i => _headers.GetValueOrDefault(i)).OfType<DockTabHeader>();

    /// <summary>モデル（タブの並び・アクティブ）に合わせて見出しと中身をそろえる。</summary>
    public void Sync()
    {
        foreach (var gone in _headers.Keys.Where(i => !ReferenceEquals(i.Group, Group)).ToList()) _headers.Remove(gone);
        _tabs.Children.Clear();
        foreach (var item in Group.Items)
        {
            if (!_headers.TryGetValue(item, out var header))
            {
                header = new DockTabHeader(item, this);
                Manager.Drag.Attach(header);
                _headers[item] = header;
            }
            _tabs.Children.Add(header);
        }

        // 中身: 他のグループ（別ウィンドウを含む）から来た View はそこから外して入れる
        var wanted = Group.Items.Select(i => i.Content).OfType<UIElement>().ToList();
        foreach (var child in _content.Children.OfType<UIElement>().ToList())
        {
            if (!wanted.Contains(child)) _content.Children.Remove(child);
        }
        foreach (var element in wanted)
        {
            if (_content.Children.Contains(element)) continue;
            Detach(element);
            _content.Children.Add(element);
        }
        UpdateState();
    }

    /// <summary>確認用（キャプチャモード）: タブ帯にマウスがある・ないのと同じにする。</summary>
    internal void SetPointerOverForCapture(bool over) => _tabs.IsPointerOver = over;

    /// <summary>タブの並べ方の設定（DockManager.SetTabStripOptions）を反映する。</summary>
    public void ApplyTabStripOptions()
    {
        _tabs.Wrap = Manager.WrapTabs;
        _tabs.MaxRows = Manager.MaxTabRows;
        _tabs.TabWidth = Manager.TabWidth;
    }

    /// <summary>中身をこのコントロールから外す（グループが消えたとき）。</summary>
    public void DetachAll()
    {
        _content.Children.Clear();
        _tabs.Children.Clear();
        _headers.Clear();
    }

    internal static void Detach(UIElement element)
    {
        if (element is FrameworkElement { Parent: Panel p }) p.Children.Remove(element);
        else if (element is FrameworkElement { Parent: Decorator d } && ReferenceEquals(d.Child, element)) d.Child = null;
        else if (element is FrameworkElement { Parent: ContentControl c } && ReferenceEquals(c.Content, element)) c.Content = null;
    }

    /// <summary>アクティブなペインの枠の色（アプリのリソース。設定 ActivePaneFrameColor から MainWindow が入れる。null なら枠を出さない）。</summary>
    public const string ActivePaneFrameBrushKey = "ActivePaneFrameBrush";

    /// <summary>マウスの下にあるタブ帯のグループ（タブ帯の上でなければ null）。</summary>
    public static DockGroupControl? StripUnderMouse()
    {
        for (var d = Mouse.DirectlyOver as DependencyObject; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is DockGroupControl g) return g._strip.IsMouseOver ? g : null;
        }
        return null;
    }

    private void SyncKeyboardFocus()
    {
        if (!IsVisible || IsKeyboardFocusWithin || !ReferenceEquals(Manager.ActiveGroup, Group)) return;
        // メニュー・ドラッグ中などの別のウィンドウ（Popup を含む）にフォーカスがあるときは触らない
        if (Keyboard.FocusedElement is DependencyObject focused && Window.GetWindow(focused) is { } w && !ReferenceEquals(w, Window.GetWindow(this))) return;
        if (Mouse.Captured is not null) return;
        if (Group.ActiveItem is { } item) Manager.Activate(item, focus: true);
    }

    /// <summary>アクティブなタブ・グループの表示を更新する（構造は変えない）。</summary>
    public void UpdateState()
    {
        var groupActive = ReferenceEquals(Manager.ActiveGroup, Group);
        _activeFrame.Visibility = groupActive && TryFindResource(ActivePaneFrameBrushKey) is Brush ? Visibility.Visible : Visibility.Collapsed;
        _newTab.Visibility = Manager.NewTabRequested is not null && (Group.Items.Count == 0 || Group.Items.Any(i => i.IsDocument))
            ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in Group.Items)
        {
            var active = ReferenceEquals(item, Group.ActiveItem);
            if (_headers.TryGetValue(item, out var header)) header.SetState(active, groupActive);
            if (item.Content is UIElement element && ReferenceEquals(VisualTreeHelper.GetParent(element), _content))
                element.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        if (Group.ActiveItem is { } a && _headers.TryGetValue(a, out var h)) _tabs.KeepVisible(h);
    }

    private void UpdateOverflow()
    {
        _overflow.Visibility = _tabs.IsOverflowing ? Visibility.Visible : Visibility.Hidden;
    }

    private void OnStripWheel(object sender, MouseWheelEventArgs e)
    {
        _tabs.ScrollBy(-e.Delta / 2.0);
        e.Handled = true;
    }

    private void OnRightButtonWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.RightButton != MouseButtonState.Pressed || e.Delta == 0) return;
        e.Handled = true;
        var items = Group.Items;
        if (items.Count < 2) return;
        var index = Group.ActiveItem is { } active ? items.ToList().IndexOf(active) : 0;
        var next = items[(index + (e.Delta > 0 ? -1 : 1) + items.Count) % items.Count];
        Manager.Activate(next, focus: true);
        Manager.TabWheelSwitchedWhileRightDown = true;
    }

    private void OnRightButtonUpAfterWheel(object sender, MouseButtonEventArgs e)
    {
        if (!Manager.TabWheelSwitchedWhileRightDown) return;
        Manager.TabWheelSwitchedWhileRightDown = false;
        // ホイールで切り替えた後の離しでは右クリックメニュー（タブ・一覧のシェルメニュー）を出さない
        e.Handled = true;
    }

    private void OnOverflowClick(object sender, RoutedEventArgs e) => OpenOverflowMenu();

    /// <summary>
    /// 確認用（キャプチャモード）: 「▾」と同じ全タブの一覧を開く。filter は絞り込み欄に入れる文字、
    /// screen は出す位置（画面の座標。DIP。省略時は「▾」の下）。
    /// </summary>
    internal ContextMenu OpenOverflowMenuForCapture(string? filter = null, Point? screen = null)
    {
        var menu = OpenOverflowMenu(screen);
        if (filter is not null && menu.Items.Count > 0 && menu.Items[0] is MenuItem { Header: TextBox box }) box.Text = filter;
        return menu;
    }

    private ContextMenu OpenOverflowMenu(Point? screen = null)
    {
        var menu = new ContextMenu { PlacementTarget = _overflow, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (screen is { } at)
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint;
            menu.HorizontalOffset = at.X;
            menu.VerticalOffset = at.Y;
        }

        // 先頭に絞り込み欄（タブ名・パスの部分一致。DESIGN 4.1）。項目としては選べない入れ物に入れる
        var filter = new TextBox { Width = 260, Padding = new Thickness(4, 2, 4, 2), ToolTip = "タブ名・パスで絞り込み" };
        var filterHost = new MenuItem { Header = filter, StaysOpenOnClick = true, Focusable = false, Template = FilterHostTemplate };
        menu.Items.Add(filterHost);

        var entries = new List<(DockItem Item, MenuItem MenuItem)>();
        foreach (var item in Group.Items)
        {
            var mi = new MenuItem
            {
                Header = item.Title,
                ToolTip = item.ToolTip,
                IsChecked = ReferenceEquals(item, Group.ActiveItem),
                Icon = item.Icon is { } icon ? new Image { Source = icon, Width = 16, Height = 16 } : null,
            };
            mi.Click += (_, _) => Manager.Activate(item, focus: true);
            menu.Items.Add(mi);
            entries.Add((item, mi));
        }
        var none = new MenuItem { Header = "一致するタブはありません", IsEnabled = false, Visibility = Visibility.Collapsed };
        menu.Items.Add(none);

        filter.TextChanged += (_, _) =>
        {
            var any = false;
            foreach (var (item, mi) in entries)
            {
                var match = TabFilter.Matches(item.Title, item.ToolTip, filter.Text);
                mi.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                any |= match;
            }
            none.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        };
        filter.PreviewKeyDown += (_, e) =>
        {
            var first = entries.Select(x => x.MenuItem).FirstOrDefault(m => m.Visibility == Visibility.Visible);
            if (e.Key == Key.Down && first is not null)
            {
                first.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && first is not null)
            {
                var item = entries.First(x => ReferenceEquals(x.MenuItem, first)).Item;
                menu.IsOpen = false;
                Manager.Activate(item, focus: true);
                e.Handled = true;
            }
        };
        menu.Opened += (_, _) => menu.Dispatcher.InvokeAsync(() => Keyboard.Focus(filter), System.Windows.Threading.DispatcherPriority.Input);
        menu.IsOpen = true;
        return menu;
    }

    /// <summary>絞り込み欄の入れ物（メニュー項目の見た目・ハイライトを出さない）。</summary>
    private static readonly ControlTemplate FilterHostTemplate = CreateFilterHostTemplate();

    private static ControlTemplate CreateFilterHostTemplate()
    {
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(HeaderedItemsControl.HeaderProperty));
        presenter.SetValue(MarginProperty, new Thickness(4, 1, 4, 4));
        var template = new ControlTemplate(typeof(MenuItem)) { VisualTree = presenter };
        template.Seal();
        return template;
    }

    // ---- ヒットテスト（ドラッグ）用の矩形 ----

    public Rect BoundsIn(Visual ancestor) => RectIn(this, ancestor);

    public Rect StripBoundsIn(Visual ancestor) => RectIn(_strip, ancestor);

    public Rect ContentBoundsIn(Visual ancestor) => RectIn(ContentBorder, ancestor);

    public IReadOnlyList<Rect> TabBoundsIn(Visual ancestor) => Headers.Where(h => h.IsVisible).Select(h => RectIn(h, ancestor)).ToList();

    private static Rect RectIn(FrameworkElement element, Visual ancestor)
    {
        if (!element.IsVisible || !ancestor.IsAncestorOf(element)) return Rect.Empty;
        return element.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }
}
