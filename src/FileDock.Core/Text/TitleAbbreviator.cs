namespace FileDock.Core.Text;

public static class TitleAbbreviator
{
    /// <summary>表示幅の単位数。全角（East Asian Wide/Fullwidth）= 2、それ以外 = 1。サロゲートペアは 1 文字として扱う。</summary>
    public static int MeasureUnits(string text) => throw new NotImplementedException();

    /// <summary>
    /// maxUnits を超えるなら中央を "…"（1 単位）で省略。前を約 6 割、後ろを約 4 割残す（拡張子・連番が末尾に来やすいため後ろも残す）。
    /// 文字・サロゲートペアの途中で切らない。maxUnits &lt; 4 は 4 として扱う。
    /// </summary>
    public static string Abbreviate(string text, int maxUnits) => throw new NotImplementedException();
}
