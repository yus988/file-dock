using System.Xml.Linq;

namespace MiruDock.Office.Charts;

internal enum ChartKind { Bar, Line, Area, Pie, Doughnut, Scatter, Bubble, Radar, Stock }

internal enum StackKind { None, Stacked, Percent }

internal enum AxisKind { Category, Date, Value }

/// <summary>系列。値の無い点は NaN。Xml は c:ser（塗り・線・マーカー・ラベルなどの書式は、描くときに読む）。</summary>
internal sealed class ChartSeries
{
    public required XElement Xml { get; init; }

    /// <summary>既定の色とマーカーを決める番号（c:idx）。</summary>
    public int Index { get; init; }

    public int Order { get; init; }

    public string Name { get; init; } = "";
    public double[] Values { get; init; } = [];

    /// <summary>散布図・バブルの横の値。無ければ 1、2、3…。</summary>
    public double[]? X { get; init; }

    public double[]? Sizes { get; init; }

    /// <summary>項目の名前（軸の表示形式を当てた後）。</summary>
    public string[] Categories { get; init; } = [];

    /// <summary>項目が数のときの値（日付の軸に使う）。</summary>
    public double[]? CategoryValues { get; init; }

    /// <summary>2 段目より外側の項目の名前（段ごとに、始まりの番号と名前）。</summary>
    public IReadOnlyList<List<(int Start, string Name)>> OuterLevels { get; init; } = [];

    /// <summary>値の表示形式。</summary>
    public string? Format { get; init; }

    /// <summary>間引いたとき、残した点の間隔。</summary>
    public int Stride { get; init; } = 1;

    public double Value(int index) => index >= 0 && index < Values.Length ? Values[index] : double.NaN;
}

/// <summary>同じ種類の系列の集まり（c:barChart など）。1 つのグラフに複数あってよい。</summary>
internal sealed class ChartGroup
{
    public required ChartKind Kind { get; init; }
    public required XElement Xml { get; init; }
    public IReadOnlyList<ChartSeries> Series { get; init; } = [];
    public StackKind Stack { get; init; }

    /// <summary>横棒。</summary>
    public bool Horizontal { get; init; }

    public bool VaryColors { get; init; }

    /// <summary>項目の軸（散布図・バブルでは横の値の軸）と、値の軸。</summary>
    public ChartAxis? Category { get; set; }

    public ChartAxis? Value { get; set; }

    public int PointCount => Series.Count == 0 ? 0 : Series.Max(s => Math.Max(s.Values.Length, s.Categories.Length));
}

/// <summary>軸。Scale から後は、値を集めた後に決める。</summary>
internal sealed class ChartAxis
{
    public required AxisKind Kind { get; init; }
    public required XElement Xml { get; init; }
    public string Id { get; init; } = "";
    public string CrossId { get; init; } = "";
    public bool Deleted { get; init; }
    public bool Reversed { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Major { get; init; }
    public double? LogBase { get; init; }

    public ChartAxis? Cross { get; set; }

    /// <summary>横に伸びる軸。</summary>
    public bool IsHorizontal { get; set; }

    /// <summary>項目が目盛りの間に来る（false なら目盛りの上）。</summary>
    public bool Between { get; set; } = true;

    public AxisScale Scale { get; set; } = AxisScale.Unit;
    public AxisLabels Labels { get; set; } = AxisLabels.None;
}

/// <summary>グラフ全体。</summary>
internal sealed class ChartData
{
    public required XElement Space { get; init; }
    public required XElement Chart { get; init; }
    public required XElement PlotArea { get; init; }
    public IReadOnlyList<ChartGroup> Groups { get; init; } = [];
    public IReadOnlyList<ChartAxis> Axes { get; init; } = [];
    public bool Date1904 { get; init; }

    public IEnumerable<ChartSeries> Series => Groups.SelectMany(g => g.Series);
}
