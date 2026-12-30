using System.Globalization;
using System.Text;

namespace MiruDock.Documents.Sheets;

/// <summary>
/// 表示形式を当てた結果。Color は形式の中の色の指定（[赤] など）。
/// FillIndex が 0 以上なら、Text のその位置に FillChar を並べて幅いっぱいに広げる（会計の形式の「¥」と数字の間など）。
/// </summary>
public readonly record struct FormattedCell(string Text, SheetColor? Color = null, int FillIndex = -1, char FillChar = ' ')
{
    public static FormattedCell Empty { get; } = new(string.Empty);
}

/// <summary>Excel の表示形式（「#,##0;[赤]-#,##0」「yyyy/m/d」など）。日本語版の Excel の出し方に合わせる。</summary>
public sealed partial class NumberFormat
{
    private const int MaxCodeLength = 1024;
    private const int MaxDecimals = 28;

    public static NumberFormat General { get; } = new("General", [new Section()]);

    private readonly Section[] _sections;
    private readonly Section? _text;

    private NumberFormat(string code, Section[] sections)
    {
        Code = code;
        // 文字列用の区分: 4 つ目か、@ を含む最後の区分
        if (sections.Length >= 4) _text = sections[3];
        else if (sections[^1].HasText) _text = sections[^1];
        _sections = _text is null || sections.Length == 1 ? sections : sections[..Math.Min(3, sections.Length - 1)];
        IsGeneral = sections.Length == 1 && sections[0].Tokens.Count == 0;
        IsDate = _sections.Any(s => s.IsDate);
        HasCalendar = _sections.Any(s => s.HasCalendar);
    }

    public string Code { get; }

    /// <summary>標準（幅に合わせて桁を減らしてよい）。</summary>
    public bool IsGeneral { get; }

    /// <summary>日付・時刻・経過時間。</summary>
    public bool IsDate { get; }

    /// <summary>年・月・日・曜日のどれかを出す（時刻だけ・経過時間ではない）。</summary>
    public bool HasCalendar { get; }

    /// <summary>表示形式の文字列を読む。読めない書き方は、分かる所だけを使う（例外は出さない）。</summary>
    public static NumberFormat Parse(string? code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > MaxCodeLength || code.Equals("General", StringComparison.OrdinalIgnoreCase)) return General;
        return new NumberFormat(code, new Parser(code).Parse());
    }

    /// <summary>番号だけで指された組み込みの形式（日本語版の Excel のもの）。</summary>
    public static NumberFormat BuiltIn(int id) => Parse(BuiltInCode(id));

    private static string? BuiltInCode(int id) => id switch
    {
        1 => "0",
        2 => "0.00",
        3 => "#,##0",
        4 => "#,##0.00",
        5 => "\"¥\"#,##0;\"¥\"-#,##0",
        6 => "\"¥\"#,##0;[Red]\"¥\"-#,##0",
        7 => "\"¥\"#,##0.00;\"¥\"-#,##0.00",
        8 => "\"¥\"#,##0.00;[Red]\"¥\"-#,##0.00",
        9 => "0%",
        10 => "0.00%",
        11 => "0.00E+00",
        12 => "# ?/?",
        13 => "# ??/??",
        14 => "yyyy/m/d",
        15 => "d-mmm-yy",
        16 => "d-mmm",
        17 => "mmm-yy",
        18 => "h:mm AM/PM",
        19 => "h:mm:ss AM/PM",
        20 => "h:mm",
        21 => "h:mm:ss",
        22 => "yyyy/m/d h:mm",
        27 or 36 or 50 or 57 => "[$-411]ge.m.d",
        28 or 29 or 51 or 54 or 58 => "[$-411]ggge\"年\"m\"月\"d\"日\"",
        30 => "m/d/yy",
        31 => "yyyy\"年\"m\"月\"d\"日\"",
        32 => "h\"時\"mm\"分\"",
        33 => "h\"時\"mm\"分\"ss\"秒\"",
        34 or 52 or 55 => "yyyy\"年\"m\"月\"",
        35 or 53 or 56 => "m\"月\"d\"日\"",
        37 => "#,##0;-#,##0",
        38 => "#,##0;[Red]-#,##0",
        39 => "#,##0.00;-#,##0.00",
        40 => "#,##0.00;[Red]-#,##0.00",
        41 => "_ * #,##0_ ;_ * -#,##0_ ;_ * \"-\"_ ;_ @_ ",
        42 => "_ \"¥\"* #,##0_ ;_ \"¥\"* -#,##0_ ;_ \"¥\"* \"-\"_ ;_ @_ ",
        43 => "_ * #,##0.00_ ;_ * -#,##0.00_ ;_ * \"-\"??_ ;_ @_ ",
        44 => "_ \"¥\"* #,##0.00_ ;_ \"¥\"* -#,##0.00_ ;_ \"¥\"* \"-\"??_ ;_ @_ ",
        45 => "mm:ss",
        46 => "[h]:mm:ss",
        47 => "mm:ss.0",
        48 => "##0.0E+0",
        49 => "@",
        _ => null,
    };

    /// <summary>文字列に当てる（多くの形式ではそのまま）。</summary>
    public FormattedCell FormatText(string text)
    {
        if (_text is null) return new FormattedCell(text);
        var output = new Output();
        foreach (var token in _text.Tokens)
        {
            if (token.Kind == TokenKind.TextAt) output.Text.Append(text);
            else output.Decoration(token);
        }
        return output.ToCell(_text.Color);
    }

    /// <summary>数値・日付に当てる。date1904 は 1904 年からの日数のブック。</summary>
    public FormattedCell Format(double value, bool date1904 = false)
    {
        if (!double.IsFinite(value)) return new FormattedCell("#NUM!");
        if (IsGeneral) return new FormattedCell(FormatGeneral(value) ?? string.Empty);
        if (Pick(value) is not { } picked) return new FormattedCell(string.Empty, null, 0, '#');
        var (section, dropSign) = picked;
        var output = new Output();
        if (section.IsDate)
        {
            // 負の日付・時刻は出せない（Excel は #### で埋める）。1904 年からのブックでは負の時刻を出せる
            if (value < 0 && !(date1904 && !section.HasCalendar)) return new FormattedCell(string.Empty, null, 0, '#');
            if (value < 0) output.Text.Append('-');
            if (!FormatDate(section, Math.Abs(value), date1904, output)) return new FormattedCell(string.Empty, null, 0, '#');
        }
        else
        {
            if (value < 0 && !dropSign) output.Text.Append('-');
            FormatNumber(section, Math.Abs(value), output);
        }
        return output.ToCell(section.Color);
    }

    /// <summary>値に当てる区分と、符号を省くか（負の数の区分は、符号を区分の中に自分で書く決まり）。</summary>
    private (Section Section, bool DropSign)? Pick(double value)
    {
        var n = _sections.Length;
        var custom = _sections.Any(s => s.Condition is not null);
        for (var i = 0; i < n; i++)
        {
            var section = _sections[i];
            bool met;
            if (section.Condition is { } condition) met = condition.Met(value);
            else if (i == 0) met = n == 1 || (n == 2 && !custom ? value >= 0 : value > 0);
            else if (i == 1 && n >= 3) met = value < 0;
            else met = true;
            if (met) return (section, i == 1 && (!custom || section.Condition is { OnlyNegative: true } || (section.Condition is null && n >= 3)) || (i == 0 && section.Condition is { OnlyNegative: true }));
        }
        return null;
    }

    // ---- 標準 ----

    /// <summary>
    /// 標準の形式。maxLength 文字（符号を除く）に収まるように小数を丸める。整数部が収まらなければ指数、それも収まらなければ null。
    /// Excel の標準は 11 文字までで、列が狭ければさらに減る。
    /// </summary>
    public static string? FormatGeneral(double value, int maxLength = 11)
    {
        if (value == 0) return "0";
        var sign = value < 0 ? "-" : "";
        var abs = Math.Abs(value);
        if (abs < 1e11 && abs >= 1e-9)
        {
            var integerDigits = abs < 1 ? 1 : (int)Math.Floor(Math.Log10(abs)) + 1;
            if (integerDigits <= maxLength)
            {
                var decimals = Math.Clamp(maxLength - integerDigits - 1, 0, 9);
                var text = TrimZeros(Fixed(abs, decimals));
                // 小さい数は、丸めで桁が落ちるなら指数にする（0.0000123456 → 1.23456E-05）
                if (abs >= 1e-4 || (text != "0" && double.Parse(text, CultureInfo.InvariantCulture) == abs)) return text == "0" ? "0" : sign + text;
            }
        }
        for (var decimals = 5; decimals >= 0; decimals--)
        {
            var text = abs.ToString("E" + decimals, CultureInfo.InvariantCulture);
            var e = text.IndexOf('E');
            var exponent = int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            text = TrimZeros(text[..e]) + (exponent < 0 ? "E-" : "E+") + Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture);
            if (text.Length <= maxLength) return sign + text;
        }
        // 幅が足りないだけの小さい数は 0 に丸める
        return abs < 0.5 ? "0" : null;
    }

    private static string TrimZeros(string text) => text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text;

    /// <summary>四捨五入して小数 decimals 桁の文字にする（Excel と同じく有効 15 桁の 10 進で丸める）。</summary>
    private static string Fixed(double value, int decimals)
    {
        if (value < 1e27) return Math.Round((decimal)value, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals, CultureInfo.InvariantCulture);
        return value.ToString("F" + decimals, CultureInfo.InvariantCulture);
    }

    // ---- 数値 ----

    private static void FormatNumber(Section section, double value, Output output)
    {
        var tokens = section.Tokens;
        if (section.Exponent >= 0)
        {
            FormatScientific(section, value, output);
            return;
        }
        for (var i = 0; i < section.Percents; i++) value *= 100;
        for (var i = 0; i < section.Scales; i++) value /= 1000;
        if (section.Slash >= 0)
        {
            FormatFraction(section, value, output);
            return;
        }
        if (section.IntegerDigits + section.DecimalDigits == 0)
        {
            foreach (var token in tokens)
            {
                if (token.Kind is TokenKind.General or TokenKind.TextAt) output.Text.Append(FormatGeneral(value));
                else output.Decoration(token);
            }
            return;
        }
        EmitDigits(section, 0, tokens.Count, value, output);
    }

    /// <summary>tokens[from..to) の桁の記号に value を流し込む。</summary>
    private static void EmitDigits(Section section, int from, int to, double value, Output output)
    {
        var tokens = section.Tokens;
        var text = Fixed(value, Math.Min(MaxDecimals, section.DecimalDigits));
        var point = text.IndexOf('.');
        var integer = point < 0 ? text : text[..point];
        var fraction = point < 0 ? "" : text[(point + 1)..];
        if (integer == "0") integer = "";
        var lastSignificant = fraction.AsSpan().LastIndexOfAnyExcept('0');

        var remaining = section.IntegerDigits; // これから出す整数部の記号の数
        var decimalIndex = 0;
        var afterPoint = false;
        var firstInteger = true;

        void EmitInteger(char digit, int fromRight)
        {
            output.Text.Append(digit);
            if (section.Thousands && fromRight > 0 && fromRight % 3 == 0) output.Text.Append(',');
        }

        for (var i = from; i < to; i++)
        {
            var token = tokens[i];
            switch (token.Kind)
            {
                case TokenKind.Digit when !afterPoint:
                    if (firstInteger)
                    {
                        // 記号より桁が多い分は、最初の記号の所にまとめて出す
                        for (var k = integer.Length; k > remaining; k--) EmitInteger(integer[^k], k - 1);
                        firstInteger = false;
                    }
                    if (remaining <= integer.Length) EmitInteger(integer[^remaining], remaining - 1);
                    else if (token.Char == '0') EmitInteger('0', remaining - 1);
                    else if (token.Char == '?') output.Text.Append(' ');
                    remaining--;
                    break;
                case TokenKind.Digit:
                    var digit = decimalIndex < fraction.Length ? fraction[decimalIndex] : '0';
                    if (decimalIndex <= lastSignificant || token.Char == '0' || decimalIndex < section.LastZeroDecimal) output.Text.Append(digit);
                    else if (token.Char == '?') output.Text.Append(' ');
                    decimalIndex++;
                    break;
                case TokenKind.Point:
                    // 整数部の記号が無い形式（.00）でも整数部は出す
                    if (!afterPoint && firstInteger && integer.Length > 0)
                    {
                        for (var k = integer.Length; k > 0; k--) EmitInteger(integer[^k], k - 1);
                        firstInteger = false;
                    }
                    if (!afterPoint) output.Text.Append('.');
                    afterPoint = true;
                    break;
                default:
                    output.Decoration(token);
                    break;
            }
        }
    }

    private static void FormatScientific(Section section, double value, Output output)
    {
        var width = Math.Max(1, section.IntegerDigits);
        var exponent = 0;
        var mantissa = value;
        if (value > 0)
        {
            exponent = (int)Math.Floor(Math.Log10(value));
            // 整数部が 2 桁以上の形式（##0.0E+0）は、指数をその桁数の倍数にする
            if (width > 1) exponent = (int)Math.Floor(exponent / (double)width) * width;
            mantissa = Scale(value, exponent);
            var limit = Math.Pow(10, width);
            var decimals = Math.Min(15, section.DecimalDigits);
            if (Math.Round(mantissa, decimals, MidpointRounding.AwayFromZero) >= limit)
            {
                exponent += width;
                mantissa = Scale(value, exponent);
            }
        }
        EmitDigits(section, 0, section.Exponent, mantissa, output);
        output.Text.Append('E');
        if (exponent < 0) output.Text.Append('-');
        else if (section.Tokens[section.Exponent].Char == '+') output.Text.Append('+');
        var digits = 0;
        var i = section.Exponent + 1;
        for (; i < section.Tokens.Count && section.Tokens[i].Kind == TokenKind.Digit; i++) digits++;
        output.Text.Append(Math.Abs(exponent).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0'));
        for (; i < section.Tokens.Count; i++) output.Decoration(section.Tokens[i]);
    }

    // 10 の累乗が double の範囲を超えないよう 2 回に分けて割る
    private static double Scale(double value, int exponent)
    {
        var half = exponent / 2;
        return value / Math.Pow(10, half) / Math.Pow(10, exponent - half);
    }

    private static void FormatFraction(Section section, double value, Output output)
    {
        var tokens = section.Tokens;
        var slash = section.Slash;
        var numeratorStart = slash;
        while (numeratorStart > 0 && tokens[numeratorStart - 1].Kind == TokenKind.Digit) numeratorStart--;
        var numeratorWidth = slash - numeratorStart;
        var denominatorEnd = slash + 1;
        while (denominatorEnd < tokens.Count && (tokens[denominatorEnd].Kind == TokenKind.Digit || tokens[denominatorEnd].IsNumeral)) denominatorEnd++;
        var denominatorWidth = denominatorEnd - slash - 1;
        var hasInteger = false;
        for (var i = 0; i < numeratorStart; i++) hasInteger |= tokens[i].Kind == TokenKind.Digit;

        // 分母が数字で書かれている（# ?/8）ならその分母、記号なら桁数に収まるいちばん近い分数
        var fixedDenominator = 0;
        for (var i = slash + 1; i < denominatorEnd; i++)
        {
            if (tokens[i].IsNumeral) fixedDenominator = Math.Min(100_000, fixedDenominator * 10 + (tokens[i].Text![0] - '0'));
            else if (fixedDenominator > 0) fixedDenominator = Math.Min(100_000, fixedDenominator * 10);
        }
        var whole = hasInteger ? Math.Floor(value) : 0;
        var rest = value - whole;
        double numerator;
        int denominator;
        if (fixedDenominator > 0)
        {
            denominator = fixedDenominator;
            numerator = Math.Round(rest * denominator, MidpointRounding.AwayFromZero);
        }
        else
        {
            (numerator, denominator) = Nearest(rest, (int)Math.Pow(10, Math.Clamp(denominatorWidth, 1, 4)) - 1);
        }
        if (hasInteger && numerator >= denominator)
        {
            whole++;
            numerator = 0;
        }

        var integerText = whole == 0 ? "" : Fixed(whole, 0);
        var firstInteger = true;
        var remaining = 0;
        for (var i = 0; i < numeratorStart; i++) remaining += tokens[i].Kind == TokenKind.Digit ? 1 : 0;
        for (var i = 0; i < numeratorStart; i++)
        {
            if (tokens[i].Kind != TokenKind.Digit)
            {
                // 整数部を出さない時は、整数部と分数の間の空白も出さない
                if (integerText.Length == 0 && !firstInteger && numerator != 0 && tokens[i].Text == " ") continue;
                output.Decoration(tokens[i]);
                continue;
            }
            if (firstInteger)
            {
                output.Text.Append(integerText.Length > 0 ? integerText : tokens[i].Char == '0' || (numerator == 0 && remaining == 1) ? "0" : "");
                firstInteger = false;
            }
            remaining--;
        }
        if (numerator == 0 && hasInteger)
        {
            output.Text.Append(' ', numeratorWidth + 1 + denominatorWidth);
        }
        else
        {
            output.Text.Append(Fixed(numerator, 0).PadLeft(numeratorWidth)).Append('/');
            output.Text.Append(denominator.ToString(CultureInfo.InvariantCulture).PadRight(denominatorWidth));
        }
        for (var i = denominatorEnd; i < tokens.Count; i++) output.Decoration(tokens[i]);
    }

    private static (double Numerator, int Denominator) Nearest(double value, int maxDenominator)
    {
        var best = (Numerator: Math.Round(value), Denominator: 1);
        var bestError = Math.Abs(value - best.Numerator);
        for (var d = 2; d <= maxDenominator && bestError > 1e-12; d++)
        {
            var n = Math.Round(value * d);
            var error = Math.Abs(value - n / d);
            if (error < bestError - 1e-12) (best, bestError) = ((n, d), error);
        }
        return best;
    }

    /// <summary>組み立て中の文字と、幅いっぱいに広げる位置。</summary>
    private sealed class Output
    {
        public StringBuilder Text { get; } = new();
        private int _fillIndex = -1;
        private char _fillChar;

        /// <summary>桁でない飾り（文字・余白・% など）を出す。</summary>
        public void Decoration(in Token token)
        {
            switch (token.Kind)
            {
                case TokenKind.Literal:
                    Text.Append(token.Text);
                    break;
                case TokenKind.Skip:
                    Text.Append(' ');
                    break;
                case TokenKind.Percent:
                    Text.Append('%');
                    break;
                case TokenKind.Slash:
                    Text.Append('/');
                    break;
                case TokenKind.Fill when _fillIndex < 0:
                    _fillIndex = Text.Length;
                    _fillChar = token.Char;
                    break;
            }
        }

        public FormattedCell ToCell(SheetColor? color) => new(Text.ToString(), color, _fillIndex, _fillIndex < 0 ? ' ' : _fillChar);
    }
}
