using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Office.Text;
using FileDock.Office.Words.Figures;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>浮いている図・位置を決めて置く段落・浮いている表を置く部分。</summary>
internal sealed partial class Flow
{
    private Frame Figures => FigureTarget ?? target;

    /// <summary>段落に付いた図のうち、from の後ろ（次の改ページまで）にあるものを置く。top は段落の上端。</summary>
    private void AddFigures(ParagraphBlock paragraph, Glyph[] glyphs, IReadOnlyList<Inline> inlines, int from, double top)
    {
        for (var i = from; i < glyphs.Length; i++)
        {
            if (glyphs[i].Kind == GlyphKind.Break && inlines[glyphs[i].Inline] is BreakInline { Kind: not 0 }) return;
            if (glyphs[i].Kind != GlyphKind.Anchor || inlines[glyphs[i].Inline].Tag is not FloatingFigure figure) continue;
            var width = figure.RelativeWidth is { } w ? BaseWidth(w.From) * w.Ratio : figure.Width;
            var height = figure.RelativeHeight is { } h ? BaseHeight(h.From) * h.Ratio : figure.Visual.FitHeight(width) ?? figure.Height;
            var bounds = new Rect(HorizontalPlace(figure.Horizontal, width, X + paragraph.Left), VerticalPlace(figure.Vertical, height, top), Math.Max(0, width), Math.Max(0, height));
            (figure.Behind ? Figures.Behind : Figures.Front).Add(new PlacedFigure(figure.Order, dc => figure.Visual.Paint(dc, bounds)));
            if (figure.Wrap == WrapKind.None) continue;
            var area = Turned(bounds, figure.Visual.Rotation);
            if (figure.WrapArea is { } outline) area = new Rect(area.X + outline.X * area.Width, area.Y + outline.Y * area.Height, outline.Width * area.Width, outline.Height * area.Height);
            area = new Rect(area.X - figure.Distance.Left, area.Y - figure.Distance.Top, area.Width + figure.Distance.Left + figure.Distance.Right, area.Height + figure.Distance.Top + figure.Distance.Bottom);
            Exclude(new Exclusion(area, figure.WrapSide, figure.Wrap == WrapKind.TopAndBottom, figure), top);
        }
    }

    /// <summary>回った図を囲む範囲（Word は 45 度を境に、縦横を入れ替えるだけ）。</summary>
    private static Rect Turned(Rect bounds, double rotation)
    {
        if (Math.Abs(rotation % 180) is not (> 45 and < 135)) return bounds;
        return new Rect(bounds.X + (bounds.Width - bounds.Height) / 2, bounds.Y + (bounds.Height - bounds.Width) / 2, bounds.Height, bounds.Width);
    }

    private void Exclude(Exclusion exclusion, double top)
    {
        // やり直しで先に知らせてある図は、もう入っている
        if (Exclusions.Any(e => ReferenceEquals(e.Source, exclusion.Source))) return;
        if (ToLines is not null) exclusion = exclusion with { Bounds = ToLines(exclusion.Bounds) };
        if (exclusion.Full) exclusion = exclusion with { Bounds = new Rect(X - 1, exclusion.Bounds.Y, Width + 2, exclusion.Bounds.Height) };
        Exclusions.Add(exclusion);
        var bounds = exclusion.Bounds;
        if (bounds.Top >= top - 0.5) return;
        // すでに置いた行・表に掛かっているか
        foreach (var item in target.Items)
        {
            if (!item.IsSolid || item.Bottom <= bounds.Top + 0.5 || item.Top >= bounds.Bottom - 0.5) continue;
            if (item is LineItem line && (line.X >= bounds.Right || line.X + line.Line.Width <= bounds.Left)) continue;
            Overlap = exclusion;
            return;
        }
    }

    private double BaseWidth(string from) => from switch
    {
        "margin" => Geometry.Margin.Width,
        "leftMargin" or "insideMargin" => Geometry.Margin.Left - Geometry.Page.Left,
        "rightMargin" or "outsideMargin" => Geometry.Page.Right - Geometry.Margin.Right,
        "column" => Geometry.Column.Width,
        _ => Geometry.Page.Width,
    };

    private (double Top, double Bottom) SetMargins => Geometry.SetMargins ?? (Geometry.Margin.Top, Geometry.Margin.Bottom);

    private double BaseHeight(string from) => from switch
    {
        "margin" => SetMargins.Bottom - SetMargins.Top,
        "topMargin" => SetMargins.Top - Geometry.Page.Top,
        "bottomMargin" => Geometry.Page.Bottom - SetMargins.Bottom,
        _ => Geometry.Page.Height,
    };

    private double HorizontalPlace(FigurePosition position, double width, double paragraphLeft)
    {
        Rect page = Geometry.Page, margin = Geometry.Margin, column = Geometry.Column;
        var (from, to) = position.From switch
        {
            "page" => (page.Left, page.Right),
            "margin" => (margin.Left, margin.Right),
            "leftMargin" => (page.Left, margin.Left),
            "rightMargin" => (margin.Right, page.Right),
            "insideMargin" => Geometry.IsEvenPage ? (margin.Right, page.Right) : (page.Left, margin.Left),
            "outsideMargin" => Geometry.IsEvenPage ? (page.Left, margin.Left) : (margin.Right, page.Right),
            "character" => (paragraphLeft, column.Right),
            _ => (column.Left, column.Right),
        };
        var align = position.Align switch { "inside" => Geometry.IsEvenPage ? "right" : "left", "outside" => Geometry.IsEvenPage ? "left" : "right", var other => other };
        return align switch { "left" => from, "center" => (from + to - width) / 2, "right" => to - width, _ => from + (position.Percent is { } ratio ? (to - from) * ratio : position.Offset) };
    }

    private double VerticalPlace(FigurePosition position, double height, double paragraphTop)
    {
        Rect page = Geometry.Page, margin = Geometry.Margin;
        var (from, to) = position.From switch
        {
            "page" => (page.Top, page.Bottom),
            "margin" => (margin.Top, margin.Bottom),
            "topMargin" or "insideMargin" => (page.Top, margin.Top),
            "bottomMargin" or "outsideMargin" => (margin.Bottom, page.Bottom),
            _ => (ToLines is null ? paragraphTop : margin.Top, margin.Bottom),
        };
        return position.Align switch
        {
            "top" or "inside" => from, "center" => (from + to - height) / 2, "bottom" or "outside" => to - height,
            _ => from + (position.Percent is { } ratio ? (to - from) * ratio : position.Offset),
        };
    }

    // ---- 位置を決めて置く段落（w:framePr。ドロップ キャップなど） ----

    private FlowOutcome PlaceFramed(IReadOnlyList<Block> blocks, Cursor cursor, out Cursor next)
    {
        var format = ((ParagraphBlock)blocks[cursor.Block]).Format.Frame!;
        var end = cursor.Block + 1;
        while (end < blocks.Count && blocks[end] is ParagraphBlock { Format.Frame: { } other } && XNode.DeepEquals(other, format)) end++;
        var inner = blocks.Skip(cursor.Block).Take(end - cursor.Block).ToList();
        next = new Cursor(end);

        var width = format.Length("w");
        var frame = FrameLayout.Create(document, inner, width ?? Width, IsVertical, fields: Fields, ignoreFrames: true);
        if (width is null)
        {
            // 幅の指定が無ければ、中身の幅にする
            width = Math.Clamp(frame.ContentRight + 0.1, 1, Width);
            frame = FrameLayout.Create(document, inner, width.Value, IsVertical, fields: Fields, ignoreFrames: true);
        }
        var height = format.Length("h") is { } h ? format.W("hRule") == "exact" ? h : Math.Max(h, frame.Height) : frame.Height;
        var place = PlaceBox(format.W("hAnchor") ?? "text", format.W("vAnchor") ?? "text", format.W("xAlign"), format.W("yAlign"), format.Length("x") ?? 0, format.Length("y") ?? 0, width.Value, height, _state.Y + _state.After);
        double sideGap = format.Length("hSpace") ?? 0, topGap = format.Length("vSpace") ?? 0;
        if (place.Top > Bottom && !IsForced) return FlowOutcome.Full;
        Figures.Front.Add(new PlacedFigure(-1, dc => frame.Draw(dc, place.X, place.Y)));
        Exclude(new Exclusion(new Rect(place.X - sideGap, place.Y - topGap, place.Width + sideGap * 2, place.Height + topGap * 2), "bothSides", format.W("wrap") is "notBeside" or "topAndBottom", format), place.Y);
        return FlowOutcome.Done;
    }

    private Rect PlaceBox(string horizontalAnchor, string verticalAnchor, string? alignX, string? alignY, double x, double y, double width, double height, double textTop)
    {
        // x・y の 0 は「決めていない」と同じで、基準の端に置く
        var left = HorizontalPlace(new FigurePosition(horizontalAnchor == "text" ? "column" : horizontalAnchor, alignX, x), width, X);
        var top = VerticalPlace(new FigurePosition(verticalAnchor == "text" ? "paragraph" : verticalAnchor, verticalAnchor == "text" ? null : alignY, y), height, textTop);
        return new Rect(left, top, width, height);
    }
}
