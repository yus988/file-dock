using System.Globalization;

namespace FileDock.Documents.Sheets;

public sealed partial class NumberFormat
{
    private const double MaxSerial = 2_958_466; // 9999/12/31 の翌日

    private static readonly string[] WeekdayLetters = ["日", "月", "火", "水", "木", "金", "土"];

    private static readonly (DateTime Start, string Letter, string Short, string Long)[] Eras =
    [
        (new DateTime(2019, 5, 1), "R", "令", "令和"),
        (new DateTime(1989, 1, 8), "H", "平", "平成"),
        (new DateTime(1926, 12, 25), "S", "昭", "昭和"),
        (new DateTime(1912, 7, 30), "T", "大", "大正"),
        (new DateTime(1868, 1, 25), "M", "明", "明治"),
    ];

    /// <summary>日数の値を日付・時刻として出す。範囲の外（1 万年以降）は false。</summary>
    private static bool FormatDate(Section section, double serial, bool date1904, Output output)
    {
        // 表示する最小の単位で丸める（浮動小数の誤差で 1 秒前にならないように）
        var unitsPerSecond = (int)Math.Pow(10, section.SubSecondDigits);
        var units = Math.Round(serial * 86_400 * unitsPerSecond, MidpointRounding.AwayFromZero);
        if (units / unitsPerSecond / 86_400 >= (date1904 ? MaxSerial - 1462 : MaxSerial)) return false;
        var totalSeconds = (long)Math.Floor(units / unitsPerSecond);
        var fraction = (int)(units - (double)totalSeconds * unitsPerSecond);
        var days = (int)(totalSeconds / 86_400);
        var secondOfDay = (int)(totalSeconds % 86_400);
        int hour = secondOfDay / 3600, minute = secondOfDay / 60 % 60, second = secondOfDay % 60;
        var (year, month, day, weekday) = DateParts(days, date1904);
        // 1900 年より前の 0 日目（1900/1/0）でも元号を引けるように、日は 1 以上にそろえる
        var date = new DateTime(year, month, Math.Clamp(day, 1, DateTime.DaysInMonth(year, month)));
        var era = Array.Find(Eras, e => date >= e.Start);
        var text = output.Text;
        var hasEraName = section.Tokens.Any(t => t is { Kind: TokenKind.Date, Char: 'g' });

        foreach (var token in section.Tokens)
        {
            switch (token.Kind)
            {
                case TokenKind.Date:
                    switch (token.Char)
                    {
                        case 'y':
                            text.Append(token.Count <= 2 ? (year % 100).ToString("00", CultureInfo.InvariantCulture) : year.ToString("0000", CultureInfo.InvariantCulture));
                            break;
                        case 'm':
                            text.Append(token.Count switch
                            {
                                1 => month.ToString(CultureInfo.InvariantCulture),
                                2 => month.ToString("00", CultureInfo.InvariantCulture),
                                3 => date.ToString("MMM", CultureInfo.InvariantCulture),
                                5 => date.ToString("MMM", CultureInfo.InvariantCulture)[..1],
                                _ => date.ToString("MMMM", CultureInfo.InvariantCulture),
                            });
                            break;
                        case 'd':
                            text.Append(token.Count switch
                            {
                                1 => day.ToString(CultureInfo.InvariantCulture),
                                2 => day.ToString("00", CultureInfo.InvariantCulture),
                                3 => CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[weekday],
                                _ => CultureInfo.InvariantCulture.DateTimeFormat.DayNames[weekday],
                            });
                            break;
                        case 'a':
                            text.Append(WeekdayLetters[weekday]);
                            if (token.Count >= 4) text.Append("曜日");
                            break;
                        case 'g':
                            text.Append(token.Count switch { 1 => era.Letter, 2 => era.Short, _ => era.Long });
                            break;
                        case 'e':
                            // 元号の無い e は、日本語の指定がある時だけ和暦の年
                            var eraYear = hasEraName || section.Japanese ? year - era.Start.Year + 1 : year;
                            if (section.Gannen && eraYear == 1) text.Append('元');
                            else text.Append(eraYear.ToString(token.Count >= 2 ? "00" : "0", CultureInfo.InvariantCulture));
                            break;
                        case 'h':
                            AppendTwo(section.TwelveHour ? (hour + 11) % 12 + 1 : hour, token.Count);
                            break;
                        case 'n':
                            AppendTwo(minute, token.Count);
                            break;
                        case 's':
                            AppendTwo(second, token.Count);
                            break;
                    }
                    break;
                case TokenKind.Elapsed:
                    var elapsed = token.Char switch { 'h' => totalSeconds / 3600, 'm' => totalSeconds / 60, _ => totalSeconds };
                    text.Append(elapsed.ToString(CultureInfo.InvariantCulture).PadLeft(token.Count, '0'));
                    break;
                case TokenKind.SubSecond:
                    // 桁の少ない指定が混ざっていても、いちばん細かい単位で丸めた値の上の桁を出す
                    text.Append('.').Append(fraction.ToString(CultureInfo.InvariantCulture).PadLeft(section.SubSecondDigits, '0').AsSpan(0, token.Count));
                    break;
                case TokenKind.AmPm:
                    var afternoon = hour >= 12;
                    text.Append(token.Char == '午' || (section.Japanese && token.Char == 'M') ? (afternoon ? "午後" : "午前") : token.Char == 'A' ? (afternoon ? "P" : "A") : afternoon ? "PM" : "AM");
                    break;
                case TokenKind.General or TokenKind.TextAt:
                    text.Append(FormatGeneral(serial));
                    break;
                default:
                    output.Decoration(token);
                    break;
            }
        }
        return true;

        void AppendTwo(int value, int count) => text.Append(value.ToString(count >= 2 ? "00" : "0", CultureInfo.InvariantCulture));
    }

    private static (int Year, int Month, int Day, int Weekday) DateParts(int days, bool date1904)
    {
        if (date1904)
        {
            var d = new DateTime(1904, 1, 1).AddDays(days);
            return (d.Year, d.Month, d.Day, (int)d.DayOfWeek);
        }
        // Excel の 1900 年からの日数には、実在しない 1900/2/29（60 日目）が入っている
        if (days == 0) return (1900, 1, 0, 6);
        if (days == 60) return (1900, 2, 29, 3);
        var date = new DateTime(1899, 12, days < 60 ? 31 : 30).AddDays(days);
        // 60 日目より前の曜日は、Excel では実際の暦より 1 日前になる
        return (date.Year, date.Month, date.Day, (days + 6) % 7);
    }
}
