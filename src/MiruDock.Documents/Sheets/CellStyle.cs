namespace MiruDock.Documents.Sheets;

public readonly record struct SheetColor(byte R, byte G, byte B)
{
    public static SheetColor Black { get; } = new(0, 0, 0);
    public static SheetColor White { get; } = new(255, 255, 255);

    /// <summary>other を ratio（0〜1）だけ混ぜた色。</summary>
    public SheetColor Mix(SheetColor other, double ratio) => new(
        (byte)Math.Round(R + (other.R - R) * ratio),
        (byte)Math.Round(G + (other.G - G) * ratio),
        (byte)Math.Round(B + (other.B - B) * ratio));
}

/// <summary>文字の書式。Size はポイント。Color が null なら自動（黒）。</summary>
public sealed record SheetFont(string Name, double Size, bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false, SheetColor? Color = null);

public enum BorderLine : byte
{
    None, Hair, Dotted, Dashed, DashDot, DashDotDot, Thin, MediumDashed, MediumDashDot, MediumDashDotDot, SlantDashDot, Medium, Double, Thick,
}

public readonly record struct BorderEdge(BorderLine Line, SheetColor Color)
{
    public bool IsVisible => Line != BorderLine.None;
}

/// <summary>セルの罫線。Diagonal は斜めの線（DiagonalUp = 左下から右上、DiagonalDown = 左上から右下）。</summary>
public sealed record CellBorders(BorderEdge Left, BorderEdge Right, BorderEdge Top, BorderEdge Bottom, BorderEdge Diagonal, bool DiagonalUp, bool DiagonalDown)
{
    public static CellBorders None { get; } = new(default, default, default, default, default, false, false);

    public bool IsVisible => Left.IsVisible || Right.IsVisible || Top.IsVisible || Bottom.IsVisible || (Diagonal.IsVisible && (DiagonalUp || DiagonalDown));
}

public enum CellHorizontalAlignment : byte { General, Left, Center, Right, Fill, Justify, CenterContinuous, Distributed }

public enum CellVerticalAlignment : byte { Bottom, Center, Top, Justify, Distributed }

/// <summary>セルの書式。Fill は塗りの色（無ければ null）。Rotation は OOXML の値（0〜90 反時計回り、91〜180 時計回り、255 縦書き）。</summary>
public sealed record CellStyle(
    SheetFont Font,
    SheetColor? Fill,
    CellBorders Borders,
    NumberFormat Format,
    CellHorizontalAlignment Horizontal = CellHorizontalAlignment.General,
    CellVerticalAlignment Vertical = CellVerticalAlignment.Bottom,
    bool Wrap = false,
    int Indent = 0,
    bool ShrinkToFit = false,
    int Rotation = 0)
{
    /// <summary>中身が空でも見える書式か（表の広さの判定用）。白い塗りは、目盛線を消すために広く塗ることが多いので数えない。</summary>
    internal bool IsVisibleWhenEmpty => Borders.IsVisible || (Fill is { } fill && fill != SheetColor.White);
}
