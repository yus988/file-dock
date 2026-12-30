using System.Globalization;

namespace MiruDock.Office.Drawings.Shapes;

/// <summary>形の定義の式（ECMA-376 の 20.1.9.11）。角度は 1/60000 度。</summary>
internal sealed class GuideEvaluator
{
    private const double Degree = 60000;

    private readonly Dictionary<string, double> _values;

    public GuideEvaluator(double w, double h)
    {
        double ss = Math.Min(w, h), ls = Math.Max(w, h);
        _values = new Dictionary<string, double>
        {
            ["l"] = 0, ["t"] = 0, ["r"] = w, ["b"] = h, ["w"] = w, ["h"] = h, ["hc"] = w / 2, ["vc"] = h / 2, ["ss"] = ss, ["ls"] = ls,
            ["wd2"] = w / 2, ["wd3"] = w / 3, ["wd4"] = w / 4, ["wd5"] = w / 5, ["wd6"] = w / 6, ["wd8"] = w / 8, ["wd10"] = w / 10, ["wd12"] = w / 12, ["wd32"] = w / 32,
            ["hd2"] = h / 2, ["hd3"] = h / 3, ["hd4"] = h / 4, ["hd5"] = h / 5, ["hd6"] = h / 6, ["hd8"] = h / 8, ["hd10"] = h / 10, ["hd12"] = h / 12, ["hd32"] = h / 32,
            ["ssd2"] = ss / 2, ["ssd4"] = ss / 4, ["ssd6"] = ss / 6, ["ssd8"] = ss / 8, ["ssd16"] = ss / 16, ["ssd32"] = ss / 32,
            ["cd2"] = 180 * Degree, ["cd4"] = 90 * Degree, ["cd8"] = 45 * Degree, ["3cd4"] = 270 * Degree, ["3cd8"] = 135 * Degree, ["5cd8"] = 225 * Degree, ["7cd8"] = 315 * Degree,
        };
    }

    public void Define(string name, string formula) => _values[name] = Evaluate(formula);

    /// <summary>名前か数の値。知らない名前は FormatException（呼ぶ側が四角形で代える）。</summary>
    public double Value(string text)
    {
        if (_values.TryGetValue(text, out var value)) return value;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value)) return value;
        throw new FormatException("形の式の名前が分からない: " + text);
    }

    private double Evaluate(string formula)
    {
        var words = formula.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        double x = words.Length > 1 ? Value(words[1]) : 0, y = words.Length > 2 ? Value(words[2]) : 0, z = words.Length > 3 ? Value(words[3]) : 0;
        var result = words[0] switch
        {
            "val" => x,
            "*/" => z == 0 ? 0 : x * y / z,
            "+-" => x + y - z,
            "+/" => z == 0 ? 0 : (x + y) / z,
            "?:" => x > 0 ? y : z,
            "abs" => Math.Abs(x),
            "at2" => Math.Atan2(y, x) * 180 / Math.PI * Degree,
            "cat2" => x * Math.Cos(Math.Atan2(z, y)),
            "sat2" => x * Math.Sin(Math.Atan2(z, y)),
            "cos" => x * Math.Cos(Radians(y)),
            "sin" => x * Math.Sin(Radians(y)),
            "tan" => x * Math.Tan(Radians(y)),
            "max" => Math.Max(x, y),
            "min" => Math.Min(x, y),
            "mod" => Math.Sqrt(x * x + y * y + z * z),
            "pin" => y < x ? x : y > z ? z : y,
            "sqrt" => Math.Sqrt(Math.Max(0, x)),
            _ => throw new FormatException("形の式の書き方が分からない: " + formula),
        };
        return double.IsFinite(result) ? result : 0;
    }

    private static double Radians(double angle) => angle / Degree * Math.PI / 180;
}
