using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings;

namespace FileDock.Office.Charts;

/// <summary>グラフ（chart*.xml）を描く。</summary>
internal static class ChartPainter
{
    /// <summary>
    /// 描けたら true。scope は、グラフを置いているスライド・本文のもの（テーマと色の読み替えに使う）。chartPart は「ppt/charts/chart1.xml」など。
    /// </summary>
    public static bool Paint(DrawingContext dc, DrawingScope scope, string chartPart, Rect bounds, CancellationToken cancellationToken)
    {
        if (!(bounds.Width >= 1 && bounds.Height >= 1) || !double.IsFinite(bounds.Width + bounds.Height + bounds.X + bounds.Y)) return false;
        XElement? space;
        try
        {
            space = scope.Package.LoadMarkup(chartPart);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            return false;
        }
        if (space is null || ChartReader.Read(space, cancellationToken) is not { } data) return false;
        var context = new ChartContext(data, ChartScope(scope, chartPart, space), bounds.Size, cancellationToken);
        // 途中で失敗しても、呼ぶ側の描画を壊さないように、別の絵に描いてから貼る
        var drawing = new DrawingGroup();
        using (var inner = drawing.Open()) Draw(inner, context);
        dc.PushTransform(new TranslateTransform(bounds.X, bounds.Y));
        dc.PushClip(new RectangleGeometry(new Rect(bounds.Size)));
        dc.DrawDrawing(drawing);
        dc.Pop();
        dc.Pop();
        return true;
    }

    /// <summary>グラフの部品から見た前提。画像の番号はグラフの部品のもので、色の読み替えとテーマは、グラフに書いてあればそれを使う。</summary>
    private static DrawingScope ChartScope(DrawingScope scope, string chartPart, XElement space)
    {
        var theme = scope.Theme;
        var package = scope.Package;
        var own = package.Relations(chartPart).Values.FirstOrDefault(r => r.Type == "themeOverride").Part;
        if (own is not null && package.LoadMarkup(own) is { } root) theme = new Theme(new XElement("theme", new XElement("themeElements", root.Elements())));
        var colors = space.Child("clrMapOvr") is { } map && map.Attributes().Any(a => !a.IsNamespaceDeclaration) ? new ColorMap(map) : scope.Colors;
        return new DrawingScope(package, chartPart, theme, colors, scope.Images);
    }

    private static void Draw(DrawingContext dc, ChartContext context)
    {
        var data = context.Data;
        var whole = new Rect(context.Size);
        context.Box(dc, data.Space.Child("spPr"), context.SpaceFill, context.SpaceLine, whole);
        var entries = Entries(context);
        var area = whole;
        var title = Title(context, ref area, out var titleAt);
        var legend = LegendPainter.Arrange(context, entries, ref area);
        var labels = new DataLabels(context);

        var cartesian = data.Groups.Where(g => g.Kind is not (ChartKind.Pie or ChartKind.Doughnut or ChartKind.Radar)).ToList();
        if (cartesian.Count > 0)
        {
            var plot = new CartesianPlot(context, cartesian, entries);
            plot.Arrange(area);
            var series = new CartesianSeries(context, plot, labels);
            plot.DrawBackground(dc);
            plot.DrawGridlines(dc);
            // 面と棒の上に軸の線、その上に折れ線が来る。値が軸の範囲の外なら、範囲で切る
            var clip = new RectangleGeometry(plot.Inner);
            foreach (var front in new[] { false, true })
            {
                if (front) plot.DrawAxes(dc);
                foreach (var group in cartesian.Where(g => g.Kind is ChartKind.Bar or ChartKind.Area != front).OrderBy(g => g.Kind == ChartKind.Area ? 0 : 1))
                {
                    if (HasFixedRange(group)) dc.PushClip(clip);
                    series.Paint(dc, group);
                    if (HasFixedRange(group)) dc.Pop();
                }
            }
        }
        else
        {
            var fixedArea = ChartContext.Manual(data.PlotArea) is { X: not null, Y: not null, W: > 0.01, H: > 0.01 };
            if (ChartContext.Manual(data.PlotArea) is { X: { } x, Y: { } y, W: > 0.01 and var w, H: > 0.01 and var h }) area = new Rect(x * whole.Width, y * whole.Height, w * whole.Width, h * whole.Height);
            context.Box(dc, data.PlotArea.Child("spPr"), null, null, area);
            foreach (var group in data.Groups)
            {
                if (group.Kind == ChartKind.Radar) RadarPainter.Paint(dc, context, group, area, fixedArea, labels);
                else PiePainter.Paint(dc, context, group, area, fixedArea, labels);
            }
        }
        labels.Draw(dc);
        legend?.Draw(dc);
        if (title is null) return;
        context.Box(dc, data.Chart.Child("title")?.Child("spPr"), null, null, new Rect(titleAt.X - title.Width / 2 - 5, titleAt.Y - title.Height / 2 - 3, title.Width + 10, title.Height + 6));
        title.DrawCentered(dc, titleAt);
    }

    private static bool HasFixedRange(ChartGroup group) => new[] { group.Category, group.Value }.Any(a => a is { Kind: AxisKind.Value } && (a.Min is not null || a.Max is not null));

    /// <summary>表題。area は、表題の下の範囲に狭める。無ければ null。</summary>
    private static ChartText? Title(ChartContext context, ref Rect area, out Point center)
    {
        center = default;
        var chart = context.Data.Chart;
        var title = chart.Child("title");
        var series = context.Data.Series.ToList();
        if (title is null)
        {
            // 系列が 1 つなら、消した印が無い限り、系列の名前が表題になる
            if (ChartReader.Flag(chart, "autoTitleDeleted", false) || series.Count != 1) return null;
        }
        var limit = context.Size.Width * 0.8;
        var tx = title?.Child("tx");
        var linked = tx?.Child("strRef")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
        var text = context.RichText(tx?.Child("rich"), true, 1.2, limit, title)
            ?? (tx?.Child("rich") is null ? ChartText.Create(linked ?? (series.Count == 1 ? series[0].Name : "グラフ タイトル"), context.TextStyle(true, 1.2, title), limit) : null);
        if (text is null) return null;
        var top = Units.Point(7.5);
        center = new Point(context.Size.Width / 2, top + text.Height / 2);
        if (!ChartReader.Flag(title, "overlay", false))
        {
            var used = Math.Min(area.Height / 2, top + text.Height + Units.Point(1.6));
            area = new Rect(area.X, area.Y + used, area.Width, area.Height - used);
        }
        if (ChartContext.Manual(title) is { X: { } x, Y: { } y }) center = new Point(x * context.Size.Width + text.Width / 2, y * context.Size.Height + text.Height / 2);
        return text;
    }

    /// <summary>凡例の項目。並びは、図の中で重なる順に合わせて逆にすることがある。</summary>
    private static List<(string Name, LegendKey Key)> Entries(ChartContext context)
    {
        var data = context.Data;
        var deleted = data.Chart.Child("legend").Children("legendEntry").Where(e => ChartReader.Flag(e, "delete", false)).Select(e => Units.Int(e.Child("idx").Attr("val"), -1)).ToHashSet();
        var upright = data.Chart.Child("legend")?.Child("legendPos").Attr("val") is not ("t" or "b");
        var result = new List<(string, LegendKey)>();
        foreach (var group in data.Groups)
        {
            var own = new List<(string, LegendKey)>();
            if (group.Kind is ChartKind.Pie or ChartKind.Doughnut || group.VaryColors && group.Series.Count == 1 && group.Kind is ChartKind.Bar)
            {
                var series = group.Series[0];
                var format = new SeriesFormat(context, group, series);
                for (var i = 0; i < Math.Min(500, group.PointCount); i++)
                    if (!deleted.Contains(i)) own.Add((i < series.Categories.Length ? series.Categories[i] : (i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), format.Key(group.Kind, i)));
                result.AddRange(own);
                continue;
            }
            foreach (var series in group.Series)
            {
                if (deleted.Contains(series.Index)) continue;
                var filled = group.Kind == ChartKind.Radar && group.Xml.Child("radarStyle").Attr("val") == "filled";
                var key = new SeriesFormat(context, group, series).Key(filled ? ChartKind.Area : group.Kind);
                if (key.IsLine) key = key with { Marker = LegendMarker(context, group, series), Line = group.Xml.Child("scatterStyle").Attr("val") == "marker" ? null : key.Line };
                own.Add((series.Name, key));
            }
            if (upright && (group.Stack != StackKind.None && !group.Horizontal || group.Horizontal && group.Stack == StackKind.None && group.Category is not { Reversed: true })) own.Reverse();
            result.AddRange(own);
        }
        foreach (var series in data.Series)
        foreach (var trend in series.Xml.Children("trendline").Take(8))
            if (TrendLine.IsDrawn(trend)) result.Add((TrendLine.Name(trend, series), new LegendKey(null, TrendLine.Line(context, trend), true)));
        return result;
    }

    private static MarkerStyle? LegendMarker(ChartContext context, ChartGroup group, ChartSeries series)
    {
        var style = group.Xml.Child("scatterStyle").Attr("val");
        var automatic = group.Kind switch
        {
            ChartKind.Stock => false,
            ChartKind.Scatter => style is null or "lineMarker" or "marker" or "smoothMarker",
            ChartKind.Radar => true,
            _ => ChartReader.Flag(group.Xml, "marker", true),
        };
        return new SeriesFormat(context, group, series).Marker(-1, automatic);
    }
}
