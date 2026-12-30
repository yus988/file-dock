using System.Windows;
using MiruDock.Office.Words.Figures;
using MiruDock.Office.Words.Formats;
using MiruDock.Office.Words.Reading;

namespace MiruDock.Office.Words.Layout;

/// <summary>浮いている図の位置の基準（すべて同じ座標）。</summary>
internal sealed record FlowGeometry(Rect Page, Rect Margin, Rect Column)
{
    public bool IsEvenPage { get; init; }

    /// <summary>用紙の設定どおりの、縦の余白。図の大きさの割合はこちらで決まり、位置（Margin）は、ヘッダー・フッターに押された後の範囲で決まる。</summary>
    public (double Top, double Bottom)? SetMargins { get; init; }
}

/// <summary>ページ番号などの値。</summary>
internal sealed record FieldValues(int Page, int PageCount, int SectionPages, int Section, string? PageFormat)
{
    public static FieldValues Default { get; } = new(1, 1, 1, 1, null);

    /// <summary>STYLEREF の値を探す（ページのヘッダー・フッターだけで使える）。</summary>
    public Func<FieldTag, string?>? StyleText { get; init; }

    /// <summary>計算した値。null なら、ファイルに残っている値を出す。</summary>
    public string? Text(FieldTag tag) => tag.Kind == FieldKind.StyleText ? StyleText?.Invoke(tag) : Number(tag).PadLeft(tag.Digits, '0');

    private string Number(FieldTag tag) => tag.Kind switch
    {
        FieldKind.Page => NumberFormats.Format(tag.Format ?? PageFormat ?? "decimal", Page),
        FieldKind.PageCount => NumberFormats.Format(tag.Format ?? "decimal", PageCount),
        FieldKind.SectionPages => NumberFormats.Format(tag.Format ?? "decimal", SectionPages),
        _ => NumberFormats.Format(tag.Format ?? "decimal", Section),
    };
}

/// <summary>文字がよける範囲。Side は、図のどちら側に文字を流すか。Full は、左右のどちらにも流さない。</summary>
internal sealed record Exclusion(Rect Bounds, string Side, bool Full, object Source);

/// <summary>
/// 本文のどこまで置いたか。Block は次に置くもの、Position は段落なら字形の番号、表なら行の番号。
/// Offsets は途中まで置いた表の行の、セルごとの続きの位置。
/// </summary>
internal sealed record Cursor(int Block, int Position = 0, IReadOnlyDictionary<TableCell, double>? Offsets = null)
{
    public static Cursor Start { get; } = new(0);

    public bool IsFresh => Position == 0 && Offsets is null;
}

/// <summary>1 つ置こうとした結果。Full は、残りの高さに入りきらなかった。</summary>
internal enum FlowOutcome { Done, Full, PageBreak, ColumnBreak, NeedsPage }

/// <summary>脚注を、置いた行と同じページに入れるための窓口。</summary>
internal interface INotes
{
    /// <summary>ids を足したら、本文の下にさらに要る高さ。</summary>
    double HeightFor(IReadOnlyList<string> ids);

    void Add(IReadOnlyList<string> ids);
}

/// <summary>四角の範囲。おかしな余白や字下げで幅・高さが負になる文書では、空の範囲にする（Rect は負の大きさを受け付けない）。</summary>
internal static class Rects
{
    public static Rect Of(double x, double y, double width, double height) => new(x, y, Math.Max(0, width), Math.Max(0, height));
}
