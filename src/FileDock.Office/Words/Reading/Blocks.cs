using System.Xml.Linq;
using FileDock.Office.Text;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Layout;

namespace FileDock.Office.Words.Reading;

/// <summary>本文の中身 1 つ（段落か表）。</summary>
internal abstract class Block;

/// <summary>段落。書式は継承を決め終えたもの。</summary>
internal sealed class ParagraphBlock(ParagraphFormat format, string? style, CharStyle mark) : Block
{
    public ParagraphFormat Format { get; set; } = format;

    /// <summary>段落スタイルの名前（同じスタイルの段落の間を詰めるときに使う）。</summary>
    public string? Style { get; } = style;

    /// <summary>段落記号の書式（空の段落の高さになる）。</summary>
    public CharStyle Mark { get; } = mark;

    /// <summary>段落記号の高さを、日本語の書体で決める。</summary>
    public bool HasEastAsianMark { get; init; }

    public List<Inline> Inlines { get; } = [];

    public double Left { get; set; }

    public double Right { get; set; }

    public double FirstLine { get; set; }

    /// <summary>段落記号が隠し文字で、次の段落と 1 行につながる（Word の「スタイル区切り」）。</summary>
    public bool JoinsNext { get; set; }

    /// <summary>セクションの終わりの印が付いている。</summary>
    public bool EndsSection { get; set; }

    /// <summary>ページ番号など、置くページで変わる文字がある。</summary>
    public bool HasFields { get; set; }

    /// <summary>右端・中央に揃える特別なタブ（w:ptab）。</summary>
    public List<TabAlignment>? PositionTabs { get; set; }

    /// <summary>字形の並び（一度作ったら使い回す）。</summary>
    public Glyph[]? Glyphs { get; set; }
}

internal sealed class TableBlock : Block
{
    public required TableFormat Format { get; init; }

    public required double[] Grid { get; init; }

    public required IReadOnlyList<TableRow> Rows { get; init; }

    public int Columns => Grid.Length;

    /// <summary>セルの中に、置くページで変わる文字がある。</summary>
    public bool HasFields => _hasFields ??= Rows.Any(r => r.Cells.Any(c => c.Blocks.Any(b => b is ParagraphBlock { HasFields: true } or TableBlock { HasFields: true })));

    private bool? _hasFields;

    /// <summary>組んだ寸法（同じ幅なら使い回す）。</summary>
    public TableLayout? Layout { get; set; }
}

internal sealed class TableRow
{
    public required IReadOnlyList<TableCell> Cells { get; init; }

    public double? Height { get; init; }

    public bool IsExact { get; init; }

    public bool CannotSplit { get; init; }

    public bool IsHeader { get; init; }

    public string? Alignment { get; init; }

    /// <summary>この行だけの罫線（w:tblPrEx）。</summary>
    public Borders? Borders { get; init; }
}

internal sealed class TableCell
{
    public required CellFormat Format { get; init; }

    /// <summary>左端の列の番号と、またがる列の数。</summary>
    public required int Column { get; init; }

    public required int Span { get; init; }

    /// <summary>上のセルとつながっている（縦の結合の 2 つ目から）。</summary>
    public bool Continues { get; init; }

    public required List<Block> Blocks { get; init; }
}

internal enum FieldKind { Page, PageCount, SectionPages, Section, StyleText }

/// <summary>置くページで決まる文字。TextInline の Tag に付ける。</summary>
internal sealed record FieldTag(FieldKind Kind, string? Format)
{
    /// <summary>数字の最小の桁数（\# "00" なら 2）。</summary>
    public int Digits { get; init; }

    /// <summary>STYLEREF が探すスタイルの名前。</summary>
    public string? Style { get; init; }

    /// <summary>STYLEREF で、ページの最後のものを出す（\l）。</summary>
    public bool TakesLast { get; init; }
}

/// <summary>脚注の印のある場所。AnchorInline の Tag に付ける。</summary>
internal sealed record NoteReference(string Id);

/// <summary>文字の飾りのうち、共通の描き方に無いもの（囲み線・圏点）。TextInline の Tag に付ける。</summary>
internal sealed record RunDecoration(BorderLine? Border, string? Emphasis);

/// <summary>セクション（同じ用紙・段組み・ヘッダーの範囲）。</summary>
internal sealed record Section(SectionFormat Format, List<Block> Blocks);

/// <summary>段落を読むときの、置かれている場所の前提（表のスタイル・地の色）。</summary>
internal sealed record BlockContext(ParagraphFormat Paragraph, RunFormat Run, bool OnDark, int TableDepth)
{
    public static BlockContext Body { get; } = new(ParagraphFormat.Empty, RunFormat.Empty, false, 0);
}
