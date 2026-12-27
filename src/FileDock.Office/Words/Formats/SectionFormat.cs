using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Words.Formats;

/// <summary>段 1 つの幅と、次の段との間。</summary>
internal readonly record struct ColumnFormat(double Width, double Gap);

/// <summary>セクションの書式（w:sectPr）。長さは DIP。</summary>
internal sealed record SectionFormat
{
    // 紙の大きさ・余白が書かれていないときの値（Word の既定）
    public double PageWidth { get; init; } = Units.Twip(12240);
    public double PageHeight { get; init; } = Units.Twip(15840);
    public double Top { get; init; } = Units.Twip(1440);
    public double Bottom { get; init; } = Units.Twip(1440);
    public double Left { get; init; } = Units.Twip(1440);
    public double Right { get; init; } = Units.Twip(1440);
    public double Gutter { get; init; }
    public double HeaderDistance { get; init; } = Units.Twip(720);
    public double FooterDistance { get; init; } = Units.Twip(720);

    /// <summary>nextPage・continuous・oddPage・evenPage・nextColumn。</summary>
    public string Type { get; init; } = "nextPage";

    public IReadOnlyList<ColumnFormat> Columns { get; init; } = [];
    public bool ColumnSeparator { get; init; }
    public int ColumnCount { get; init; } = 1;
    public double ColumnGap { get; init; } = Units.Twip(720);

    public bool Vertical { get; init; }
    public string? VerticalAlignment { get; init; }
    public bool TitlePage { get; init; }

    /// <summary>1 行の高さの単位（文書グリッド）。無ければ 0。</summary>
    public double LinePitch { get; init; }

    /// <summary>グリッドによる、1 文字ごとの間隔の増減（DIP）。</summary>
    public double CharacterSpace { get; init; }

    public int? PageStart { get; init; }
    public string? PageFormat { get; init; }
    public XElement? PageBorders { get; init; }

    /// <summary>ヘッダー・フッターの部品の番号（種類「header-default」など → r:id）。</summary>
    public IReadOnlyDictionary<string, string> Parts { get; init; } = new Dictionary<string, string>();

    public string? FootnoteFormat { get; init; }

    /// <param name="previous">前のセクション（ヘッダー・フッターは、書いていなければ前のものを引き継ぐ）。</param>
    public static SectionFormat Read(XElement? e, SectionFormat? previous)
    {
        var parts = new Dictionary<string, string>(previous?.Parts ?? new Dictionary<string, string>());
        if (e is null) return new SectionFormat { Parts = parts };
        foreach (var reference in e.Elements())
        {
            var kind = reference.Name.LocalName switch { "headerReference" => "header", "footerReference" => "footer", _ => null };
            if (kind is not null && reference.RelationId("id") is { } id) parts[$"{kind}-{reference.W("type") ?? "default"}"] = id;
        }
        var size = e.Child("pgSz");
        var margin = e.Child("pgMar");
        var columns = e.Child("cols");
        var grid = e.Child("docGrid");
        var number = e.Child("pgNumType");
        var gridType = grid.W("type");
        var equal = columns.W("equalWidth") is not { } equalWidth || !WordXml.IsOff(equalWidth);
        var widths = columns.Children("col").Take(45).Select(c => new ColumnFormat(Math.Max(1, c.Length("w") ?? 0), Math.Max(0, c.Length("space") ?? 0))).ToList();
        var defaults = new SectionFormat();
        return new SectionFormat
        {
            PageWidth = Math.Clamp(size.Length("w") ?? defaults.PageWidth, 20, 6000), PageHeight = Math.Clamp(size.Length("h") ?? defaults.PageHeight, 20, 6000),
            Top = margin.Length("top") ?? defaults.Top, Bottom = margin.Length("bottom") ?? defaults.Bottom, Left = Math.Max(0, margin.Length("left") ?? defaults.Left), Right = Math.Max(0, margin.Length("right") ?? defaults.Right),
            Gutter = Math.Max(0, margin.Length("gutter") ?? 0), HeaderDistance = Math.Max(0, margin.Length("header") ?? defaults.HeaderDistance), FooterDistance = Math.Max(0, margin.Length("footer") ?? defaults.FooterDistance),
            Type = e.Val("type") ?? "nextPage", Columns = equal ? [] : widths, ColumnCount = equal ? Math.Clamp(columns.Int("num") ?? 1, 1, 45) : Math.Max(1, widths.Count), ColumnGap = Math.Max(0, columns.Length("space") ?? defaults.ColumnGap),
            ColumnSeparator = columns.W("sep") is { } separator && !WordXml.IsOff(separator),
            Vertical = e.Val("textDirection") is "tbRl" or "tbRlV" or "rl", VerticalAlignment = e.Val("vAlign"), TitlePage = e.Flag("titlePg") == true,
            LinePitch = gridType is "lines" or "linesAndChars" or "snapToChars" ? Math.Clamp(grid.Length("linePitch") ?? 0, 0, 2000) : 0,
            CharacterSpace = gridType is "linesAndChars" or "snapToChars" ? Units.Point(Math.Clamp((grid.Int("charSpace") ?? 0) / 4096.0, -20, 1000)) : 0,
            PageStart = number.Int("start"), PageFormat = number.W("fmt"), PageBorders = e.Child("pgBorders"), Parts = parts, FootnoteFormat = e.Child("footnotePr").Val("numFmt"),
        };
    }

    /// <summary>段の左端（本文の左端から）と幅。</summary>
    public List<(double X, double Width)> ColumnRects(double textWidth)
    {
        var result = new List<(double, double)>();
        if (Columns.Count > 0)
        {
            double x = 0;
            foreach (var column in Columns)
            {
                result.Add((x, column.Width));
                x += column.Width + column.Gap;
            }
            return result;
        }
        var width = Math.Max(1, (textWidth - ColumnGap * (ColumnCount - 1)) / ColumnCount);
        for (var i = 0; i < ColumnCount; i++) result.Add((i * (width + ColumnGap), width));
        return result;
    }
}
