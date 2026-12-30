namespace MiruDock.Office.Text;

internal enum Script { Latin, EastAsian, Ambiguous, Complex }

/// <summary>文字の種類（どの書体で出すか・どこで折り返せるか）。</summary>
internal static class Scripts
{
    public static Script Of(int c) => c switch
    {
        < 0xA1 => Script.Latin,
        < 0x250 => c is 0xA7 or 0xA8 or 0xB0 or 0xB1 or 0xB4 or 0xB6 or 0xD7 or 0xF7 ? Script.Ambiguous : Script.Latin,
        < 0x370 => Script.Latin,
        < 0x530 => Script.Ambiguous, // ギリシャ文字・キリル文字
        < 0x590 => Script.Latin,
        < 0x1100 => Script.Complex, // ヘブライ・アラビア・インド・タイなど
        < 0x1200 => Script.EastAsian,
        < 0x1780 => Script.Latin,
        < 0x18B0 => Script.Complex, // クメール・モンゴル
        < 0x2010 => Script.Latin,
        < 0x2E80 => Script.Ambiguous, // 記号・矢印・囲み文字
        < 0xA4D0 => Script.EastAsian,
        < 0xA960 => Script.Latin,
        < 0xA980 => Script.EastAsian,
        < 0xAC00 => Script.Latin,
        < 0xD7FC => Script.EastAsian,
        < 0xF900 => Script.Latin, // 外字の領域（記号の書体）
        < 0xFB00 => Script.EastAsian,
        < 0xFB1D => Script.Latin,
        < 0xFE00 => Script.Complex,
        < 0xFE70 => Script.EastAsian,
        < 0xFF00 => Script.Complex,
        < 0xFFF0 => Script.EastAsian,
        < 0x1F000 => Script.Latin,
        < 0x20000 => Script.Ambiguous, // 絵文字
        < 0x40000 => Script.EastAsian,
        _ => Script.Latin,
    };

    /// <summary>1 文字ごとに折り返せる文字（漢字・かな・全角の記号）。ハングルは語の単位なので含めない。</summary>
    public static bool BreaksAnywhere(int c) => c is >= 0x2E80 and < 0xA4D0 or >= 0xF900 and < 0xFB00 or >= 0xFE30 and < 0xFE70 or >= 0xFF00 and < 0xFFF0 or >= 0x20000 and < 0x40000
        or >= 0x2460 and < 0x2600 or >= 0x1F300 and < 0x1FB00;

    /// <summary>幅の無い制御の文字（描かない）。</summary>
    public static bool IsIgnorable(int c) => c is < 0x20 or 0x7F or 0xAD or >= 0x200C and <= 0x200F or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x206F or >= 0xFE00 and <= 0xFE0F or 0xFEFF or >= 0xE0100 and <= 0xE01EF;

    /// <summary>縦書きのとき、寝かせずに立てたまま置く文字。</summary>
    public static bool IsUpright(int c) => BreaksAnywhere(c) && !RotatesInVertical(c) || c is >= 0xAC00 and < 0xD7FC;

    private static bool RotatesInVertical(int c) => c is 'ー' or '〜' or '～' or '（' or '）' or '「' or '」' or '『' or '』' or '【' or '】' or '〔' or '〕' or '〈' or '〉' or '《' or '》'
        or '［' or '］' or '｛' or '｝' or '＜' or '＞' or '＝' or '－' or '：' or '；' or '｜' or '＿' or '〖' or '〗' or '〘' or '〙';
}
