namespace MiruDock.Documents.Sheets;

internal enum TableArea { WholeTable, FirstColumnStripe, SecondColumnStripe, FirstRowStripe, SecondRowStripe, LastColumn, FirstColumn, HeaderRow, TotalRow }

/// <summary>「テーブルとして書式設定」の、部分ごとの差分の書式。null・None は変えない所。Horizontal・Vertical は部分の中の線。</summary>
internal sealed record TableFormat
{
    public SheetColor? TextColor { get; init; }
    public bool Bold { get; init; }
    public SheetColor? Fill { get; init; }
    public BorderEdge Left { get; init; }
    public BorderEdge Right { get; init; }
    public BorderEdge Top { get; init; }
    public BorderEdge Bottom { get; init; }
    public BorderEdge Horizontal { get; init; }
    public BorderEdge Vertical { get; init; }
}

/// <summary>テーブルの書式（部分 → 差分の書式と、縞の太さ）。</summary>
internal sealed class TableStyle
{
    private readonly Dictionary<TableArea, (TableFormat Format, int Size)> _formats = [];

    public void Set(TableArea area, TableFormat format, int size = 1) => _formats[area] = (format, Math.Max(1, size));

    public TableFormat? this[TableArea area] => _formats.TryGetValue(area, out var f) ? f.Format : null;

    public int StripeSize(TableArea area) => _formats.TryGetValue(area, out var f) ? f.Size : 1;

    /// <summary>
    /// 組み込みの書式（TableStyleLight1〜21・Medium1〜28・Dark1〜11）。定義はファイルに書かれないので、規則から作る。
    /// 7 つずつの組で、組の 1 つ目は無彩色、2〜7 つ目はアクセント 1〜6 の色違い。色と外側の線は、LibreOffice が書き出した定義と突き合わせた。
    /// </summary>
    public static TableStyle? BuiltIn(string name, SheetPalette palette)
    {
        const string prefix = "TableStyle";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var rest = name.AsSpan(prefix.Length);
        var digits = rest.IndexOfAnyInRange('1', '9');
        if (digits < 0 || !int.TryParse(rest[digits..], out var number)) return null;
        var kind = (number - 1) % 7;
        var group = (number - 1) / 7;
        return rest[..digits] switch
        {
            "Light" when number <= 21 => Light(group, kind, palette),
            "Medium" when number <= 28 => Medium(group, kind, palette),
            "Dark" when number <= 7 => Dark(kind, palette),
            "Dark" when number <= 11 => DarkPair(number - 8, palette),
            _ => null,
        };
    }

    private static BorderEdge Thin(SheetColor color) => new(BorderLine.Thin, color);

    private static BorderEdge DoubleLine(SheetColor color) => new(BorderLine.Double, color);

    private static TableFormat Box(SheetColor color) => new() { Left = Thin(color), Right = Thin(color), Top = Thin(color), Bottom = Thin(color) };

    private static TableStyle Create(TableFormat whole, TableFormat stripe, TableFormat edgeColumn, TableFormat header, TableFormat total)
    {
        var style = new TableStyle();
        style.Set(TableArea.WholeTable, whole);
        style.Set(TableArea.FirstRowStripe, stripe);
        style.Set(TableArea.FirstColumnStripe, stripe);
        style.Set(TableArea.FirstColumn, edgeColumn);
        style.Set(TableArea.LastColumn, edgeColumn);
        style.Set(TableArea.HeaderRow, header);
        style.Set(TableArea.TotalRow, total);
        return style;
    }

    private static TableStyle Light(int group, int kind, SheetPalette palette)
    {
        SheetColor white = palette.Theme[0], black = palette.Theme[1];
        var main = kind == 0 ? black : palette.Theme[3 + kind];
        var pale = kind == 0 ? SheetPalette.Tint(white, -0.15) : SheetPalette.Tint(main, 0.8);
        switch (group)
        {
            case 0:
                var text = kind == 0 ? black : SheetPalette.Tint(main, -0.25);
                var bold = new TableFormat { TextColor = text, Bold = true };
                return Create(new TableFormat { TextColor = text, Top = Thin(main), Bottom = Thin(main) }, new TableFormat { Fill = pale }, bold,
                    bold with { Bottom = Thin(main) }, bold with { Top = Thin(main) });
            case 1:
                var strong = new TableFormat { TextColor = black, Bold = true };
                var lines = new TableFormat { Top = Thin(main) };
                var style = Create(Box(main) with { TextColor = black }, lines, strong,
                    new TableFormat { TextColor = white, Bold = true, Fill = main }, strong with { Top = DoubleLine(main) });
                style.Set(TableArea.SecondRowStripe, lines);
                style.Set(TableArea.FirstColumnStripe, new TableFormat { Left = Thin(main) });
                style.Set(TableArea.SecondColumnStripe, new TableFormat { Left = Thin(main) });
                return style;
            default:
                var plain = new TableFormat { TextColor = black, Bold = true };
                return Create(Box(main) with { TextColor = black, Horizontal = Thin(main), Vertical = Thin(main) }, new TableFormat { Fill = pale }, plain,
                    plain with { Bottom = Thin(main) }, plain with { Top = DoubleLine(main) });
        }
    }

    private static TableStyle Medium(int group, int kind, SheetPalette palette)
    {
        SheetColor white = palette.Theme[0], black = palette.Theme[1];
        var main = kind == 0 ? black : palette.Theme[3 + kind];
        var pale = kind == 0 ? SheetPalette.Tint(white, -0.15) : SheetPalette.Tint(main, 0.8);
        var middle = kind == 0 ? SheetPalette.Tint(white, -0.35) : SheetPalette.Tint(main, 0.6);
        var line = Thin(kind == 0 ? black : SheetPalette.Tint(main, 0.4));
        var bold = new TableFormat { TextColor = black, Bold = true };
        var inverted = new TableFormat { TextColor = white, Bold = true, Fill = main };
        var box = new TableFormat { TextColor = black, Left = line, Right = line, Top = line, Bottom = line, Horizontal = line };
        switch (group)
        {
            case 0:
                return Create(box, new TableFormat { Fill = pale }, bold, inverted, bold with { Top = DoubleLine(main) });
            case 1:
                return Create(new TableFormat { TextColor = black, Fill = pale, Horizontal = Thin(white), Vertical = Thin(white) }, new TableFormat { Fill = middle }, inverted,
                    inverted with { Bottom = new BorderEdge(BorderLine.Medium, white) }, inverted with { Top = new BorderEdge(BorderLine.Medium, white) });
            case 2:
                var whole = kind == 0 ? Box(black) with { TextColor = black } : new TableFormat { TextColor = black, Top = Thin(black), Bottom = Thin(black) };
                return Create(whole, new TableFormat { Fill = SheetPalette.Tint(white, -0.15) }, inverted,
                    inverted with { Bottom = Thin(black) }, new TableFormat { Top = DoubleLine(black) });
            default:
                return Create(box with { Fill = pale, Vertical = line }, new TableFormat { Fill = middle }, bold, bold, bold with { Top = Thin(main) });
        }
    }

    private static TableStyle Dark(int kind, SheetPalette palette)
    {
        SheetColor white = palette.Theme[0], black = palette.Theme[1];
        var main = kind == 0 ? SheetPalette.Tint(black, 0.45) : palette.Theme[3 + kind];
        var stripe = kind == 0 ? SheetPalette.Tint(black, 0.25) : SheetPalette.Tint(main, -0.25);
        var total = kind == 0 ? SheetPalette.Tint(black, 0.15) : SheetPalette.Tint(main, -0.5);
        var bold = new TableFormat { TextColor = white, Bold = true };
        var style = Create(new TableFormat { TextColor = white, Fill = main }, new TableFormat { Fill = stripe }, bold with { Fill = stripe, Right = Thin(white) },
            bold with { Fill = black, Bottom = Thin(white) }, bold with { Fill = total, Top = Thin(white) });
        style.Set(TableArea.LastColumn, bold with { Fill = stripe, Left = Thin(white) });
        return style;
    }

    /// <summary>Dark8〜11: 地と見出しで違うアクセントを使う組。</summary>
    private static TableStyle DarkPair(int index, SheetPalette palette)
    {
        SheetColor white = palette.Theme[0], black = palette.Theme[1];
        var main = index == 0 ? default : palette.Theme[2 + 2 * index];
        var bold = new TableFormat { TextColor = black, Bold = true };
        return Create(
            new TableFormat { TextColor = black, Fill = index == 0 ? SheetPalette.Tint(white, -0.15) : SheetPalette.Tint(main, 0.8) },
            new TableFormat { Fill = index == 0 ? SheetPalette.Tint(white, -0.35) : SheetPalette.Tint(main, 0.6) },
            bold,
            new TableFormat { TextColor = white, Fill = index == 0 ? black : palette.Theme[3 + 2 * index] },
            bold with { Top = DoubleLine(black) });
    }
}

/// <summary>シートの中のテーブル。範囲は見出し・集計の行を含む。</summary>
internal sealed record SheetTable(CellRange Range, int HeaderRows, int TotalRows, TableStyle Style, bool FirstColumn, bool LastColumn, bool RowStripes, bool ColumnStripes)
{
    /// <summary>この位置に当たる部分を、弱い順に（後のものが勝つ）。</summary>
    private IEnumerable<(TableArea Area, CellRange Region)> AreasAt(int row, int column)
    {
        yield return (TableArea.WholeTable, Range);
        var body = Range with { Top = Range.Top + HeaderRows, Bottom = Range.Bottom - TotalRows };
        if (body.Contains(row, column))
        {
            if (ColumnStripes && StripeAt(TableArea.FirstColumnStripe, TableArea.SecondColumnStripe, column - Range.Left) is var (columnArea, columnStart, columnSize))
                yield return (columnArea, body with { Left = Range.Left + columnStart, Right = Math.Min(Range.Right, Range.Left + columnStart + columnSize - 1) });
            if (RowStripes && StripeAt(TableArea.FirstRowStripe, TableArea.SecondRowStripe, row - body.Top) is var (rowArea, rowStart, rowSize))
                yield return (rowArea, body with { Top = body.Top + rowStart, Bottom = Math.Min(body.Bottom, body.Top + rowStart + rowSize - 1) });
        }
        if (LastColumn && column == Range.Right) yield return (TableArea.LastColumn, Range with { Left = Range.Right });
        if (FirstColumn && column == Range.Left) yield return (TableArea.FirstColumn, Range with { Right = Range.Left });
        if (row < Range.Top + HeaderRows) yield return (TableArea.HeaderRow, Range with { Bottom = Range.Top + HeaderRows - 1 });
        if (row > Range.Bottom - TotalRows) yield return (TableArea.TotalRow, Range with { Top = Range.Bottom - TotalRows + 1 });
    }

    private (TableArea Area, int Start, int Size) StripeAt(TableArea first, TableArea second, int index)
    {
        int a = Style.StripeSize(first), b = Style.StripeSize(second);
        var start = index / (a + b) * (a + b);
        return index - start < a ? (first, start, a) : (second, start + a, b);
    }

    /// <summary>この位置の差分の書式を重ねたもの。同じ組み合わせになる位置は同じ値になる（書式の使い回し用）。</summary>
    public TableFormat FormatAt(int row, int column)
    {
        var result = new TableFormat();
        foreach (var (area, region) in AreasAt(row, column))
        {
            if (Style[area] is not { } format) continue;
            static BorderEdge Over(BorderEdge edge, BorderEdge before) => edge.IsVisible ? edge : before;
            result = new TableFormat
            {
                TextColor = format.TextColor ?? result.TextColor,
                Bold = format.Bold || result.Bold,
                Fill = format.Fill ?? result.Fill,
                Left = Over(column == region.Left ? format.Left : format.Vertical, result.Left),
                Right = Over(column == region.Right ? format.Right : format.Vertical, result.Right),
                Top = Over(row == region.Top ? format.Top : format.Horizontal, result.Top),
                Bottom = Over(row == region.Bottom ? format.Bottom : format.Horizontal, result.Bottom),
            };
        }
        return result;
    }

    /// <summary>セルの書式に重ねる。セルに直接付けた書式の方が強い。</summary>
    public static CellStyle Apply(CellStyle style, TableFormat format)
    {
        static BorderEdge Under(BorderEdge own, BorderEdge table) => own.IsVisible ? own : table;
        var borders = style.Borders with
        {
            Left = Under(style.Borders.Left, format.Left),
            Right = Under(style.Borders.Right, format.Right),
            Top = Under(style.Borders.Top, format.Top),
            Bottom = Under(style.Borders.Bottom, format.Bottom),
        };
        // 既定の黒は「色を付けていない」とみなす（標準の書体の色はファイルに黒と書かれていることが多い）
        var ownColor = style.Font.Color is { } color && color != SheetColor.Black ? color : (SheetColor?)null;
        return style with
        {
            Font = style.Font with { Color = ownColor ?? format.TextColor ?? style.Font.Color, Bold = style.Font.Bold || format.Bold },
            Fill = style.Fill ?? format.Fill,
            Borders = borders,
        };
    }
}
