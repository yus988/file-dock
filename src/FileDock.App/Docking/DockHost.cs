using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Docking;

/// <summary>ドラッグ中に描くもの（行き先のハイライト・挿入マーカー・ゴースト）。座標は DockHost.Surface 基準。</summary>
internal sealed record DockPreview(Rect Highlight, Rect Marker, Point Cursor, string GhostText, ImageSource? GhostIcon);

/// <summary>
/// 1 ウィンドウ分のドッキングの木を描く（DESIGN 4.1）。分割は Grid + GridSplitter（最小 120px）、グループは DockGroupControl。
/// 構造が変わったら作り直すが、DockGroupControl と中身の View は使い回す。
/// </summary>
internal sealed class DockHost : Border
{
    public const double MinPaneSize = 120;
    public const double SplitterSize = 4;

    private readonly DockManager _manager;
    private readonly Dictionary<DockGroup, DockGroupControl> _groups = new();
    private readonly List<Grid> _grids = [];
    private DockPreviewAdorner? _adorner;
    private DockLayout _layout;

    public DockHost(DockManager manager, DockLayout layout)
    {
        _manager = manager;
        _layout = layout;
        SetResourceReference(BackgroundProperty, "DockBackgroundBrush");
        Surface = new Grid();
        Child = new AdornerDecorator { Child = Surface };
        Rebuild();
    }

    /// <summary>木を載せる面（ヒットテスト・プレビューの座標の基準）。</summary>
    public Grid Surface { get; }

    public DockLayout Layout
    {
        get => _layout;
        set
        {
            _layout = value;
            Rebuild();
        }
    }

    public IEnumerable<DockGroupControl> GroupControls => _layout.Groups.Select(g => _groups.GetValueOrDefault(g)).OfType<DockGroupControl>();

    public DockGroupControl? ControlOf(DockGroup group) => _groups.GetValueOrDefault(group);

    public void Rebuild()
    {
        // 作り直しでフォーカスのある要素が一度ツリーから外れるので、後で戻す
        var focused = Keyboard.FocusedElement as UIElement;
        var hadFocus = focused is not null && IsAncestorOf(focused);

        foreach (var grid in _grids) grid.Children.Clear();
        _grids.Clear();
        Surface.Children.Clear();

        var alive = _layout.Groups.ToHashSet();
        foreach (var (group, control) in _groups.ToList())
        {
            if (alive.Contains(group)) continue;
            control.DetachAll();
            _groups.Remove(group);
        }

        Surface.Children.Add(Build(_layout.Root));

        if (hadFocus && focused is not null)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (focused.IsVisible && IsAncestorOf(focused) && !focused.IsKeyboardFocusWithin) focused.Focus();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>アクティブなタブ・グループの表示だけを更新する。</summary>
    public void UpdateStates()
    {
        foreach (var c in _groups.Values) c.UpdateState();
    }

    private UIElement Build(DockNode node)
    {
        if (node is DockGroup group)
        {
            if (!_groups.TryGetValue(group, out var control))
            {
                control = new DockGroupControl(_manager, group);
                _groups[group] = control;
            }
            DockGroupControl.Detach(control);
            control.Sync();
            return control;
        }

        var split = (DockSplit)node;
        var horizontal = split.Orientation == DockOrientation.Horizontal;
        var grid = new Grid();
        _grids.Add(grid);
        for (var i = 0; i < split.Children.Count; i++)
        {
            if (i > 0)
            {
                var splitter = new GridSplitter
                {
                    ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows,
                    Cursor = horizontal ? Cursors.SizeWE : Cursors.SizeNS,
                };
                splitter.SetResourceReference(StyleProperty, "DockSplitter");
                splitter.DragCompleted += (_, _) => StoreRatios(split, grid);
                AddCell(grid, horizontal, splitter, new GridLength(SplitterSize), 0);
            }
            var child = Build(split.Children[i]);
            AddCell(grid, horizontal, child, new GridLength(split.Ratios[i], GridUnitType.Star), MinPaneSize);
        }
        return grid;
    }

    private static void AddCell(Grid grid, bool horizontal, UIElement element, GridLength size, double min)
    {
        if (horizontal)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = size, MinWidth = min });
            Grid.SetColumn(element, grid.ColumnDefinitions.Count - 1);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = size, MinHeight = min });
            Grid.SetRow(element, grid.RowDefinitions.Count - 1);
        }
        grid.Children.Add(element);
    }

    /// <summary>スプリッターを動かした後の実際の大きさをモデルの比率へ戻す（保存用）。</summary>
    private static void StoreRatios(DockSplit split, Grid grid)
    {
        var sizes = split.Orientation == DockOrientation.Horizontal
            ? grid.ColumnDefinitions.Where((_, i) => i % 2 == 0).Select(c => c.ActualWidth).ToList()
            : grid.RowDefinitions.Where((_, i) => i % 2 == 0).Select(r => r.ActualHeight).ToList();
        split.SetRatios(sizes);
    }

    // ---- ドロップ先の判定 ----

    /// <summary>
    /// Surface 上の点 → ドロップ先とプレビュー（行き先が無い・何も変わらない場合は null）。
    /// isNew: dragged は木の外の新しいアイテム（パネル項目のドラッグ。見出しの表示にだけ使う）。
    /// noOpActivates: 何も変わらない行き先でも、dragged のグループ（この Surface 上にあれば）を「アクティブにするだけ」の行き先として返す
    /// （既に開いているタグのタブをパネルからドラッグしたとき。DESIGN 4.1）。
    /// </summary>
    public (DockDropTarget Target, DockPreview Preview)? Resolve(Point p, DockItem dragged, bool isNew = false, bool noOpActivates = false)
    {
        var host = new Rect(0, 0, Surface.ActualWidth, Surface.ActualHeight);
        var layout = _layout;
        var source = _manager.LayoutOf(dragged);

        (DockDropTarget, DockPreview)? Result(DockDropTarget target, Rect highlight, Rect marker)
        {
            if (isNew)
            {
                if (!DockPlacement.CanPlace(target)) return null;
            }
            else if (source is null)
            {
                return null;
            }
            else if (DockOperations.IsNoOp(source, dragged, layout, target))
            {
                if (!noOpActivates || dragged.Group is not { } own || GroupControls.FirstOrDefault(c => ReferenceEquals(c.Group, own)) is not { } ownControl)
                    return null;
                return (new DockDropTarget(DockZone.Center, own), new DockPreview(ownControl.BoundsIn(Surface), Rect.Empty, p, dragged.Title, dragged.Icon));
            }
            return (target, new DockPreview(highlight, marker, p, dragged.Title, dragged.Icon));
        }

        // タイトルバーの帯（Surface の真上）= ウィンドウ全体の上端。タブ帯の上端と重ねない（並べ替えのつもりが全体の分割にならないように）
        if (p.Y < 0 && p.Y >= -WindowTitleBar.BarHeight && p.X >= 0 && p.X <= host.Width)
            return Result(new DockDropTarget(DockZone.RootTop), DockZoneMath.PreviewRect(DockZone.RootTop, Rect.Empty, host), Rect.Empty);
        if (!host.Contains(p)) return null;

        foreach (var control in GroupControls)
        {
            var strip = control.StripBoundsIn(Surface);
            if (!strip.Contains(p)) continue;
            var tabs = control.TabBoundsIn(Surface);
            var index = DockZoneMath.TabInsertIndex(tabs, p.X);
            var x = Math.Clamp(DockZoneMath.TabMarkerX(tabs, index, strip), strip.Left + 1, strip.Right - 1);
            var marker = new Rect(x - 1, strip.Top + 3, 2, strip.Height - 6);
            return Result(new DockDropTarget(DockZone.Tab, control.Group, index), strip, marker);
        }

        // 上端の細い帯はタブ帯の上（ここまで来るのはスプリッターの上など）でだけ効く
        if (DockZoneMath.RootZone(host, p) is { } edge) return Result(new DockDropTarget(edge), DockZoneMath.PreviewRect(edge, Rect.Empty, host), Rect.Empty);

        foreach (var control in GroupControls)
        {
            var content = control.ContentBoundsIn(Surface);
            if (!content.Contains(p)) continue;
            // 空のグループは分割せず中へ入れる（DockOperations.Move と同じ）
            var zone = control.Group.Items.Count == 0 ? DockZone.Center : DockZoneMath.ContentZone(content, p);
            return Result(new DockDropTarget(zone, control.Group), DockZoneMath.PreviewRect(zone, control.BoundsIn(Surface), host), Rect.Empty);
        }
        return null;
    }

    /// <summary>キャプチャ用: その行き先になる Surface 上の点（グループの中身の端 10%・中央、タブ帯の挿入位置など）。</summary>
    public Point? PointFor(DockZone zone, DockGroup? group, int tabIndex)
    {
        var host = new Rect(0, 0, Surface.ActualWidth, Surface.ActualHeight);
        switch (zone)
        {
            case DockZone.RootLeft: return new Point(6, host.Height / 2);
            case DockZone.RootRight: return new Point(host.Width - 6, host.Height / 2);
            case DockZone.RootTop: return new Point(host.Width / 2, -WindowTitleBar.BarHeight / 2);
            case DockZone.RootBottom: return new Point(host.Width / 2, host.Height - 6);
        }
        if (group is null || ControlOf(group) is not { } control) return null;
        if (zone == DockZone.Tab)
        {
            var strip = control.StripBoundsIn(Surface);
            var tabs = control.TabBoundsIn(Surface);
            var x = tabs.Count == 0 ? strip.Left + 20
                : tabIndex <= 0 ? tabs[0].Left + 4
                : tabIndex >= tabs.Count ? tabs[^1].Right + 8
                : tabs[tabIndex].Left + 4;
            return new Point(Math.Min(x, strip.Right - 26), strip.Top + strip.Height / 2);
        }
        var c = control.ContentBoundsIn(Surface);
        // ルートの帯（24px）にかからないよう、端から 10% かつ 30px 以上内側
        double In(double size) => Math.Max(size * 0.1, Math.Min(30, size * 0.19));
        return zone switch
        {
            DockZone.Left => new Point(c.Left + In(c.Width), c.Top + c.Height / 2),
            DockZone.Right => new Point(c.Right - In(c.Width), c.Top + c.Height / 2),
            DockZone.Top => new Point(c.Left + c.Width / 2, c.Top + In(c.Height)),
            DockZone.Bottom => new Point(c.Left + c.Width / 2, c.Bottom - In(c.Height)),
            DockZone.Center => new Point(c.Left + c.Width / 2, c.Top + c.Height / 2),
            _ => null,
        };
    }

    // ---- プレビュー ----

    public void ShowPreview(DockPreview? preview)
    {
        if (preview is null)
        {
            _adorner?.Update(null);
            return;
        }
        if (_adorner is null)
        {
            var layer = AdornerLayer.GetAdornerLayer(Surface);
            if (layer is null) return;
            _adorner = new DockPreviewAdorner(Surface);
            layer.Add(_adorner);
        }
        _adorner.Update(preview);
    }
}

/// <summary>ドラッグ中の行き先（半透明のアクセント色 + 枠）、タブの挿入マーカー、カーソル付近のゴースト（DESIGN 4.12: Adorner で描く）。</summary>
internal sealed class DockPreviewAdorner : Adorner
{
    private static readonly Brush Fill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x0A, 0x84, 0xFF)));
    private static readonly Pen Border = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x0A, 0x84, 0xFF)), 1.5));
    private static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)));
    private static readonly Brush GhostFill = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)));
    private static readonly Pen GhostBorder = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0x0A, 0x84, 0xFF)), 1));
    private static readonly Brush GhostText = Freeze(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x34)));

    private DockPreview? _preview;

    public DockPreviewAdorner(UIElement adorned) : base(adorned)
    {
        IsHitTestVisible = false;
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    public void Update(DockPreview? preview)
    {
        if (Equals(_preview, preview)) return;
        _preview = preview;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_preview is not { } p) return;
        if (!p.Highlight.IsEmpty)
        {
            var r = p.Highlight;
            r.Inflate(-2, -2);
            if (r.Width > 0 && r.Height > 0) dc.DrawRoundedRectangle(Fill, Border, r, 3, 3);
        }
        if (!p.Marker.IsEmpty) dc.DrawRectangle(Accent, null, p.Marker);

        // ゴースト: 半透明のタブ見出し
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = new FormattedText(p.GhostText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI, Yu Gothic UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12.5, GhostText, dpi)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxTextWidth = 220,
        };
        var iconWidth = p.GhostIcon is null ? 0 : 22;
        var width = text.Width + iconWidth + 20;
        var origin = new Point(p.Cursor.X + 12, p.Cursor.Y + 10);
        var size = AdornedElement.RenderSize;
        if (origin.X + width > size.Width) origin.X = Math.Max(0, p.Cursor.X - width - 6);
        if (origin.Y + 26 > size.Height) origin.Y = Math.Max(0, p.Cursor.Y - 32);
        var box = new Rect(origin, new Size(width, 26));
        dc.PushOpacity(0.92);
        dc.DrawRoundedRectangle(GhostFill, GhostBorder, box, 4, 4);
        if (p.GhostIcon is { } icon) dc.DrawImage(icon, new Rect(box.Left + 10, box.Top + 5, 16, 16));
        dc.DrawText(text, new Point(box.Left + 10 + iconWidth, box.Top + (26 - text.Height) / 2));
        dc.Pop();
    }
}
