using System.Globalization;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Documents.Sheets;

namespace FileDock.Office.Charts;

/// <summary>c:chartSpace を ChartData にする。値は、ファイルに保存されている控え（cache・lit）を使う（埋め込みの Excel は開かない）。</summary>
internal static class ChartReader
{
    private const int MaxSeries = 256;
    private const int MaxPoints = 10_000;
    private const int MaxLevels = 4;

    /// <summary>描ける系列が無ければ null。</summary>
    public static ChartData? Read(XElement space, CancellationToken cancellationToken)
    {
        if (space.Child("chart") is not { } chart || chart.Child("plotArea") is not { } plot) return null;
        var date1904 = Flag(space, "date1904", true);
        var axes = plot.Elements().Where(e => e.Name.LocalName is "catAx" or "valAx" or "dateAx" or "serAx").Take(16).Select(ReadAxis).ToList();
        foreach (var axis in axes) axis.Cross = axes.FirstOrDefault(a => a.Id == axis.CrossId && a != axis);
        var groups = new List<ChartGroup>();
        var left = MaxSeries;
        foreach (var element in plot.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (KindOf(element.Name.LocalName) is not { } kind) continue;
            var ids = element.Children("axId").Select(e => e.Attr("val")).ToList();
            var own = axes.Where(a => ids.Contains(a.Id)).ToList();
            var category = own.FirstOrDefault(a => a.Kind != AxisKind.Value) ?? (kind is ChartKind.Scatter or ChartKind.Bubble ? own.FirstOrDefault(IsBottom) ?? own.FirstOrDefault() : null);
            var value = own.FirstOrDefault(a => a.Kind == AxisKind.Value && a != category);
            var categoryFormat = category?.Xml.Child("numFmt") is { } format && !XmlNames.IsTrue(format.Attr("sourceLinked")) ? format.Attr("formatCode") : null;
            var series = new List<ChartSeries>();
            foreach (var ser in element.Children("ser").Take(left))
            {
                cancellationToken.ThrowIfCancellationRequested();
                series.Add(ReadSeries(ser, series.Count, kind, categoryFormat, date1904));
            }
            left -= series.Count;
            if (series.Count == 0) continue;
            var group = new ChartGroup
            {
                Kind = kind, Xml = element, Series = [.. series.OrderBy(s => s.Order)],
                Stack = kind is ChartKind.Bar or ChartKind.Line or ChartKind.Area ? element.Child("grouping").Attr("val") switch { "stacked" => StackKind.Stacked, "percentStacked" => StackKind.Percent, _ => StackKind.None } : StackKind.None,
                Horizontal = kind == ChartKind.Bar && element.Child("barDir").Attr("val") == "bar",
                VaryColors = Flag(element, "varyColors", kind is ChartKind.Pie or ChartKind.Doughnut),
                Category = category, Value = value,
            };
            if (category is not null)
            {
                category.IsHorizontal = !group.Horizontal;
                category.Between = value?.Xml.Child("crossBetween").Attr("val") switch { "midCat" => false, "between" => true, _ => kind != ChartKind.Area };
            }
            if (value is not null) value.IsHorizontal = group.Horizontal;
            groups.Add(group);
        }
        if (groups.Count == 0) return null;
        return new ChartData { Space = space, Chart = chart, PlotArea = plot, Groups = groups, Axes = axes, Date1904 = date1904 };
    }

    private static bool IsBottom(ChartAxis axis) => axis.Xml.Child("axPos").Attr("val") is "b" or "t";

    private static ChartKind? KindOf(string name) => name switch
    {
        "barChart" or "bar3DChart" => ChartKind.Bar,
        "lineChart" or "line3DChart" => ChartKind.Line,
        "areaChart" or "area3DChart" => ChartKind.Area,
        "pieChart" or "pie3DChart" or "ofPieChart" => ChartKind.Pie,
        "doughnutChart" => ChartKind.Doughnut,
        "scatterChart" => ChartKind.Scatter,
        "bubbleChart" => ChartKind.Bubble,
        "radarChart" => ChartKind.Radar,
        "stockChart" => ChartKind.Stock,
        _ => null,
    };

    private static ChartAxis ReadAxis(XElement axis)
    {
        var scaling = axis.Child("scaling");
        var log = Units.Number(scaling?.Child("logBase").Attr("val"));
        return new ChartAxis
        {
            Kind = axis.Name.LocalName switch { "valAx" => AxisKind.Value, "dateAx" => AxisKind.Date, _ => AxisKind.Category },
            Xml = axis,
            Id = axis.Child("axId").Attr("val") ?? "",
            CrossId = axis.Child("crossAx").Attr("val") ?? "",
            Deleted = Flag(axis, "delete", false),
            Reversed = scaling?.Child("orientation").Attr("val") == "maxMin",
            Min = Units.Number(scaling?.Child("min").Attr("val")),
            Max = Units.Number(scaling?.Child("max").Attr("val")),
            Major = Units.Number(axis.Child("majorUnit").Attr("val")) is > 0 and var major ? major : null,
            LogBase = log is >= 2 and <= 1000 ? log : null,
            IsHorizontal = axis.Child("axPos").Attr("val") is "b" or "t",
        };
    }

    private static ChartSeries ReadSeries(XElement ser, int position, ChartKind kind, string? categoryFormat, bool date1904)
    {
        var xy = kind is ChartKind.Scatter or ChartKind.Bubble;
        var (values, stride, format) = Numbers(ser.Child(xy ? "yVal" : "val"));
        var index = Math.Clamp(Units.Int(ser.Child("idx").Attr("val"), position), 0, 100_000);
        double[]? x = null, numbers = null;
        string[] categories = [];
        List<List<(int, string)>> outer = [];
        if (xy)
        {
            // 横の値が文字の列なら、1、2、3… になる
            if (ser.Child("xVal") is { } xs && Cache(xs) is { } cache && cache.Name.LocalName.StartsWith("num", StringComparison.Ordinal)) x = Numbers(xs).Values;
        }
        else if (ser.Child("cat") is { } cat && Cache(cat) is { } cache)
        {
            if (cache.Name.LocalName.StartsWith("num", StringComparison.Ordinal))
            {
                (numbers, _, var own) = Numbers(cat);
                var number = NumberFormat.Parse(categoryFormat ?? own);
                categories = [.. numbers.Select(v => double.IsNaN(v) ? "" : number.Format(v, date1904).Text)];
            }
            else if (cache.Name.LocalName == "multiLvlStrCache")
            {
                var levels = cache.Children("lvl").Take(MaxLevels).ToList();
                var count = Units.Int(cache.Child("ptCount").Attr("val"));
                if (levels.Count > 0) categories = Strings(levels[0], count, stride);
                foreach (var level in levels.Skip(1))
                    outer.Add([.. level.Children("pt").Take(MaxPoints).Select(p => (Units.Int(p.Attr("idx")) / stride, p.Child("v")?.Value ?? "")).OrderBy(p => p.Item1)]);
            }
            else
            {
                categories = Strings(cache, Units.Int(cache.Child("ptCount").Attr("val")), stride);
            }
        }
        var tx = ser.Child("tx");
        var name = tx?.Child("v")?.Value ?? (tx is null ? null : string.Join(" ", Cache(tx).Children("pt").Take(16).Select(p => p.Child("v")?.Value)));
        return new ChartSeries
        {
            Xml = ser, Index = index, Order = Units.Int(ser.Child("order").Attr("val"), position), Name = string.IsNullOrEmpty(name) ? $"系列{index + 1}" : name,
            Values = values, Stride = stride, Format = format, X = x, Sizes = kind == ChartKind.Bubble ? Numbers(ser.Child("bubbleSize")).Values : null,
            Categories = categories, CategoryValues = numbers, OuterLevels = outer,
        };
    }

    /// <summary>numRef の中の numCache、直に書いた numLit など。</summary>
    private static XElement? Cache(XElement? source)
    {
        foreach (var e in source?.Elements() ?? [])
        {
            if (e.Name.LocalName is "numLit" or "strLit") return e;
            if (e.Name.LocalName is "numRef" or "strRef" or "multiLvlStrRef") return e.Elements().FirstOrDefault(c => c.Name.LocalName is "numCache" or "strCache" or "multiLvlStrCache");
        }
        return null;
    }

    /// <summary>誤差範囲の値など、系列の外にある数の並び。</summary>
    public static double[] Values(XElement? source) => Numbers(source).Values;

    private static (double[] Values, int Stride, string? Format) Numbers(XElement? source)
    {
        if (Cache(source) is not { } cache) return ([], 1, null);
        var (count, stride) = Size(cache, Units.Int(cache.Child("ptCount").Attr("val")));
        var values = new double[count];
        Array.Fill(values, double.NaN);
        foreach (var point in cache.Children("pt"))
        {
            if (!int.TryParse(point.Attr("idx"), out var i) || i < 0 || i % stride != 0 || i / stride >= count) continue;
            // 「#N/A」などは、値なしとして扱う
            if (double.TryParse(point.Child("v")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && Math.Abs(v) < 1e200) values[i / stride] = v;
        }
        return (values, stride, cache.Child("formatCode")?.Value);
    }

    private static string[] Strings(XElement cache, int declared, int stride)
    {
        var (count, own) = Size(cache, declared);
        stride = Math.Max(stride, own);
        var result = new string[count];
        Array.Fill(result, "");
        foreach (var point in cache.Children("pt"))
            if (int.TryParse(point.Attr("idx"), out var i) && i >= 0 && i % stride == 0 && i / stride < count) result[i / stride] = point.Child("v")?.Value ?? "";
        return result;
    }

    /// <summary>点の数。書いてある数（ptCount）は信用せず、多すぎるものは等間隔に間引く。</summary>
    private static (int Count, int Stride) Size(XElement cache, int declared)
    {
        var last = -1;
        foreach (var point in cache.Children("pt"))
            if (int.TryParse(point.Attr("idx"), out var i) && i < 10_000_000) last = Math.Max(last, i);
        var count = Math.Clamp(declared, last + 1, Math.Max(last + 1, MaxPoints));
        var stride = (count + MaxPoints - 1) / MaxPoints;
        return (stride <= 1 ? count : (count + stride - 1) / stride, Math.Max(1, stride));
    }

    /// <summary>真偽の要素。要素が無ければ fallback、val が無ければ true（スキーマの既定）。</summary>
    public static bool Flag(XElement? parent, string name, bool fallback) => parent?.Child(name) is not { } e ? fallback : e.Attr("val") is not { } v || XmlNames.IsTrue(v);
}
