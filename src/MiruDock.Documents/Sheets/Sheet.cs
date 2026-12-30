using System.Globalization;

namespace MiruDock.Documents.Sheets;

public enum CellKind : byte { Empty, Number, Text, Boolean, Error }

/// <summary>一部だけ書式の違う文字列。Font が null の部分はセルの書式のまま。</summary>
public sealed record RichText(string Text, IReadOnlyList<RichTextRun> Runs);

public readonly record struct RichTextRun(int Start, int Length, SheetFont? Font);

/// <summary>セル 1 つ。数百万個を持つので小さな構造体にする。</summary>
public readonly struct SheetCell
{
    private readonly object? _content;
    private readonly object? _formula;

    internal SheetCell(int column, int style, CellKind kind, double number = 0, object? content = null, object? formula = null)
    {
        Column = column;
        Style = style;
        Kind = kind;
        Number = number;
        _content = content;
        _formula = formula;
    }

    internal SheetCell WithStyle(int style) => new(Column, style, Kind, Number, _content, _formula);

    public int Column { get; }

    /// <summary>書式の番号（Sheet.Styles の添字）。</summary>
    public int Style { get; }

    public CellKind Kind { get; }

    /// <summary>数値・日付・真偽（1 / 0）の値。</summary>
    public double Number { get; }

    /// <summary>文字列・エラーの文字。CSV の数値では、ファイルに書かれているままの文字。</summary>
    public string? Text => _content as string ?? (_content as RichText)?.Text;

    public RichText? Rich => _content as RichText;

    public bool HasFormula => _formula is not null;

    /// <summary>数式（先頭の = を含む）。無ければ null。</summary>
    internal string? FormulaAt(int row) => _formula switch
    {
        string text => "=" + text,
        SharedFormula shared => "=" + shared.At(row, Column),
        _ => null,
    };
}

/// <summary>行。Height はポイント（null = 既定か、中身に合わせる）。Style は行全体の書式（無ければ -1）。</summary>
public sealed class SheetRow
{
    internal SheetRow(double? height, bool hidden, int style, SheetCell[] cells)
    {
        Height = height;
        Hidden = hidden;
        Style = style;
        CellArray = cells;
    }

    public double? Height { get; }
    public bool Hidden { get; }
    public int Style { get; }

    /// <summary>列の順に並んだセル（空のセルは書式だけのものも含む）。</summary>
    public ReadOnlySpan<SheetCell> Cells => CellArray;

    internal SheetCell[] CellArray { get; }

    /// <summary>column 以上で最初のセルの添字（無ければ Cells.Length）。</summary>
    public int IndexFrom(int column)
    {
        int lo = 0, hi = CellArray.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (CellArray[mid].Column < column) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}

/// <summary>列の指定。Width は標準の文字の幅を 1 とする Excel の単位（null = 既定）。Style は列全体の書式（無ければ -1）。</summary>
public sealed record SheetColumns(int First, int Last, double? Width, bool Hidden, int Style);

/// <summary>画像の角の位置（セルと、そこからのずれ。ずれは DIP）。</summary>
public readonly record struct ImageCorner(int Row, int Column, double OffsetX, double OffsetY);

/// <summary>
/// 貼られた画像。From があればその位置から、無ければ X・Y（DIP）から。To があればそこまで、無ければ Width・Height（DIP）の大きさ。
/// Crop は元の画像のうち使わない割合（左・上・右・下、0〜1）。
/// </summary>
public sealed record SheetImage(byte[] Data, ImageCorner? From, ImageCorner? To, double X, double Y, double Width, double Height,
    (double Left, double Top, double Right, double Bottom) Crop);

/// <summary>シート 1 枚の中身（読み終えたら変わらない。どのスレッドから読んでもよい）。</summary>
public sealed class Sheet
{
    internal Sheet(string name, IReadOnlyList<CellStyle> styles, SheetFont normalFont, SheetRow?[] rows)
    {
        Name = name;
        Styles = styles;
        NormalFont = normalFont;
        Rows = rows;
    }

    internal SheetRow?[] Rows { get; }

    public string Name { get; }
    public IReadOnlyList<CellStyle> Styles { get; }

    /// <summary>ブックの標準の書体（列の幅の単位の元）。</summary>
    public SheetFont NormalFont { get; }

    /// <summary>中身か見える書式のある最後の行・列まで（結合・画像を含む）。</summary>
    public int RowCount { get; internal init; }

    public int ColumnCount { get; internal init; }

    /// <summary>高さ・中身の指定のある行まで（RowAt が null でないことのある範囲）。RowCount より多いことがある。</summary>
    public int DefinedRowCount => Rows.Length;

    public IReadOnlyList<SheetColumns> Columns { get; internal init; } = [];

    /// <summary>列の既定の幅（Excel の単位）。null なら BaseColumnWidth 文字分。</summary>
    public double? DefaultColumnWidth { get; internal init; }

    public int BaseColumnWidth { get; internal init; } = 8;

    /// <summary>行の既定の高さ（ポイント）。null なら標準の書体に合わせる。</summary>
    public double? DefaultRowHeight { get; internal init; }

    /// <summary>指定の無い行を隠す（使わない行をまとめて隠したシート）。</summary>
    public bool DefaultRowHidden { get; internal init; }

    public IReadOnlyList<CellRange> Merges { get; internal init; } = [];
    public int FrozenRows { get; internal init; }
    public int FrozenColumns { get; internal init; }
    public bool ShowGridLines { get; internal init; } = true;
    public bool ShowZeros { get; internal init; } = true;
    public bool Date1904 { get; internal init; }
    public IReadOnlyList<SheetImage> Images { get; internal init; } = [];

    /// <summary>グラフがある（描かないので、その旨を出す）。</summary>
    public bool HasChart { get; internal init; }

    /// <summary>上限を超えたので途中まで。</summary>
    public bool Truncated { get; internal init; }

    /// <summary>計算済みの値が保存されていない数式がある（Excel 以外で作ったファイル）。そのセルは空に見える。</summary>
    public bool HasUncalculatedFormula { get; internal init; }

    public SheetRow? RowAt(int row) => (uint)row < (uint)Rows.Length ? Rows[row] : null;

    public bool TryGetCell(int row, int column, out SheetCell cell)
    {
        cell = default;
        if (RowAt(row) is not { } data) return false;
        var i = data.IndexFrom(column);
        if (i >= data.CellArray.Length || data.CellArray[i].Column != column) return false;
        cell = data.CellArray[i];
        return true;
    }

    public CellStyle StyleOf(in SheetCell cell) => StyleByIndex(cell.Style);

    /// <summary>セルの書式。セルが無い所は、行の書式 → 列の書式 → 既定。</summary>
    public CellStyle StyleAt(int row, int column)
    {
        if (TryGetCell(row, column, out var cell)) return StyleOf(cell);
        if (RowAt(row) is { Style: >= 0 } data) return StyleByIndex(data.Style);
        foreach (var c in Columns)
        {
            if (column >= c.First && column <= c.Last) return StyleByIndex(c.Style);
        }
        return Styles[0];
    }

    private CellStyle StyleByIndex(int index) => Styles[(uint)index < (uint)Styles.Count ? index : 0];

    /// <summary>表示形式を当てた文字。</summary>
    public FormattedCell Format(in SheetCell cell)
    {
        switch (cell.Kind)
        {
            case CellKind.Number:
                if (cell.Text is { } raw) return new FormattedCell(raw);
                if (cell.Number == 0 && !ShowZeros) return FormattedCell.Empty;
                return StyleOf(cell).Format.Format(cell.Number, Date1904);
            case CellKind.Text:
                return StyleOf(cell).Format.FormatText(cell.Text ?? string.Empty);
            case CellKind.Boolean:
                return new FormattedCell(cell.Number != 0 ? "TRUE" : "FALSE");
            case CellKind.Error:
                return new FormattedCell(cell.Text ?? "#VALUE!");
            default:
                return FormattedCell.Empty;
        }
    }

    /// <summary>表示している文字（コピー用）。</summary>
    public string DisplayText(int row, int column) => TryGetCell(row, column, out var cell) ? Format(cell).Text : string.Empty;

    /// <summary>
    /// 表示形式で丸めていない中身（Excel の数式バーに出る値）。日付・時刻は年月日・時分秒。
    /// </summary>
    public string RawText(int row, int column)
    {
        if (!TryGetCell(row, column, out var cell)) return string.Empty;
        if (cell.Kind != CellKind.Number || cell.Text is not null) return cell.Kind == CellKind.Text ? cell.Text ?? string.Empty : Format(cell).Text;
        var format = StyleOf(cell).Format;
        if (format.HasCalendar && cell.Number >= 0)
            return NumberFormat.Parse(cell.Number % 1 == 0 ? "yyyy/m/d" : cell.Number < 1 ? "h:mm:ss" : "yyyy/m/d h:mm:ss").Format(cell.Number, Date1904).Text;
        if (format.IsDate && cell.Number >= 0) return NumberFormat.Parse("[h]:mm:ss").Format(cell.Number, Date1904).Text;
        return cell.Number.ToString("G15", CultureInfo.InvariantCulture);
    }

    /// <summary>数式（先頭の = を含む）。無ければ null。</summary>
    public string? FormulaAt(int row, int column) => TryGetCell(row, column, out var cell) ? cell.FormulaAt(row) : null;
}
