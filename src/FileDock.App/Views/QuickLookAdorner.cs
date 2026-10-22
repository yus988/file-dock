using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace FileDock.App.Views;

/// <summary>
/// クイックルック（DESIGN 4.15）をウィンドウの中身全体に重ねる。別ウィンドウにしない（一覧のあるウィンドウの中に出す）。
/// 載せる要素は使い回すので、外すときは Detach で子から外す。
/// </summary>
internal sealed class QuickLookAdorner : Adorner
{
    private UIElement? _child;

    public QuickLookAdorner(UIElement adornedElement, UIElement child) : base(adornedElement)
    {
        _child = child;
        AddVisualChild(child);
    }

    /// <summary>載せた要素を外す（次に別のウィンドウへ載せられるように）。</summary>
    public void Detach()
    {
        if (_child is null) return;
        RemoveVisualChild(_child);
        _child = null;
    }

    protected override int VisualChildrenCount => _child is null ? 0 : 1;

    protected override Visual GetVisualChild(int index)
        => index == 0 && _child is not null ? _child : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>上から空ける高さ（タイトル バーを覆わないため。null なら 0）。配置のたびに読む（最大化でタイトル バーの高さが変わる）。</summary>
    public Func<double>? TopInset { get; set; }

    private double Inset(double height) => Math.Clamp(TopInset?.Invoke() ?? 0, 0, height);

    protected override Size MeasureOverride(Size constraint)
    {
        var size = AdornedElement.RenderSize;
        _child?.Measure(new Size(size.Width, size.Height - Inset(size.Height)));
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = Inset(finalSize.Height);
        _child?.Arrange(new Rect(0, top, finalSize.Width, finalSize.Height - top));
        return finalSize;
    }
}
