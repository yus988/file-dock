using System.Windows;
using System.Windows.Media;
using FileDock.Office.Words.Formats;

namespace FileDock.Office.Words.Layout;

/// <summary>ページを囲む罫線（w:pgBorders）。</summary>
internal static class PageBorders
{
    public static void Draw(DrawingContext dc, Page page, WordColors colors, bool front)
    {
        var element = page.Section.PageBorders;
        if (element is null || Borders.Read(element, colors) is not { } borders || element.W("zOrder") == "back" == front) return;
        var isFirst = page.IndexInSection == 0;
        if (element.W("display") is { } display && (display == "firstPage" && !isFirst || display == "notFirstPage" && isFirst)) return;

        // 距離は、紙の端からか、本文からか
        var fromPage = element.W("offsetFrom") == "page";
        double Space(BorderLine? line) => line is { IsVisible: true } ? line.Space : 0;
        double left, top, right, bottom;
        if (fromPage)
        {
            (left, top) = (Space(borders.Left), Space(borders.Top));
            (right, bottom) = (page.Size.Width - Space(borders.Right), page.Size.Height - Space(borders.Bottom));
        }
        else
        {
            var body = page.Body;
            (left, top) = (body.Left - Space(borders.Left) - Width(borders.Left), body.Top - Space(borders.Top) - Width(borders.Top));
            (right, bottom) = (body.Right + Space(borders.Right) + Width(borders.Right), body.Bottom + Space(borders.Bottom) + Width(borders.Bottom));
        }
        if (right <= left || bottom <= top) return;
        borders.Top?.Draw(dc, Rects.Of(left, top, right - left, Width(borders.Top)), true);
        borders.Bottom?.Draw(dc, Rects.Of(left, bottom - Width(borders.Bottom), right - left, Width(borders.Bottom)), true);
        borders.Left?.Draw(dc, Rects.Of(left, top, Width(borders.Left), bottom - top), false);
        borders.Right?.Draw(dc, Rects.Of(right - Width(borders.Right), top, Width(borders.Right), bottom - top), false);

        static double Width(BorderLine? line) => line?.Width ?? 0;
    }
}
