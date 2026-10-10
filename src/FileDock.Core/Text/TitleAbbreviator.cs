using System.Globalization;
using System.Buffers;
using System.Text;

namespace FileDock.Core.Text;

public static class TitleAbbreviator
{
    private const string Ellipsis = "…";

    /// <summary>これ以下の maxUnits では中央でなく末尾を省略する（短い幅の中央省略は読めないため）。</summary>
    public const int HeadOnlyMaxUnits = 10;

    /// <summary>表示幅の単位数。全角（East Asian Wide/Fullwidth）= 2、それ以外 = 1。サロゲートペアは 1 文字として扱う。</summary>
    public static int MeasureUnits(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var total = 0;
        foreach (var element in TextElements(text)) total += ElementUnits(element);
        return total;
    }

    /// <summary>
    /// maxUnits を超えるなら "…"（1 単位）で省略する。maxUnits が <see cref="HeadOnlyMaxUnits"/> 以下なら先頭だけを残して末尾を省略し、
    /// それより大きければ中央を省略して前を約 6 割、後ろを約 4 割残す（拡張子・連番が末尾に来やすいため後ろも残す）。
    /// 文字・サロゲートペアの途中で切らない。maxUnits &lt; 4 は 4 として扱う。
    /// </summary>
    /// <remarks>書記素クラスタ（絵文字の ZWJ 連結・結合文字を含む）単位で切る。</remarks>
    public static string Abbreviate(string text, int maxUnits)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (maxUnits < 4) maxUnits = 4;

        var elements = TextElements(text).ToList();
        var widths = elements.Select(ElementUnits).ToList();
        if (widths.Sum() <= maxUnits) return text;

        var budget = maxUnits - 1;
        var headBudget = maxUnits <= HeadOnlyMaxUnits ? budget : (int)Math.Round(budget * 0.6, MidpointRounding.AwayFromZero);

        var head = new StringBuilder();
        var used = 0;
        var headCount = 0;
        while (headCount < elements.Count && used + widths[headCount] <= headBudget)
        {
            head.Append(elements[headCount]);
            used += widths[headCount];
            headCount++;
        }

        // 前で使い切れなかった分（全角が入らなかった等）は後ろへ回す。先頭だけを残すときは回さない
        var tailBudget = maxUnits <= HeadOnlyMaxUnits ? 0 : budget - used;
        var tailStart = elements.Count;
        var tailUsed = 0;
        while (tailStart - 1 >= headCount && tailUsed + widths[tailStart - 1] <= tailBudget)
        {
            tailStart--;
            tailUsed += widths[tailStart];
        }

        var sb = new StringBuilder(head.ToString()).Append(Ellipsis);
        for (var i = tailStart; i < elements.Count; i++) sb.Append(elements[i]);
        return sb.ToString();
    }

    private static IEnumerable<string> TextElements(string text)
    {
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext()) yield return e.GetTextElement();
    }

    private static int ElementUnits(string element)
    {
        if (element.Length == 0) return 0;
        if (Rune.DecodeFromUtf16(element, out var rune, out _) != OperationStatus.Done) return 1;
        return IsWide(rune.Value) ? 2 : 1;
    }

    // East Asian Width が W / F の主な範囲（UAX #11 の要約）
    private static bool IsWide(int cp) =>
        cp is >= 0x1100 and <= 0x115F
        or >= 0x231A and <= 0x231B
        or >= 0x2329 and <= 0x232A
        or >= 0x23E9 and <= 0x23EC
        or 0x23F0 or 0x23F3
        or >= 0x25FD and <= 0x25FE
        or >= 0x2614 and <= 0x2615
        or >= 0x2648 and <= 0x2653
        or 0x267F or 0x2693 or 0x26A1
        or >= 0x26AA and <= 0x26AB
        or >= 0x26BD and <= 0x26BE
        or >= 0x26C4 and <= 0x26C5
        or 0x26CE or 0x26D4 or 0x26EA
        or >= 0x26F2 and <= 0x26F3
        or 0x26F5 or 0x26FA or 0x26FD or 0x2705
        or >= 0x270A and <= 0x270B
        or 0x2728 or 0x274C or 0x274E
        or >= 0x2753 and <= 0x2755
        or 0x2757
        or >= 0x2795 and <= 0x2797
        or 0x27B0 or 0x27BF
        or >= 0x2B1B and <= 0x2B1C
        or 0x2B50 or 0x2B55
        or >= 0x2E80 and <= 0x303E
        or >= 0x3041 and <= 0x33FF
        or >= 0x3400 and <= 0x4DBF
        or >= 0x4E00 and <= 0x9FFF
        or >= 0xA000 and <= 0xA4CF
        or >= 0xA960 and <= 0xA97F
        or >= 0xAC00 and <= 0xD7A3
        or >= 0xF900 and <= 0xFAFF
        or >= 0xFE10 and <= 0xFE19
        or >= 0xFE30 and <= 0xFE6F
        or >= 0xFF00 and <= 0xFF60
        or >= 0xFFE0 and <= 0xFFE6
        or >= 0x16FE0 and <= 0x18AFF
        or >= 0x1B000 and <= 0x1B2FF
        or >= 0x1F004 and <= 0x1F0CF
        or >= 0x1F18E and <= 0x1F19A
        or >= 0x1F200 and <= 0x1F251
        or >= 0x1F300 and <= 0x1F64F
        or >= 0x1F680 and <= 0x1F6FF
        or >= 0x1F7E0 and <= 0x1F7EB
        or >= 0x1F90C and <= 0x1F9FF
        or >= 0x1FA70 and <= 0x1FAFF
        or >= 0x20000 and <= 0x3FFFD;
}
