using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileDock.App.Views;

/// <summary>
/// 固定サイズのセルを左から右へ折り返して並べる仮想化パネル（アイコン・タイル表示、DESIGN 4.3.1）。
/// 見えている行と前後数行だけ要素を作り、外れた要素は再利用する。縦スクロールのみ（IScrollInfo、ピクセル単位）。
/// ホイールは目標位置へなめらかに追従する。
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    private const int BufferRows = 2;
    private const double WheelPixelsPerNotch = 120;

    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(
        nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private Size _extent;
    private Size _viewport;
    private Point _offset;
    private int _columns = 1;
    private bool _measured;
    private int _firstRealized;
    private int _lastRealized = -1;

    // なめらかなホイールスクロール
    private double _wheelTarget = double.NaN;
    private TimeSpan _lastFrame;
    private bool _animating;

    public VirtualizingWrapPanel()
    {
        // 項目の無い所もヒットテストに入るように（空き部分の右クリック・ダブルクリック・ドロップ）
        Background = Brushes.Transparent;
        Unloaded += (_, _) => StopAnimation();
    }

    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    /// <summary>確認用: 要素を作った範囲と要素数。</summary>
    internal string DebugState => $"realized={_firstRealized}..{_lastRealized} children={InternalChildren.Count} offset={_offset.Y:F0}";

    /// <summary>1 行の列数（直近の配置）。</summary>
    public int ColumnCount => _columns;

    /// <summary>見えている行数（PageUp/PageDown 用。最低 1）。</summary>
    public int VisibleRowCount => Math.Max(1, (int)Math.Floor(_viewport.Height / Math.Max(1, ItemHeight)));

    /// <summary>上端に（一部でも）見えている最初の項目番号。項目が無ければ -1。</summary>
    public int FirstVisibleIndex
    {
        get
        {
            var count = ItemCount;
            if (count == 0) return -1;
            var row = (int)Math.Floor(_offset.Y / Math.Max(1, ItemHeight));
            return Math.Clamp(row * _columns, 0, count - 1);
        }
    }

    /// <summary>index の項目の行が上端に来るようにスクロールする（自動更新後の位置の復元用）。</summary>
    public void ScrollToIndexTop(int index)
    {
        StopAnimation();
        if (index < 0) return;
        SetVerticalOffset(index / Math.Max(1, _columns) * ItemHeight);
    }

    private int ItemCount => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    // ---- 配置 ----

    protected override Size MeasureOverride(Size availableSize)
    {
        // 生成器より先に InternalChildren に触れる（項目のホストとして生成器が結び付くのはここ。触れないと要素が作られない）
        _ = InternalChildren;
        var itemWidth = Math.Max(1, ItemWidth);
        var itemHeight = Math.Max(1, ItemHeight);
        var width = double.IsInfinity(availableSize.Width) ? itemWidth * 4 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? itemHeight * 4 : availableSize.Height;
        var count = ItemCount;

        var columns = WrapLayout.Columns(width, itemWidth);
        if (_measured && columns != _columns && _offset.Y > 0)
        {
            // 列数が変わったら、上端に見えていた項目が上端に残るように位置を換算する（幅の変更でスクロール位置を失わない）
            var row = (int)Math.Floor(_offset.Y / itemHeight);
            var remainder = _offset.Y - row * itemHeight;
            var firstIndex = row * _columns;
            _offset.Y = firstIndex / columns * itemHeight + remainder;
        }
        _columns = columns;
        _measured = true;
        var rows = WrapLayout.Rows(count, _columns);
        UpdateScrollInfo(new Size(width, height), new Size(width, rows * itemHeight));

        var (first, last) = WrapLayout.RealizedRange(_offset.Y, height, itemHeight, _columns, count, BufferRows);
        CleanUp(first, last);
        Realize(first, last, new Size(itemWidth, itemHeight));
        _firstRealized = first;
        _lastRealized = last;

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var generator = ItemContainerGenerator;
        if (generator is null) return finalSize;
        var itemWidth = Math.Max(1, ItemWidth);
        var itemHeight = Math.Max(1, ItemHeight);
        // 余った横幅は左右に分けず左寄せ（エクスプローラーと同じ）
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0)
            {
                child.Arrange(new Rect(-10000, -10000, 0, 0));
                continue;
            }
            var row = index / _columns;
            var col = index % _columns;
            child.Arrange(new Rect(col * itemWidth, row * itemHeight - _offset.Y, itemWidth, itemHeight));
        }
        return finalSize;
    }

    private void Realize(int first, int last, Size cell)
    {
        if (last < first) return;
        var generator = ItemContainerGenerator;
        if (generator is null) return;
        var start = generator.GeneratorPositionFromIndex(first);
        var childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
        using (generator.StartAt(start, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
        {
            for (var index = first; index <= last; index++, childIndex++)
            {
                if (generator.GenerateNext(out var newlyRealized) is not UIElement child) break;
                // 再利用された要素は newlyRealized=false で返る（既に並んでいる要素ならその位置にある）
                if (newlyRealized || childIndex >= InternalChildren.Count || !ReferenceEquals(InternalChildren[childIndex], child))
                {
                    // 念のため: 既にこのパネルの子として別の位置にある要素は外してから入れ直す（二重に入れると例外になる）
                    if (!newlyRealized && VisualTreeHelper.GetParent(child) == this)
                    {
                        var current = InternalChildren.IndexOf(child);
                        if (current >= 0)
                        {
                            RemoveInternalChildRange(current, 1);
                            if (current < childIndex) childIndex--;
                        }
                    }
                    if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                    else InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(cell);
            }
        }
    }

    /// <summary>範囲外になった要素を外す（再利用モードなら次の生成で使い回される）。</summary>
    private void CleanUp(int first, int last)
    {
        var generator = ItemContainerGenerator;
        if (generator is null) return;
        var owner = ItemsControl.GetItemsOwner(this);
        var recycle = owner is not null && GetVirtualizationMode(owner) == VirtualizationMode.Recycling
                      && generator is IRecyclingItemContainerGenerator;
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(position);
            if (index >= first && index <= last && index >= 0) continue;
            // 名前変更中・フォーカスのある要素は外さない（入力中の文字やキーボードの位置を失わないように）
            if (index >= 0 && InternalChildren[i] is UIElement { IsKeyboardFocusWithin: true }) continue;
            if (recycle) ((IRecyclingItemContainerGenerator)generator).Recycle(position, 1);
            else generator.Remove(position, 1);
            RemoveInternalChildRange(i, 1);
        }
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                RemoveChildren(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Move:
                // 移動では Position が新しい位置、OldPosition が要素の残っている元の位置（VirtualizingStackPanel と同じ）
                RemoveChildren(args.OldPosition.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                if (InternalChildren.Count > 0) RemoveInternalChildRange(0, InternalChildren.Count);
                break;
        }
        base.OnItemsChanged(sender, args);
        InvalidateMeasure();
    }

    private void RemoveChildren(int index, int count)
    {
        if (index >= 0 && count > 0 && index < InternalChildren.Count)
            RemoveInternalChildRange(index, Math.Min(count, InternalChildren.Count - index));
    }

    protected override void OnClearChildren()
    {
        base.OnClearChildren();
        _firstRealized = 0;
        _lastRealized = -1;
    }

    /// <summary>ListBox.ScrollIntoView から、要素がまだ無い項目を見せるために呼ばれる。</summary>
    protected override void BringIndexIntoView(int index)
    {
        StopAnimation();
        if (index < 0 || index >= ItemCount) return;
        SetVerticalOffset(WrapLayout.OffsetToReveal(index, _columns, ItemHeight, _offset.Y, _viewport.Height));
        // 要素を作らせる（呼び出し側はこの後に要素の BringIntoView を行う）
        UpdateLayout();
    }

    // ---- IScrollInfo ----

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    private void UpdateScrollInfo(Size viewport, Size extent)
    {
        var changed = viewport != _viewport || extent != _extent;
        _viewport = viewport;
        _extent = extent;
        var max = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > max)
        {
            _offset.Y = max;
            changed = true;
        }
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    public void SetVerticalOffset(double offset)
    {
        var max = Math.Max(0, _extent.Height - _viewport.Height);
        offset = Math.Clamp(double.IsNaN(offset) ? 0 : offset, 0, max);
        if (offset.Equals(_offset.Y)) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetHorizontalOffset(double offset)
    {
        // 横には動かない（列数を幅に合わせる）
    }

    private double LineHeight => Math.Min(Math.Max(16, ItemHeight / 2), 48);

    public void LineUp() => ScrollBy(-LineHeight);
    public void LineDown() => ScrollBy(LineHeight);
    public void PageUp() => ScrollBy(-Math.Max(LineHeight, _viewport.Height - ItemHeight / 2));
    public void PageDown() => ScrollBy(Math.Max(LineHeight, _viewport.Height - ItemHeight / 2));
    public void MouseWheelUp() => SmoothScrollBy(-WheelPixelsPerNotch);
    public void MouseWheelDown() => SmoothScrollBy(WheelPixelsPerNotch);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    private void ScrollBy(double delta)
    {
        StopAnimation();
        SetVerticalOffset(_offset.Y + delta);
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is null || !IsAncestorOf(visual)) return Rect.Empty;
        // セルの位置（子の配置）からスクロール量を決める
        var element = visual as UIElement;
        while (element is not null && !InternalChildren.Contains(element))
            element = VisualTreeHelper.GetParent(element) as UIElement;
        if (element is null) return rectangle;
        var childIndex = InternalChildren.IndexOf(element);
        var index = ItemContainerGenerator?.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0)) ?? -1;
        if (index < 0) return rectangle;
        StopAnimation();
        SetVerticalOffset(WrapLayout.OffsetToReveal(index, _columns, ItemHeight, _offset.Y, _viewport.Height));
        var row = index / _columns;
        var col = index % _columns;
        return new Rect(col * ItemWidth, row * ItemHeight - _offset.Y, ItemWidth, ItemHeight);
    }

    // ---- なめらかなホイール ----

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // Ctrl+ホイール（表示モードの切替）は FolderView 側が先に処理する
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None) return;
        SmoothScrollBy(-e.Delta / 120.0 * WheelPixelsPerNotch);
        e.Handled = true;
    }

    private void SmoothScrollBy(double delta)
    {
        var max = Math.Max(0, _extent.Height - _viewport.Height);
        var from = double.IsNaN(_wheelTarget) ? _offset.Y : _wheelTarget;
        _wheelTarget = Math.Clamp(from + delta, 0, max);
        if (_animating) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (double.IsNaN(_wheelTarget))
        {
            StopAnimation();
            return;
        }
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        var dt = _lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Clamp((now - _lastFrame).TotalSeconds, 0.001, 0.1);
        if (now == _lastFrame && _lastFrame != TimeSpan.Zero) return; // 同じフレームの重複
        _lastFrame = now;
        var diff = _wheelTarget - _offset.Y;
        if (Math.Abs(diff) < 0.75)
        {
            SetVerticalOffset(_wheelTarget);
            StopAnimation();
            return;
        }
        // 約 90ms で目標へ近づく指数的な追従
        var step = diff * (1 - Math.Exp(-dt / 0.045));
        SetVerticalOffset(_offset.Y + step);
        if (Math.Abs(_offset.Y - _wheelTarget) > 0.75 && (_offset.Y <= 0 || _offset.Y >= Math.Max(0, _extent.Height - _viewport.Height)))
        {
            StopAnimation();
        }
    }

    private void StopAnimation()
    {
        _wheelTarget = double.NaN;
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}
