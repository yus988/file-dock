using System.Windows;
using System.Windows.Media;
using MiruDock.Office.Drawings;
using MiruDock.Office.Text;

namespace MiruDock.Office.Words.Figures;

/// <summary>図形いっぱいに伸ばした文字（VML の textpath。「社外秘」「DRAFT」などの透かし）。</summary>
internal sealed class WordArtVisual(string text, IReadOnlyDictionary<string, string> style, Color? fill) : Visual
{
    private const int MaxLetters = 200;

    protected override void Draw(DrawingContext dc, Rect bounds)
    {
        if (fill is not { } color) return;
        var font = style.GetValueOrDefault("font-family")?.Trim('"', '\'', ' ');
        // 透け方は、描き終えた全体に 1 回だけかける（字の重なりが濃くならないように）
        var format = new CharStyle
        {
            Latin = font ?? "Arial", EastAsian = font ?? "Yu Gothic", Size = 100, Bold = style.GetValueOrDefault("font-weight") == "bold", Italic = style.GetValueOrDefault("font-style") == "italic",
            Fill = ColorReader.Brush(Color.FromRgb(color.R, color.G, color.B)),
        };
        var drawing = new DrawingGroup();
        using (var inner = drawing.Open()) new SmallLine([new TextInline(text.Length > MaxLetters ? text[..MaxLetters] : text, format)]).Draw(inner, 0, 100);
        var ink = drawing.Bounds;
        if (ink.IsEmpty || ink.Width < 1 || ink.Height < 1) return;
        double scaleX = bounds.Width / ink.Width, scaleY = bounds.Height / ink.Height;
        dc.PushOpacity(color.A / 255.0);
        dc.PushTransform(new MatrixTransform(scaleX, 0, 0, scaleY, bounds.X - ink.X * scaleX, bounds.Y - ink.Y * scaleY));
        dc.DrawDrawing(drawing);
        dc.Pop();
        dc.Pop();
    }
}
