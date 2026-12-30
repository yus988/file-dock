using System.Text;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings.Texts;

namespace MiruDock.Office.Words.Formats;

/// <summary>番号の 1 段の決まり（w:lvl）。</summary>
internal sealed record NumberLevel(int Start, string Format, string Text, string Suffix, string Alignment, bool IsLegal, int? Restart, XElement? Picture, ParagraphFormat Paragraph, RunFormat Run, string? Style);

/// <summary>段落の番号・箇条書き（numbering.xml）。番号は、文書の頭から順に数える。</summary>
internal sealed class Numbering
{
    private sealed record Definition(string Abstract, NumberLevel[] Levels, bool[] Restarts);

    private readonly StyleSheet _styles;
    private readonly Dictionary<int, XElement> _numbers = [];
    private readonly Dictionary<string, XElement> _abstracts = [];
    private readonly Dictionary<string, XElement> _pictures = [];
    private readonly Dictionary<int, Definition?> _definitions = [];

    // 数えている値。同じ abstractNum を使う番号は、続きの番号になる
    private readonly Dictionary<string, int?[]> _counters = [];
    private readonly HashSet<(int, int)> _restarted = [];

    public Numbering(XElement? root, StyleSheet styles)
    {
        _styles = styles;
        foreach (var item in root?.Elements() ?? [])
        {
            switch (item.Name.LocalName)
            {
                case "num" when item.Int("numId") is { } id: _numbers.TryAdd(id, item); break;
                case "abstractNum" when item.W("abstractNumId") is { } id: _abstracts.TryAdd(id, item); break;
                case "numPicBullet" when item.W("numPicBulletId") is { } id: _pictures.TryAdd(id, item); break;
            }
        }
    }

    public NumberLevel? Level(int number, int level) => Find(number)?.Levels[Math.Clamp(level, 0, 8)];

    /// <summary>段落スタイルに結び付いた段（スタイルの numPr には、段が書かれていないことがある）。</summary>
    public int? LevelOfStyle(int number, string? style)
    {
        if (style is null || Find(number) is not { } definition) return null;
        var index = Array.FindIndex(definition.Levels, l => l.Style == style);
        return index < 0 ? null : index;
    }

    private Definition? Find(int number)
    {
        if (_definitions.TryGetValue(number, out var cached)) return cached;
        _definitions[number] = null; // スタイルを経由して戻ってきたときの輪を断つ
        if (!_numbers.TryGetValue(number, out var num) || num.Val("abstractNumId") is not { } id || !_abstracts.TryGetValue(id, out var source)) return null;
        // 番号のスタイル経由: 実際の定義は、そのスタイルを持つ別の abstractNum にある
        if (source.Val("numStyleLink") is { } link && _abstracts.FirstOrDefault(a => a.Value.Val("styleLink") == link) is { Value: not null } linked) (id, source) = (linked.Key, linked.Value);
        var levels = new NumberLevel[9];
        var restarts = new bool[9];
        for (var i = 0; i < 9; i++) levels[i] = new NumberLevel(1, "none", "", "nothing", "left", false, null, null, ParagraphFormat.Empty, RunFormat.Empty, null);
        foreach (var level in source.Children("lvl"))
            if (level.Int("ilvl") is >= 0 and < 9 and var i) levels[i] = Read(level);
        foreach (var change in num.Children("lvlOverride"))
        {
            if (change.Int("ilvl") is not (>= 0 and < 9 and var i)) continue;
            if (change.Child("lvl") is { } level) levels[i] = Read(level);
            if (change.Child("startOverride").Int("val") is not { } start) continue;
            levels[i] = levels[i] with { Start = start };
            restarts[i] = true;
        }
        return _definitions[number] = new Definition(id, levels, restarts);
    }

    private NumberLevel Read(XElement e)
    {
        var picture = e.Val("lvlPicBulletId") is { } id && _pictures.TryGetValue(id, out var found) ? found : null;
        return new NumberLevel(e.Child("start").Int("val") ?? 0, e.Val("numFmt") ?? "decimal", e.Val("lvlText") ?? "", e.Val("suff") ?? "tab", e.Val("lvlJc") ?? "left", e.Flag("isLgl") == true,
            e.Child("lvlRestart").Int("val"), picture, _styles.ReadParagraph(e.Child("pPr")), _styles.ReadRun(e.Child("rPr")), e.Val("pStyle"));
    }

    /// <summary>この段落の番号を 1 つ進めて、文字にする。定義が無ければ null。</summary>
    public string? Next(int number, int level)
    {
        if (Find(number) is not { } definition) return null;
        level = Math.Clamp(level, 0, 8);
        if (!_counters.TryGetValue(definition.Abstract, out var counters)) _counters[definition.Abstract] = counters = new int?[9];
        // startOverride は、その番号を初めて使うときだけ
        for (var i = 0; i <= level; i++)
            if (definition.Restarts[i] && _restarted.Add((number, i))) counters[i] = null;
        counters[level] = counters[level] is { } value ? value + 1 : definition.Levels[level].Start;
        for (var i = level + 1; i < 9; i++)
        {
            var restart = definition.Levels[i].Restart;
            if (restart is null || restart > 0 && level < restart) counters[i] = null;
        }
        return Text(definition, counters, level);
    }

    private static string Text(Definition definition, int?[] counters, int level)
    {
        var own = definition.Levels[level];
        var result = new StringBuilder();
        for (var i = 0; i < own.Text.Length; i++)
        {
            if (own.Text[i] != '%' || i + 1 >= own.Text.Length || own.Text[i + 1] is < '1' or > '9')
            {
                result.Append(own.Text[i]);
                continue;
            }
            var index = own.Text[++i] - '1';
            // 記号の段の %1 は、何も出ない
            if (own.Format == "bullet") continue;
            var format = definition.Levels[index].Format;
            // まだ出ていない上の段は、始まりの番号とみなす
            result.Append(NumberFormats.Format(own.IsLegal ? "decimal" : format, counters[index] ?? definition.Levels[index].Start));
        }
        return result.ToString();
    }
}

/// <summary>番号の書き方（ST_NumberFormat）。</summary>
internal static class NumberFormats
{
    private const string Aiueo = "アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワヲン";
    private const string Iroha = "イロハニホヘトチリヌルヲワカヨタレソツネナラムウヰノオクヤマケフコエテアサキユメミシヱヒモセスン";
    private const string HalfAiueo = "ｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜｦﾝ";
    private const string HalfIroha = "ｲﾛﾊﾆﾎﾍﾄﾁﾘﾇﾙｦﾜｶﾖﾀﾚｿﾂﾈﾅﾗﾑｳｲﾉｵｸﾔﾏｹﾌｺｴﾃｱｻｷﾕﾒﾐｼｴﾋﾓｾｽﾝ";
    private const string Stems = "甲乙丙丁戊己庚辛壬癸";
    private const string Branches = "子丑寅卯辰巳午未申酉戌亥";
    private static readonly string[] Ordinals = ["", "First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "Eighth", "Ninth", "Tenth", "Eleventh", "Twelfth"];
    private static readonly string[] Cardinals = ["Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve"];

    public static string Format(string? format, int n) => format switch
    {
        "none" => "",
        "upperRoman" => AutoNumber.Roman(n),
        "lowerRoman" => AutoNumber.Roman(n).ToLowerInvariant(),
        "upperLetter" => AutoNumber.Letters(n),
        "lowerLetter" => AutoNumber.Letters(n).ToLowerInvariant(),
        "ordinal" => n + Suffix(n),
        "ordinalText" => n >= 0 && n < Ordinals.Length ? Ordinals[n] : n + Suffix(n),
        "cardinalText" => n >= 0 && n < Cardinals.Length ? Cardinals[n] : n.ToString(),
        "decimalZero" => n is >= 0 and < 10 ? "0" + n : n.ToString(),
        "aiueoFullWidth" => Cycle(Aiueo, n),
        "aiueo" => Cycle(HalfAiueo, n),
        "irohaFullWidth" => Cycle(Iroha, n),
        "iroha" => Cycle(HalfIroha, n),
        "decimalFullWidth" or "decimalFullWidth2" => AutoNumber.FullWidth(n.ToString()),
        "decimalEnclosedCircle" or "decimalEnclosedCircleChinese" => AutoNumber.Circled(n),
        "decimalEnclosedParen" => n is >= 1 and <= 20 ? ((char)('⑴' + n - 1)).ToString() : $"({n})",
        "decimalEnclosedFullstop" => n is >= 1 and <= 20 ? ((char)('⒈' + n - 1)).ToString() : n + ".",
        "ideographEnclosedCircle" => n is >= 1 and <= 10 ? ((char)('㊀' + n - 1)).ToString() : AutoNumber.Japanese(n),
        "japaneseCounting" or "japaneseDigitalTenThousand" or "chineseCounting" or "chineseCountingThousand" or "taiwaneseCounting" or "taiwaneseCountingThousand" or "koreanCounting" => AutoNumber.Japanese(n),
        "ideographDigital" or "taiwaneseDigital" or "koreanDigital2" => AutoNumber.JapaneseDigital(n),
        "japaneseLegal" => Legal(n),
        "ideographTraditional" => Cycle(Stems, n),
        "ideographZodiac" => Cycle(Branches, n),
        "chicago" => n < 1 ? n.ToString() : new string("*†‡§"[(n - 1) % 4], (n - 1) / 4 % 50 + 1),
        "ganada" => Cycle("가나다라마바사아자차카타파하", n),
        "chosung" => Cycle("ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ", n),
        "numberInDash" => $"- {n} -",
        "bullet" => "•",
        _ => n.ToString(),
    };

    private static string Cycle(string letters, int n) => n < 1 ? n.ToString() : letters[(n - 1) % letters.Length].ToString();

    private static string Suffix(int n) => (n % 100) is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    /// <summary>大字（壱・弐・参・拾）。</summary>
    private static string Legal(int n) => string.Concat(AutoNumber.Japanese(n).Select(c => c switch
    {
        '一' => '壱', '二' => '弐', '三' => '参', '四' => '四', '五' => '伍', '十' => '拾', '百' => '百', '千' => '阡', _ => c,
    }));
}
