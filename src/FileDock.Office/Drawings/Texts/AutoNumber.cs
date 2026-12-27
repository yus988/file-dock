using System.Text;

namespace FileDock.Office.Drawings.Texts;

/// <summary>段落の番号の書き方（DrawingML の buAutoNum と Word の numFmt で使う）。</summary>
internal static class AutoNumber
{
    private static readonly string[] JapaneseDigits = ["〇", "一", "二", "三", "四", "五", "六", "七", "八", "九"];

    /// <summary>buAutoNum の type。</summary>
    public static string Format(string? type, int number)
    {
        type ??= "arabicPeriod";
        var (body, suffix) = type switch
        {
            _ when type.EndsWith("ParenBoth", StringComparison.Ordinal) => (type[..^9], "()"),
            _ when type.EndsWith("ParenR", StringComparison.Ordinal) => (type[..^6], ")"),
            _ when type.EndsWith("Period", StringComparison.Ordinal) => (type[..^6], "."),
            _ when type.EndsWith("Plain", StringComparison.Ordinal) => (type[..^5], ""),
            _ when type.EndsWith("Minus", StringComparison.Ordinal) => (type[..^5], "-"),
            _ => (type, "."),
        };
        var text = body switch
        {
            "alphaLc" => Letters(number).ToLowerInvariant(),
            "alphaUc" => Letters(number),
            "romanLc" => Roman(number).ToLowerInvariant(),
            "romanUc" => Roman(number),
            "circleNumDb" or "circleNumWd" or "circleNumWdWhite" or "circleNumWdBlack" => Circled(number),
            "arabicDb" => FullWidth(number.ToString()),
            _ when body.StartsWith("ea", StringComparison.Ordinal) => Japanese(number),
            _ => number.ToString(),
        };
        return suffix == "()" ? $"({text})" : text + suffix;
    }

    /// <summary>A, B, …, Z, AA, BB, …</summary>
    public static string Letters(int number) => number < 1 ? "" : new string((char)('A' + (number - 1) % 26), Math.Min(20, (number - 1) / 26 + 1));

    public static string Roman(int number)
    {
        if (number is < 1 or > 3999) return number.ToString();
        var result = new StringBuilder();
        foreach (var (value, text) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
            for (; number >= value; number -= value) result.Append(text);
        return result.ToString();
    }

    public static string Circled(int number) => number switch
    {
        0 => "⓪",
        >= 1 and <= 20 => ((char)('①' + number - 1)).ToString(),
        >= 21 and <= 35 => ((char)('㉑' + number - 21)).ToString(),
        >= 36 and <= 50 => ((char)('㊱' + number - 36)).ToString(),
        _ => number.ToString(),
    };

    public static string FullWidth(string digits) => string.Concat(digits.Select(c => c is >= '0' and <= '9' ? (char)(c - '0' + '０') : c));

    /// <summary>漢数字（十・百・千を使う）。</summary>
    public static string Japanese(int number)
    {
        if (number is < 1 or > 9999) return number == 0 ? "〇" : number.ToString();
        var result = new StringBuilder();
        foreach (var (value, text) in new[] { (1000, "千"), (100, "百"), (10, "十") })
        {
            var digit = number / value;
            number %= value;
            if (digit > 0) result.Append(digit == 1 ? "" : JapaneseDigits[digit]).Append(text);
        }
        if (number > 0) result.Append(JapaneseDigits[number]);
        return result.ToString();
    }

    /// <summary>漢数字（〇一二を並べるだけ）。</summary>
    public static string JapaneseDigital(int number) => string.Concat(number.ToString().Select(c => char.IsAsciiDigit(c) ? JapaneseDigits[c - '0'] : c.ToString()));
}
