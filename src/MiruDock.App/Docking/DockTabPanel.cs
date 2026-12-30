using System.Windows;
using System.Windows.Controls;

namespace MiruDock.App.Docking;

/// <summary>
/// タブ帯のタブを並べるパネル（DESIGN 4.1）。並べ方は TabStripLayout（同じ幅の格子に並べて折り返す → 列を増やす → 横スクロール）。
/// 横スクロールは自前で持つ（ScrollViewer に入れると幅が無限で測られ、折り返す幅が分からないため）。
/// </summary>
internal sealed class DockTabPanel : Panel
{
    public const double RowHeight = DockGroupControl.StripHeight;

    private TabStripArrangement _arrangement = new([], 1, 1, 0, false);
    private double _offset;
    private double _viewport;
    private UIElement? _keepVisible;
    private bool _wrap = true;
    private int _maxRows = 3;
    private double _tabWidth = TabStripLayout.DefaultTabWidth;
    private bool _isPointerOver;
    private TabStripArrangement? _hold;
    private double _measuredWidth;
    private int _count;

    public DockTabPanel()
    {
        ClipToBounds = true;
    }

    public bool Wrap
    {
        get => _wrap;
        set
        {
            if (_wrap == value) return;
            _wrap = value;
            InvalidateMeasure();
        }
    }

    public int MaxRows
    {
        get => _maxRows;
        set
        {
            if (_maxRows == value) return;
            _maxRows = value;
            InvalidateMeasure();
        }
    }

    /// <summary>タブの幅の目安（設定）。</summary>
    public double TabWidth
    {
        get => _tabWidth;
        set
        {
            if (_tabWidth.Equals(value)) return;
            _tabWidth = value;
            _hold = null;
            InvalidateMeasure();
        }
    }

    /// <summary>最大行数（1 行の設定なら 1 行）でも収まらず、横スクロールになっている。</summary>
    public bool IsOverflowing => _arrangement.Scrolls && _arrangement.ExtentWidth > _viewport + 0.5;

    /// <summary>並べ終えた（「▾」の表示の更新用）。</summary>
    public event EventHandler? Arranged;

    /// <summary>ホイールでの横スクロール。</summary>
    public void ScrollBy(double delta)
    {
        var max = Math.Max(0, _arrangement.ExtentWidth - _viewport);
        var next = Math.Clamp(_offset + delta, 0, max);
        if (next == _offset) return;
        _offset = next;
        InvalidateArrange();
    }

    /// <summary>次に並べるとき、child が見えるようにスクロールする（アクティブなタブ）。</summary>
    public void KeepVisible(UIElement child)
    {
        _keepVisible = child;
        InvalidateArrange();
    }

    /// <summary>
    /// タブ帯の上にマウスがある。その間にタブが減ったら、離れるまで列と行の数を保つ（続けて閉じるとき、残りのタブも中身も動かさず、
    /// 次のタブの閉じるボタンが同じ所に来るように。Chrome と同じ）。
    /// </summary>
    public bool IsPointerOver
    {
        get => _isPointerOver;
        set
        {
            if (_isPointerOver == value) return;
            _isPointerOver = value;
            if (value || _hold is null) return;
            _hold = null;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren;
        if (Math.Abs(availableSize.Width - _measuredWidth) > 0.5) _hold = null;
        else if (_isPointerOver && children.Count < _count) _hold ??= _arrangement;
        _measuredWidth = availableSize.Width;
        _count = children.Count;
        _arrangement = TabStripLayout.Compute(children.Count, availableSize.Width, _wrap, _maxRows, _tabWidth, _hold);
        for (var i = 0; i < children.Count; i++) children[i].Measure(new Size(_arrangement.Slots[i].Width, RowHeight));
        var width = double.IsInfinity(availableSize.Width) ? _arrangement.ExtentWidth : Math.Min(_arrangement.ExtentWidth, availableSize.Width);
        return new Size(width, _arrangement.Rows * RowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _viewport = finalSize.Width;
        var children = InternalChildren;
        var slots = _arrangement.Slots;
        if (slots.Count != children.Count) return finalSize;

        if (_keepVisible is { } keep)
        {
            _keepVisible = null;
            // 続けて閉じている間は、アクティブなタブへ寄せない（閉じる場所が動いてしまう）
            var index = children.IndexOf(keep);
            if (index >= 0 && _hold is null) _offset = TabStripLayout.OffsetToShow(_offset, slots[index].X, slots[index].Width, _viewport, _arrangement.ExtentWidth);
        }
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _arrangement.ExtentWidth - _viewport));

        for (var i = 0; i < children.Count; i++)
        {
            var slot = slots[i];
            children[i].Arrange(new Rect(slot.X - _offset, slot.Row * RowHeight, slot.Width, RowHeight));
        }
        Arranged?.Invoke(this, EventArgs.Empty);
        return finalSize;
    }
}
