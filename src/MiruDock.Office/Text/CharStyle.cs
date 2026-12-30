using System.Windows;
using System.Windows.Media;

namespace MiruDock.Office.Text;

internal enum UnderlineKind { None, Single, Double, Thick, Dotted, Dash, DotDash, Wave }

internal enum StrikeKind { None, Single, Double }

internal enum CapsKind { None, All, Small }

/// <summary>文字の影。</summary>
internal sealed record TextShadow(Color Color, Vector Offset, double Blur);

/// <summary>下に映る姿（反射）。位置は、映るものの高さに対する割合。</summary>
internal sealed record ReflectionStyle(double StartAlpha, double EndAlpha, double StartPosition, double EndPosition, double Distance);

/// <summary>文字の書式（継承を決め終えた後のもの）。大きさは DIP。Brush は Freeze 済みにする。</summary>
internal sealed record CharStyle
{
    public string Latin { get; init; } = "Calibri";
    public string EastAsian { get; init; } = "Yu Gothic";

    /// <summary>記号の書体（DrawingML の sym）。指定があるときだけ、U+F0xx の文字に使う。</summary>
    public string? Symbol { get; init; }

    public double Size { get; init; } = Units.Point(11);
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public UnderlineKind Underline { get; init; }

    /// <summary>下線の色。null なら文字と同じ。</summary>
    public Brush? UnderlineBrush { get; init; }

    public StrikeKind Strike { get; init; }

    /// <summary>文字の色。null なら描かない（隠れた文字ではなく「塗りなし」）。</summary>
    public Brush? Fill { get; init; } = Brushes.Black;

    /// <summary>文字の輪郭（ワードアートなど）。</summary>
    public Pen? Outline { get; init; }

    public TextShadow? Shadow { get; init; }

    public ReflectionStyle? Reflection { get; init; }

    public Brush? Highlight { get; init; }
    public CapsKind Caps { get; init; }

    /// <summary>1 文字ごとに足す間隔。</summary>
    public double Spacing { get; init; }

    /// <summary>横の倍率（Word の w:w）。</summary>
    public double HorizontalScale { get; init; } = 1;

    /// <summary>上付き・下付き: 字形の大きさの倍率と、基準線からの上がり（Size に対する割合。負で下がる）。</summary>
    public double ScriptScale { get; init; } = 1;

    public double Rise { get; init; }

    /// <summary>どちらの書体とも取れる文字（“ ” … ① など）を日本語の書体で出す。</summary>
    public bool PreferEastAsian { get; init; }

    /// <summary>字の詰めをする（Word の w:kern）。続く約物の間を詰める。</summary>
    public bool PairKerning { get; init; }

    /// <summary>日本語と英数字の間を空けない（番号・脚注の印など）。</summary>
    public bool NoAutoSpace { get; init; }

    /// <summary>行頭・行末の禁則を使わない。</summary>
    public bool IgnoresKinsoku { get; init; }

    /// <summary>「\」を円記号で出す（日本語の PowerPoint の文字）。</summary>
    public bool YenForBackslash { get; init; }

    public double GlyphSize => Size * ScriptScale;
}
