using System.Windows;
using System.Windows.Media;
using FileDock.Office.Words.Formats;

namespace FileDock.Office.Words.Layout;

/// <summary>組み終えた 1 ページ。</summary>
internal sealed class Page(SectionFormat section, int sectionIndex, int number)
{
    public SectionFormat Section => section;

    public int SectionIndex => sectionIndex;

    /// <summary>このセクションの何ページ目か（0 から）。</summary>
    public int IndexInSection { get; init; }

    /// <summary>表・裏を合わせるために入れた白紙。</summary>
    public bool IsBlank { get; init; }

    /// <summary>ページ番号。</summary>
    public int Number => number;

    public bool IsEven => number % 2 == 0;

    public Size Size => new(section.PageWidth, section.PageHeight);

    /// <summary>図（紙の座標）。横書きなら、本文の文字もここに入る。</summary>
    public Frame Frame { get; } = new();

    /// <summary>縦書きの本文（行の座標。描くときに右に 90 度回す）。</summary>
    public Frame? Rotated { get; init; }

    public Frame Text => Rotated ?? Frame;

    /// <summary>本文の範囲（紙の座標）。</summary>
    public Rect Body { get; init; }

    /// <summary>本文の縦の揃え（中央・下）で、下げる量。</summary>
    public double Shift { get; set; }

    public void DrawText(DrawingContext dc)
    {
        Frame.DrawFigures(dc, Frame.Behind);
        if (Rotated is not null)
        {
            dc.PushTransform(new MatrixTransform(0, 1, -1, 0, section.PageWidth, 0));
            foreach (var item in Rotated.Items) item.Draw(dc);
            dc.Pop();
        }
        if (Shift != 0) dc.PushTransform(new TranslateTransform(0, Shift));
        foreach (var item in Frame.Items) item.Draw(dc);
        if (Shift != 0) dc.Pop();
        Frame.DrawFigures(dc, Frame.Front);
    }
}
