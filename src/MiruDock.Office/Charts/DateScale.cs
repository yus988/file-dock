using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Charts;

internal enum DateUnit { Days, Months, Years }

/// <summary>日付の軸。項目を、日・月・年を単位にした本当の間隔で並べる。</summary>
internal sealed class DateScale
{
    private const int MaxTicks = 1000;

    private readonly double[] _units;
    private readonly DateUnit _base;
    private readonly bool _date1904;
    private readonly double _min, _max;
    private readonly (double Amount, DateUnit Unit)? _major;

    private DateScale(ChartAxis axis, double[] serials, bool date1904)
    {
        _date1904 = date1904;
        var known = serials.Where(double.IsFinite).ToList();
        _base = axis.Xml.Child("baseTimeUnit").Attr("val") switch { "days" => DateUnit.Days, "months" => DateUnit.Months, "years" => DateUnit.Years, _ => Detect(known) };
        _units = [.. serials.Select(s => double.IsFinite(s) ? ToUnit(s, _base) : double.NaN)];
        _min = axis.Min is { } low && IsDate(low) ? ToUnit(low, _base) : known.Select(s => ToUnit(s, _base)).Min();
        _max = Math.Max(_min, axis.Max is { } high && IsDate(high) ? ToUnit(high, _base) : known.Select(s => ToUnit(s, _base)).Max());
        if (axis.Major is { } major)
            _major = (Math.Max(1, Math.Round(major)), axis.Xml.Child("majorTimeUnit").Attr("val") switch { "months" => DateUnit.Months, "years" => DateUnit.Years, "days" => DateUnit.Days, _ => _base });
    }

    /// <summary>項目が日付でなければ null（ふつうの項目の軸として扱う）。</summary>
    public static DateScale? Create(ChartContext context, ChartAxis axis, IEnumerable<ChartGroup> users)
    {
        var serials = users.SelectMany(g => g.Series).FirstOrDefault(s => s.CategoryValues is { Length: > 0 })?.CategoryValues;
        return serials is null || !serials.Any(double.IsFinite) || !serials.Where(double.IsFinite).All(IsDate) ? null : new DateScale(axis, serials, context.Data.Date1904);
    }

    // DateTime で扱える範囲（9999 年まで）
    private static bool IsDate(double serial) => serial is >= 0 and < 2_950_000;

    /// <summary>軸の長さ（単位の数。両端を含む）。</summary>
    public double Span => _max - _min + 1;

    private static DateUnit Detect(List<double> serials)
    {
        var sorted = serials.Distinct().Order().ToList();
        var gap = sorted.Zip(sorted.Skip(1), (a, b) => b - a).DefaultIfEmpty(1).Min();
        return gap >= 365 ? DateUnit.Years : gap >= 28 ? DateUnit.Months : DateUnit.Days;
    }

    private DateTime Date(double serial) => DateTime.FromOADate(Math.Clamp(serial + (_date1904 ? 1462 : 0), 1, 2_958_465));

    private double ToUnit(double serial, DateUnit unit)
    {
        if (unit == DateUnit.Days) return Math.Floor(serial);
        var date = Date(serial);
        return unit == DateUnit.Years ? date.Year : date.Year * 12 + date.Month - 1;
    }

    private double ToSerial(double unit)
    {
        if (_base == DateUnit.Days) return unit;
        int year = (int)(_base == DateUnit.Years ? unit : Math.Floor(unit / 12)), month = _base == DateUnit.Years ? 1 : (int)(unit % 12) + 1;
        return new DateTime(Math.Clamp(year, 1900, 9999), month, 1).ToOADate() - (_date1904 ? 1462 : 0);
    }

    public double Position(int index, bool between) => index < _units.Length && double.IsFinite(_units[index]) ? PositionOf(_units[index], between) : double.NaN;

    public double PositionOf(double unit, bool between) => between ? (unit - _min + 0.5) / Span : Span > 1 ? (unit - _min) / (Span - 1) : 0.5;

    /// <summary>目盛り。slot は 1 単位の幅、need は目盛りどうしに要る幅。</summary>
    public List<(double Unit, double Serial)> Ticks(double slot, double need)
    {
        var (amount, step) = _major ?? Automatic(slot, need);
        var result = new List<(double, double)>();
        if (step == _base || step < _base)
        {
            if ((_max - _min) / amount > MaxTicks) amount = Math.Ceiling((_max - _min) / MaxTicks);
            for (var unit = _min; unit <= _max; unit += amount) result.Add((unit, ToSerial(unit)));
            return result;
        }
        var months = (int)Math.Min(12_000, step == DateUnit.Years ? amount * 12 : amount);
        var start = Date(ToSerial(_min));
        for (var i = 0; i <= MaxTicks; i++)
        {
            if (start.Year + (long)months * i / 12 > 9990) break;
            var serial = start.AddMonths(months * i).ToOADate() - (_date1904 ? 1462 : 0);
            var unit = ToUnit(serial, _base);
            if (unit > _max) break;
            result.Add((unit, serial));
        }
        return result;
    }

    private (double Amount, DateUnit Unit) Automatic(double slot, double need)
    {
        (double, DateUnit, double)[] candidates = _base switch
        {
            DateUnit.Days => [(1, DateUnit.Days, 1), (2, DateUnit.Days, 2), (7, DateUnit.Days, 7), (1, DateUnit.Months, 30), (2, DateUnit.Months, 60), (3, DateUnit.Months, 91), (6, DateUnit.Months, 182), (1, DateUnit.Years, 365), (2, DateUnit.Years, 730), (5, DateUnit.Years, 1826), (10, DateUnit.Years, 3652)],
            DateUnit.Months => [(1, DateUnit.Months, 1), (2, DateUnit.Months, 2), (3, DateUnit.Months, 3), (6, DateUnit.Months, 6), (1, DateUnit.Years, 12), (2, DateUnit.Years, 24), (5, DateUnit.Years, 60), (10, DateUnit.Years, 120)],
            _ => [(1, DateUnit.Years, 1), (2, DateUnit.Years, 2), (5, DateUnit.Years, 5), (10, DateUnit.Years, 10), (20, DateUnit.Years, 20), (50, DateUnit.Years, 50)],
        };
        foreach (var (amount, unit, length) in candidates)
            if (slot * length >= need) return (amount, unit);
        return (Math.Max(100, Math.Ceiling(Span / 20)), _base);
    }
}
