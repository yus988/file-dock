using System.Windows;

namespace FileDock.Office.Words.Figures;

internal enum WrapKind { None, Square, TopAndBottom }

/// <summary>浮いている図の、横か縦の位置。From は基準（page・margin・column・paragraph など）。Align があれば揃え、無ければ基準からの距離。</summary>
internal sealed record FigurePosition(string From, string? Align, double Offset, double? Percent = null);

/// <summary>基準の大きさに対する割合で決まる幅・高さ。</summary>
internal sealed record RelativeSize(string From, double Ratio);

/// <summary>文字の外に浮いている図（wp:anchor・VML の position:absolute）。</summary>
internal sealed record FloatingFigure(Visual Visual, double Width, double Height, FigurePosition Horizontal, FigurePosition Vertical)
{
    public WrapKind Wrap { get; init; }

    /// <summary>回り込む側（bothSides・left・right・largest）。</summary>
    public string WrapSide { get; init; } = "bothSides";

    /// <summary>まわりの文字との間。</summary>
    public Thickness Distance { get; init; }

    /// <summary>よける範囲（図の大きさに対する割合）。null なら図の全体。</summary>
    public Rect? WrapArea { get; init; }

    public bool Behind { get; init; }

    public long Order { get; init; }

    public RelativeSize? RelativeWidth { get; init; }

    public RelativeSize? RelativeHeight { get; init; }
}
