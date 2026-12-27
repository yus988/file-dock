using System.Windows;
using FileDock.Office.Text;
using FileDock.Office.Words.Figures;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>
/// 1 つの段（または、表のセル・テキスト ボックスなど高さに限りの無い枠）に、段落と表を上から順に置く。
/// ページや段を替えるのは呼ぶ側（Paginator）で、ここは「入るだけ置いて、続きの位置を返す」。
/// </summary>
internal sealed partial class Flow(WordDocument document, Frame target)
{
    // 段落の前後の空きの「自動」（HTML の見た目に合わせた値。Word の出力を測ると 14 ポイント）
    private static readonly double AutoSpacing = Units.Point(14);

    /// <summary>段の途中の状態。やり直すときに、丸ごと戻す。</summary>
    public struct State
    {
        public double Y;

        /// <summary>直前の段落。間の空き・囲みのつながりを決める。</summary>
        public ParagraphBlock? Last;

        /// <summary>直前の段落の、後ろの空き（まだ置いていない）。</summary>
        public double After;

        /// <summary>次の段落の前の空きから差し引く分。ふつうは After と同じ。</summary>
        public double Covered;

        /// <summary>いま置いている段落の前の空きのうち、直前の段落の後ろの空きを越える分。</summary>
        public double OwnSpace;

        /// <summary>段の頭（まだ何も置いていない）。</summary>
        public bool AtTop;

        /// <summary>段の頭でも、段落の前の空きを残す（文書・セクションの始まり、セルの中）。</summary>
        public bool KeepsSpaceAtTop;
    }

    private State _state = new() { AtTop = true, KeepsSpaceAtTop = true };

    /// <summary>1 行も入らなくても置く場所（ページの頭で、まだ何も置いていない）。次のページに送っても、広くならない。</summary>
    public bool IsForced => _state.AtTop && IsPageTop;

    /// <summary>この段が、ページの頭から始まる（同じページの途中から始まった段組みではない）。</summary>
    public bool IsPageTop { get; set; } = true;

    public ref State Current => ref _state;

    public Frame Target => target;

    public double X { get; set; }

    public double Width { get; set; }

    public double Top { get; set; }

    public double Bottom { get; set; } = double.PositiveInfinity;

    public required FlowGeometry Geometry { get; set; }

    public FieldValues Fields { get; set; } = FieldValues.Default;

    /// <summary>文書グリッドの 1 行の高さ（使わないなら 0）と、1 文字ごとの間隔。</summary>
    public double LinePitch { get; set; }

    public double CharacterSpace { get; set; }

    public bool IsVertical { get; set; }

    /// <summary>表のセルの中。</summary>
    public bool IsCell { get; init; }

    /// <summary>位置を決めて置く段落を、ふつうの段落として扱う（その段落の枠の中を組むとき）。</summary>
    public bool IgnoresFrames { get; init; }

    public INotes? Notes { get; set; }

    public List<Exclusion> Exclusions { get; } = [];

    /// <summary>先に置いた文字の上に来てしまった図。呼ぶ側は、この図を先に知らせた状態で、ページの頭からやり直す。</summary>
    public Exclusion? Overlap { get; set; }

    /// <summary>縦書きの本文で、図の範囲（紙の座標）を行の座標に直す。横書きなら null。</summary>
    public Func<Rect, Rect>? ToLines { get; init; }

    /// <summary>図を置く枠。縦書きの本文では、文字とは別の（回さない）枠になる。</summary>
    public Frame? FigureTarget { get; init; }

    public void StartColumn(double x, double width, double top, double bottom, bool keepsSpace)
    {
        (X, Width, Top, Bottom) = (x, width, top, bottom);
        _state = new State { Y = top, AtTop = true, KeepsSpaceAtTop = keepsSpace };
    }

    /// <summary>cursor の 1 つを置く。Full・PageBreak・ColumnBreak のとき、next から次の段で続ける。</summary>
    public FlowOutcome Place(IReadOnlyList<Block> blocks, Cursor cursor, out Cursor next)
    {
        document.Cancellation.ThrowIfCancellationRequested();
        Overlap = null;
        if (blocks[cursor.Block] is TableBlock table) return PlaceTable(blocks, table, cursor, out next);
        var paragraph = (ParagraphBlock)blocks[cursor.Block];
        if (!IgnoresFrames && paragraph.Format.Frame is not null && cursor.IsFresh) return PlaceFramed(blocks, cursor, out next);
        return PlaceParagraph(blocks, paragraph, cursor, out next);
    }

    /// <summary>段落の前の空きと、直前の段落の後ろの空きを合わせた、実際の空き（大きい方）。</summary>
    private double SpaceBefore(ParagraphBlock paragraph)
    {
        var space = MeasureSpaceBefore(paragraph);
        _state.OwnSpace = Math.Max(0, space - _state.After);
        return space;
    }

    private double MeasureSpaceBefore(ParagraphBlock paragraph)
    {
        var format = paragraph.Format;
        var before = format.BeforeAuto == true ? _state.AtTop ? 0 : AutoSpacing : format.BeforeLines is { } lines and not 0 ? lines * LineUnit : format.Before ?? 0;
        if (_state is { AtTop: true, KeepsSpaceAtTop: false }) before = 0;
        var same = _state.Last is { } last && last.Style == paragraph.Style;
        // 同じスタイルの段落の間を空けない指定は、それを付けた段落の側の空きだけを消す
        var after = same && _state.Last!.Format.ContextualSpacing == true ? 0 : _state.After;
        return after + (same && format.ContextualSpacing == true ? 0 : Math.Max(0, before - _state.Covered));
    }

    private double SpaceAfter(ParagraphBlock paragraph)
    {
        var format = paragraph.Format;
        return format.AfterAuto == true ? AutoSpacing : format.AfterLines is { } lines and not 0 ? lines * LineUnit : format.After ?? 0;
    }

    // 「1 行」の空き。グリッドが無ければ 12 ポイント
    private double LineUnit => LinePitch > 0 ? LinePitch : Units.Point(12);

    /// <summary>置き終えた高さ（最後の段落の後ろの空きを含む）。</summary>
    public double EndOfContent => _state.Y + _state.After;

    // ---- 行の横の範囲 ----

    // これより狭いすき間には、文字を流さない
    private const double MinimumGap = 18;

    /// <summary>上端 y・高さ height の行に使える範囲（左から順に）。図にふさがれていれば空で、blocked に次に試す位置を返す。</summary>
    private List<(double Left, double Right)> Openings(double left, double right, double y, double height, out double blocked)
    {
        blocked = double.PositiveInfinity;
        var result = new List<(double Left, double Right)> { (left, right) };
        foreach (var exclusion in Exclusions)
        {
            var bounds = exclusion.Bounds;
            if (bounds.Bottom <= y + 0.05 || bounds.Top >= y + height - 0.05 || bounds.Right <= left + 0.05 || bounds.Left >= right - 0.05) continue;
            blocked = Math.Min(blocked, bounds.Bottom);
            for (var i = result.Count - 1; i >= 0; i--)
            {
                var (from, to) = result[i];
                if (bounds.Right <= from || bounds.Left >= to) continue;
                result.RemoveAt(i);
                if (exclusion.Full) continue;
                var (before, after) = ((from, Math.Min(to, bounds.Left)), (Math.Max(from, bounds.Right), to));
                bool useBefore = exclusion.Side != "right", useAfter = exclusion.Side != "left";
                if (exclusion.Side == "largest") (useBefore, useAfter) = (bounds.Left - from >= to - bounds.Right, bounds.Left - from < to - bounds.Right);
                if (useAfter && after.to - after.Item1 >= MinimumGap) result.Insert(i, after);
                if (useBefore && before.Item2 - before.from >= MinimumGap) result.Insert(i, before);
            }
        }
        return result;
    }

    // ---- 段落の組み方 ----

    private (IReadOnlyList<Inline> Inlines, Glyph[] Glyphs) Shape(ParagraphBlock paragraph)
    {
        IReadOnlyList<Inline> inlines = paragraph.Inlines;
        if (paragraph.HasFields) inlines = [.. inlines.Select(i => i is TextInline { Tag: FieldTag tag } text ? text with { Text = Fields.Text(tag) ?? text.Text } : i)];
        else if (paragraph.Glyphs is { } known) return (inlines, known);
        var format = paragraph.Format;
        var glyphs = TextShaper.Shape(inlines, new ShapingOptions
        {
            Kinsoku = format.Kinsoku == false ? Kinsoku.None : document.Kinsoku, HangingPunctuation = format.OverflowPunctuation != false && IsJustified(paragraph),
            AutoSpace = format.AutoSpaceLatin != false || format.AutoSpaceDigit != false, NoLetterSpace = format.AutoSpaceLatin == false, NoDigitSpace = format.AutoSpaceDigit == false,
            Vertical = IsVertical, EastAsianExtra = format.SnapToGrid == false ? 0 : CharacterSpace,
        });
        return (inlines, paragraph.Glyphs = glyphs);
    }

    private static bool IsJustified(ParagraphBlock paragraph) => paragraph.Format.Alignment is "both" or "distribute" or "lowKashida" or "mediumKashida" or "highKashida" or "thaiDistribute";

    private TabStops Tabs(ParagraphBlock paragraph)
    {
        var stops = paragraph.Format.Tabs?.Values.OfType<TabStop>().ToList() ?? [];
        // ぶら下げの字下げの位置は、タブの位置にもなる（番号の後のタブがここで止まる）
        if (paragraph.FirstLine < 0) stops.Add(new TabStop(paragraph.Left));
        foreach (var alignment in paragraph.PositionTabs ?? [])
            stops.Add(new TabStop(alignment switch { TabAlignment.Center => Width / 2, TabAlignment.Right => Width, _ => 0 }, alignment));
        return new TabStops(stops, document.DefaultTab);
    }
}
