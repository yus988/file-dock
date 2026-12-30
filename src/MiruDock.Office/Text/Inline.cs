using System.Windows;
using System.Windows.Media;

namespace MiruDock.Office.Text;

/// <summary>段落の中身。Tag は呼ぶ側が自由に使う（どの脚注か、など）。</summary>
internal abstract record Inline(CharStyle Style)
{
    public object? Tag { get; init; }
}

internal sealed record TextInline(string Text, CharStyle Style) : Inline(Style);

internal sealed record TabInline(CharStyle Style) : Inline(Style);

/// <summary>行を終える印。Kind は呼ぶ側が決めた種類（0 = ふつうの改行。改ページ・段の区切りなど）。</summary>
internal sealed record BreakInline(CharStyle Style, int Kind = 0) : Inline(Style);

/// <summary>文字と一緒に流れる絵・数式など。</summary>
internal sealed record ObjectInline(IInlineObject Object, CharStyle Style) : Inline(Style);

/// <summary>幅 0 で場所だけを知らせる印（浮いている図の基準・しおりなど）。行の折り返しには関わらない。</summary>
internal sealed record AnchorInline(CharStyle Style) : Inline(Style);

internal interface IInlineObject
{
    double Width { get; }

    /// <summary>基準線から上・下の大きさ。</summary>
    double Ascent { get; }

    double Descent { get; }

    /// <summary>origin は基準線の左端。</summary>
    void Draw(DrawingContext dc, Point origin);
}

internal enum GlyphKind : byte { Text, Space, Tab, Break, Object, Anchor }

/// <summary>組んだ文字 1 つ（または、書体の機能が要る文字のひとかたまり・タブ・絵）。</summary>
internal struct Glyph
{
    public GlyphKind Kind;

    /// <summary>漢字・かななど、1 文字ごとに折り返せる文字。</summary>
    public bool IsEastAsian;

    /// <summary>縦書きのとき、寝かせずに立てて描く。</summary>
    public bool IsUpright;

    /// <summary>この文字の後ろで折り返せる。</summary>
    public bool CanBreakAfter;

    /// <summary>行末の余白にはみ出してよい（、。など）。</summary>
    public bool CanHang;

    public ushort Index;

    /// <summary>元の文字の番号。</summary>
    public int CodePoint;

    /// <summary>段落の何番目の中身か、その中の何文字目か。</summary>
    public int Inline;

    public int Offset;

    /// <summary>送り幅（字間を含む）。タブは行を組むときに決まる。</summary>
    public double Advance;

    /// <summary>Advance のうち、日本語と英数字の間の空き（行の幅を合わせるとき、先に広げる）。</summary>
    public double AutoSpace;

    /// <summary>字形の大きさ（小型英大文字・上付きを反映した後）。</summary>
    public double Size;

    public FontFace? Face;
    public CharStyle Style;

    /// <summary>アラビア文字・インドの文字など、並べ替えや合字が要るひとかたまり。</summary>
    public FormattedText? Shaped;
}
