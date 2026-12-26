using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FileDock.Documents.Sheets;

namespace FileDock.App.Views.Sheets;

// セルの文字の組み立て（書式・幅に収まらない数値・縦書きなど）と持ち置き
internal sealed partial class SheetGrid
{
    // 折り返さない文字は、画面に入り切らない分を組まない
    private const int MaxSingleLineText = 1_000;
    private const int MaxWrappedText = 8_000;
    private const int MaxCachedTexts = 6_000;
    // 書体の置き換えなどで Excel より少し広くなっただけの数値・日付は、### にせず、ここまで縮めて収める
    private const double MinSqueeze = 0.88;

    private readonly Dictionary<(int Row, int Column), CellText> _texts = [];
    private readonly Dictionary<SheetColor, SolidColorBrush> _brushes = [];

    /// <summary>描くだけになった文字。Right は、会計の形式の右側（左側の通貨記号と離して右に寄せる）。</summary>
    private sealed record CellText(FormattedText Text, CellHorizontalAlignment Align)
    {
        public FormattedText? Right { get; init; }
        /// <summary>幅いっぱいに散らす文字（均等割り付け）。</summary>
        public IReadOnlyList<FormattedText>? Spread { get; init; }
        /// <summary>空いている隣のセルへはみ出してよい。</summary>
        public bool CanOverflow { get; init; }
        public bool MultiLine { get; init; }
        /// <summary>時計回りの角度。</summary>
        public double Angle { get; init; }
    }

    private double CellPadding => 3 * _zoom;

    private double IndentWidth => 9 * _zoom;

    private Brush BrushOf(SheetColor color)
    {
        if (_brushes.TryGetValue(color, out var brush)) return brush;
        if (_brushes.Count > 2000) _brushes.Clear();
        brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        brush.Freeze();
        return _brushes[color] = brush;
    }

    private CellText? TextOf(int row, in SheetCell cell, CellStyle style, Size size)
    {
        if (cell.Kind == CellKind.Empty) return null;
        if (_texts.TryGetValue((row, cell.Column), out var text)) return text;
        text = BuildText(cell, style, size);
        if (text is null) return null;
        if (_texts.Count >= MaxCachedTexts) _texts.Clear();
        return _texts[(row, cell.Column)] = text;
    }

    private CellText? BuildText(in SheetCell cell, CellStyle style, Size size)
    {
        var formatted = _layout!.Sheet.Format(cell);
        var isText = cell.Kind == CellKind.Text;
        var align = style.Horizontal != CellHorizontalAlignment.General ? style.Horizontal
            : isText ? CellHorizontalAlignment.Left
            : cell.Kind == CellKind.Number ? CellHorizontalAlignment.Right : CellHorizontalAlignment.Center;
        var brush = BrushOf(formatted.Color ?? style.Font.Color ?? SheetColor.Black);
        var available = size.Width - 2 * CellPadding - Indent(style, align);

        if (!isText && style.Rotation == 0) return BuildNumber(cell, style, formatted, align, brush, size.Width - 2 * _zoom - Indent(style, align));
        if (formatted.Text.Length == 0) return null;

        var wrap = style.Wrap || align is CellHorizontalAlignment.Justify or CellHorizontalAlignment.Distributed
            || style.Vertical is CellVerticalAlignment.Justify or CellVerticalAlignment.Distributed;
        var source = formatted.Text;
        if (style.Rotation == 255) return new CellText(Stacked(source, style.Font, brush), style.Horizontal == CellHorizontalAlignment.General ? CellHorizontalAlignment.Center : align) { MultiLine = true };
        // 折り返さないセルの改行は、Excel では改行にならない
        if (!wrap) source = source.Replace("\n", " ");
        var limit = wrap ? MaxWrappedText : MaxSingleLineText;
        if (source.Length > limit) source = source[..limit];

        if (align == CellHorizontalAlignment.Distributed && !source.Contains('\n') && style.Rotation == 0)
        {
            var spread = new List<FormattedText>();
            var elements = StringInfo.GetTextElementEnumerator(source);
            while (elements.MoveNext()) spread.Add(Create(elements.GetTextElement()));
            if (spread.Count > 1 && spread.Sum(t => t.WidthIncludingTrailingWhitespace) <= available) return new CellText(spread[0], align) { Spread = spread };
        }

        var text = Create(source);
        if (cell.Rich is { } rich && formatted.Text == rich.Text) ApplyRuns(text, rich, formatted.Color);
        if (style.Rotation != 0)
        {
            return new CellText(text, align) { Angle = style.Rotation <= 90 ? -style.Rotation : style.Rotation - 90 };
        }
        if (wrap && available > 1)
        {
            text.MaxTextWidth = available;
            text.TextAlignment = align switch
            {
                CellHorizontalAlignment.Right => TextAlignment.Right,
                CellHorizontalAlignment.Center or CellHorizontalAlignment.CenterContinuous or CellHorizontalAlignment.Distributed => TextAlignment.Center,
                _ => TextAlignment.Left,
            };
            return new CellText(text, align) { MultiLine = text.Height > SheetFonts.LineHeight(style.Font) * _zoom * 1.5 };
        }
        if (style.ShrinkToFit) Shrink(text, style, available);
        return new CellText(text, align) { CanOverflow = !style.ShrinkToFit && align != CellHorizontalAlignment.Fill };

        FormattedText Create(string part) => SheetFonts.Text(part, style.Font, _zoom, brush, PixelsPerDip);
    }

    private CellText? BuildNumber(in SheetCell cell, CellStyle style, FormattedCell formatted, CellHorizontalAlignment align, Brush brush, double available)
    {
        var isGeneral = cell.Kind == CellKind.Number && style.Format.IsGeneral && cell.Text is null;
        var text = Create(formatted.Text);
        if (formatted.FillIndex >= 0 && formatted.Text.Length > 0)
        {
            var left = Create(formatted.Text[..formatted.FillIndex]);
            var right = Create(formatted.Text[formatted.FillIndex..]);
            if (text.WidthIncludingTrailingWhitespace > available) return Squeeze(text) ?? Hashes();
            if (formatted.FillChar == ' ') return new CellText(left, CellHorizontalAlignment.Left) { Right = right };
            // 空白でない文字（*- など）は、空いた幅に並べる
            var unit = Create(formatted.FillChar.ToString()).WidthIncludingTrailingWhitespace;
            var count = unit > 0 ? (int)Math.Min(500, (available - text.WidthIncludingTrailingWhitespace) / unit) : 0;
            return new CellText(Create(formatted.Text.Insert(formatted.FillIndex, new string(formatted.FillChar, count))), align);
        }
        if (formatted.FillIndex >= 0) return Hashes();
        if (formatted.Text.Length == 0) return null;
        if (text.WidthIncludingTrailingWhitespace <= available) return new CellText(text, align);
        if (style.ShrinkToFit)
        {
            Shrink(text, style, available);
            return new CellText(text, align);
        }
        // 標準の形式は、幅に収まるまで小数を減らす（収まらなければ指数）
        for (var length = 10; isGeneral && length > 0; length--)
        {
            if (NumberFormat.FormatGeneral(cell.Number, length) is not { } shorter) break;
            text = Create(shorter);
            if (text.WidthIncludingTrailingWhitespace <= available) return new CellText(text, align);
        }
        return Squeeze(text) ?? Hashes();

        CellText? Squeeze(FormattedText wide)
        {
            if (isGeneral || wide.WidthIncludingTrailingWhitespace * MinSqueeze > available) return null;
            Shrink(wide, style, available);
            return new CellText(wide, align);
        }

        FormattedText Create(string part) => SheetFonts.Text(part, style.Font, _zoom, brush, PixelsPerDip);

        CellText Hashes()
        {
            var unit = Create("#").WidthIncludingTrailingWhitespace;
            return new CellText(Create(new string('#', (int)Math.Clamp(available / Math.Max(1, unit), 1, 500))), CellHorizontalAlignment.Left);
        }
    }

    private double Indent(CellStyle style, CellHorizontalAlignment align) =>
        style.Indent == 0 || align is CellHorizontalAlignment.Center or CellHorizontalAlignment.CenterContinuous ? 0
        : style.Indent * IndentWidth * (align == CellHorizontalAlignment.Distributed ? 2 : 1);

    private static void Shrink(FormattedText text, CellStyle style, double available)
    {
        var width = text.WidthIncludingTrailingWhitespace;
        if (width <= available || available <= 0) return;
        var maximum = SheetFonts.Dip(style.Font.Size) * (available / width);
        text.SetFontSize(Math.Max(1, maximum));
    }

    /// <summary>縦書き（1 文字ずつ下へ）。</summary>
    private FormattedText Stacked(string source, SheetFont font, Brush brush)
    {
        var lines = new List<string>();
        var elements = StringInfo.GetTextElementEnumerator(source.Length > 200 ? source[..200] : source);
        while (elements.MoveNext()) lines.Add(elements.GetTextElement() == "\n" ? "" : elements.GetTextElement());
        var text = SheetFonts.Text(string.Join('\n', lines), font, _zoom, brush, PixelsPerDip);
        text.LineHeight = SheetFonts.Dip(font.Size) * _zoom * 1.15;
        return text;
    }

    private void ApplyRuns(FormattedText text, RichText rich, SheetColor? forced)
    {
        foreach (var run in rich.Runs)
        {
            if (run.Font is not { } font || run.Start >= text.Text.Length) continue;
            var length = Math.Min(run.Length, text.Text.Length - run.Start);
            if (length <= 0) continue;
            var typeface = SheetFonts.TypefaceOf(font);
            text.SetFontTypeface(typeface, run.Start, length);
            text.SetFontSize(SheetFonts.Dip(font.Size) * _zoom, run.Start, length);
            text.SetTextDecorations(SheetFonts.Decorations(font), run.Start, length);
            text.SetForegroundBrush(BrushOf(forced ?? font.Color ?? SheetColor.Black), run.Start, length);
        }
    }

    /// <summary>文字を rect の中に描く。clip は文字が出てよい範囲（はみ出しの分は広い）。</summary>
    private void DrawCellText(DrawingContext dc, CellText cell, CellStyle style, Rect rect, Rect clip)
    {
        var text = cell.Text;
        var indent = Indent(style, cell.Align);
        if (cell.Angle != 0)
        {
            DrawRotated(dc, cell, style, rect);
            return;
        }
        var wrapped = text.MaxTextWidth > 0;
        var width = wrapped ? text.MaxTextWidth : text.WidthIncludingTrailingWhitespace;
        var height = text.Height;
        var x = cell.Align switch
        {
            _ when wrapped => rect.Left + CellPadding + (cell.Align == CellHorizontalAlignment.Right ? 0 : cell.Align == CellHorizontalAlignment.Distributed ? indent / 2 : indent),
            CellHorizontalAlignment.Right => rect.Right - Math.Min(CellPadding, Math.Max(_zoom, rect.Width - width)) - indent - width,
            CellHorizontalAlignment.Center or CellHorizontalAlignment.CenterContinuous or CellHorizontalAlignment.Distributed => rect.Left + (rect.Width - width) / 2,
            _ => rect.Left + CellPadding + indent,
        };
        double y;
        if (height > rect.Height) y = cell.MultiLine ? rect.Top : rect.Top + (rect.Height - height) / 2;
        else
        {
            y = style.Vertical switch
            {
                CellVerticalAlignment.Top or CellVerticalAlignment.Justify => rect.Top + _zoom,
                CellVerticalAlignment.Center or CellVerticalAlignment.Distributed => rect.Top + (rect.Height - height) / 2,
                _ => rect.Bottom - height - _zoom,
            };
            y = Math.Max(rect.Top, y);
        }

        var needsClip = height > rect.Height || x < clip.Left || x + width > clip.Right;
        if (needsClip) dc.PushClip(new RectangleGeometry(clip));
        if (cell.Spread is { } spread)
        {
            var free = rect.Width - 2 * CellPadding - indent - spread.Sum(t => t.WidthIncludingTrailingWhitespace);
            x = rect.Left + CellPadding + indent / 2;
            foreach (var part in spread)
            {
                dc.DrawText(part, new Point(x, y));
                x += part.WidthIncludingTrailingWhitespace + free / (spread.Count - 1);
            }
        }
        else
        {
            dc.DrawText(text, new Point(x, y));
            if (cell.Right is { } right) dc.DrawText(right, new Point(rect.Right - _zoom - right.WidthIncludingTrailingWhitespace, y));
        }
        if (needsClip) dc.Pop();
    }

    private void DrawRotated(DrawingContext dc, CellText cell, CellStyle style, Rect rect)
    {
        var text = cell.Text;
        var radians = cell.Angle * Math.PI / 180;
        double w = text.WidthIncludingTrailingWhitespace, h = text.Height;
        var boxWidth = Math.Abs(w * Math.Cos(radians)) + Math.Abs(h * Math.Sin(radians));
        var boxHeight = Math.Abs(w * Math.Sin(radians)) + Math.Abs(h * Math.Cos(radians));
        var x = cell.Align switch
        {
            CellHorizontalAlignment.Right => rect.Right - CellPadding - boxWidth,
            CellHorizontalAlignment.Left or CellHorizontalAlignment.Fill or CellHorizontalAlignment.Justify => rect.Left + CellPadding,
            _ => rect.Left + (rect.Width - boxWidth) / 2,
        };
        var y = boxHeight > rect.Height ? rect.Top : style.Vertical switch
        {
            CellVerticalAlignment.Top => rect.Top + CellPadding,
            CellVerticalAlignment.Center => rect.Top + (rect.Height - boxHeight) / 2,
            _ => rect.Bottom - boxHeight - CellPadding,
        };
        dc.PushClip(new RectangleGeometry(rect));
        dc.PushTransform(new RotateTransform(cell.Angle, x + boxWidth / 2, y + boxHeight / 2));
        dc.DrawText(text, new Point(x + (boxWidth - w) / 2, y + (boxHeight - h) / 2));
        dc.Pop();
        dc.Pop();
    }
}
