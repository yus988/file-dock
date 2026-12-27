using System.Windows;
using System.Windows.Media;
using FileDock.Office.Drawings;

namespace FileDock.Office.Charts;

/// <summary>グラフ（chart*.xml）を描く。</summary>
internal static class ChartPainter
{
    /// <summary>
    /// 描けたら true。scope は、グラフを置いているスライド・本文のもの（テーマと色の読み替えに使う）。chartPart は「ppt/charts/chart1.xml」など。
    /// </summary>
    public static bool Paint(DrawingContext dc, DrawingScope scope, string chartPart, Rect bounds, CancellationToken cancellationToken) => false;
}
