namespace MiruDock.Office.Text;

/// <summary>行の頭・行の終わりに置かない文字。</summary>
internal sealed class Kinsoku(string noStart, string noEnd)
{
    private readonly HashSet<char> _noStart = [.. noStart];
    private readonly HashSet<char> _noEnd = [.. noEnd];

    private const string NoEnd = "$(£¥‘“〈《「『【〔＄（［｛｢￡￥[{";

    /// <summary>Word の「標準」。</summary>
    public static Kinsoku Normal { get; } = new("!%),.:;?]}¢°’”‰′″℃、。々〉》」』】〕゛゜ゝゞ・ヽヾ！％），．：；？］｝｡｣､･ﾞﾟ￠", NoEnd);

    /// <summary>「高レベル」（小さいかな・長音も行の頭に置かない）。</summary>
    public static Kinsoku Strict { get; } = new(
        "!%),.:;?]}¢°’”‰′″℃、。々〉》」』】〕゛゜ゝゞ・ヽヾ！％），．：；？］｝｡｣､･ﾞﾟ￠ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶーｧｨｩｪｫｬｭｮｯｰ", NoEnd);

    public static Kinsoku None { get; } = new("", "");

    public bool CannotStart(int codePoint) => codePoint < 0x10000 && _noStart.Contains((char)codePoint);

    public bool CannotEnd(int codePoint) => codePoint < 0x10000 && _noEnd.Contains((char)codePoint);

    /// <summary>行末の余白にはみ出してよい句読点。</summary>
    public static bool CanHang(int codePoint) => codePoint is '、' or '。' or '，' or '．' or '､' or '｡';
}
