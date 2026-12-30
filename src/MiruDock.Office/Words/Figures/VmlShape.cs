using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Words.Figures;

/// <summary>VML の図形の形・塗り・線を、DrawingML の spPr に直す。</summary>
internal static partial class VmlShape
{
    private const int MaxPathLength = 200_000;

    // 図形の種類の番号（o:spt）→ DrawingML の形の名前
    private static readonly Dictionary<int, string> Presets = new()
    {
        [1] = "rect", [2] = "roundRect", [3] = "ellipse", [4] = "diamond", [5] = "triangle", [6] = "rtTriangle", [7] = "parallelogram", [8] = "trapezoid", [9] = "hexagon", [10] = "octagon", [11] = "plus", [12] = "star5",
        [13] = "rightArrow", [15] = "homePlate", [16] = "cube", [20] = "line", [22] = "can", [23] = "donut", [32] = "straightConnector1", [33] = "bentConnector2", [34] = "bentConnector3", [38] = "curvedConnector3",
        [61] = "wedgeRectCallout", [62] = "wedgeRoundRectCallout", [63] = "wedgeEllipseCallout", [65] = "foldedCorner", [66] = "leftArrow", [67] = "downArrow", [68] = "upArrow", [69] = "leftRightArrow", [70] = "upDownArrow",
        [74] = "heart", [84] = "bevel", [85] = "leftBracket", [86] = "rightBracket", [87] = "leftBrace", [88] = "rightBrace", [96] = "smileyFace", [106] = "cloudCallout", [109] = "flowChartProcess", [110] = "flowChartDecision",
        [111] = "flowChartInputOutput", [114] = "flowChartDocument", [116] = "flowChartTerminator", [176] = "flowChartAlternateProcess", [183] = "sun", [184] = "moon", [185] = "bracketPair", [186] = "bracePair", [202] = "rect",
    };

    public static int? TypeOf(XElement item)
    {
        switch (item.Name.LocalName)
        {
            case "rect" or "image": return 1;
            case "roundrect": return 2;
            case "oval": return 3;
            case "line": return 20;
        }
        // 「#_x0000_t202」の数字が、図形の種類の番号
        var name = item.W("spt") ?? item.W("type");
        return name is not null && int.TryParse(name.AsSpan(name.LastIndexOf('t') + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    public static XElement Properties(XElement item, int? type)
    {
        var isLine = type is 20 or 32 or 33 or 34 or 38;
        return new XElement("spPr", Geometry(item, type), isLine ? new XElement("noFill") : Fill(item), Stroke(item));
    }

    private static XElement Geometry(XElement item, int? type)
    {
        if (type is { } number && Presets.TryGetValue(number, out var preset))
        {
            var geometry = new XElement("prstGeom", new XAttribute("prst", preset));
            if (preset == "roundRect" && VmlValue.Fraction(item.W("arcsize")) is { } arc)
                geometry.Add(new XElement("avLst", new XElement("gd", new XAttribute("name", "adj"), new XAttribute("fmla", "val " + Thousandth(Math.Clamp(arc, 0, 0.5))))));
            return geometry;
        }
        return Path(item.W("path"), VmlValue.Pair(item.W("coordsize"), 1000, 1000)) ?? new XElement("prstGeom", new XAttribute("prst", "rect"));
    }

    public static XElement Picture(XElement image, string id)
    {
        XAttribute Crop(string side, string name) => new(side, Thousandth(Math.Clamp(VmlValue.Fraction(image.W(name)) ?? 0, -10, 1)));
        return new XElement("blipFill", new XElement("blip", new XAttribute(XName.Get("embed", "r"), id)),
            new XElement("srcRect", Crop("l", "cropleft"), Crop("t", "croptop"), Crop("r", "cropright"), Crop("b", "cropbottom")), new XElement("stretch", new XElement("fillRect")));
    }

    /// <summary>割合 → DrawingML の 1/100000 単位。</summary>
    private static string Thousandth(double ratio) => ((int)(ratio * 100_000)).ToString(CultureInfo.InvariantCulture);

    // ---- 塗りと線 ----

    /// <summary>塗りの色（透け方を含む）。塗らないなら null。</summary>
    public static Color? FillColor(XElement item)
    {
        var fill = item.Child("fill");
        if (!VmlValue.IsOn(item.W("filled"), true) || !VmlValue.IsOn(fill.W("on"), true)) return null;
        return WithOpacity(VmlValue.Color(item.W("fillcolor") ?? fill.W("color")) ?? Colors.White, fill.W("opacity"));
    }

    private static XElement Fill(XElement item)
    {
        if (FillColor(item) is not { } color) return new XElement("noFill");
        var fill = item.Child("fill");
        if (fill.W("type") is not ("gradient" or "gradientRadial")) return new XElement("solidFill", ColorElement(color));
        var second = VmlValue.Color(fill.W("color2")) ?? Colors.White;
        // focus が 0 なら始めの色から次の色へ、100% ならその逆、間の値なら途中で折り返す
        var focus = Math.Abs(Units.Number(fill.W("focus")?.TrimEnd('%')) ?? 0);
        (int, Color)[] stops = focus is > 1 and < 99 ? [(0, color), ((int)(focus * 1000), second), (100_000, color)] : focus >= 99 ? [(0, second), (100_000, color)] : [(0, color), (100_000, second)];
        // 角度は反時計回りで、0 は「上から下」
        var angle = ((90 - (Units.Number(fill.W("angle")) ?? 0)) % 360 + 360) % 360;
        return new XElement("gradFill", new XElement("gsLst", stops.Select(s => new XElement("gs", new XAttribute("pos", s.Item1), ColorElement(s.Item2)))),
            new XElement("lin", new XAttribute("ang", (int)(angle * 60_000)), new XAttribute("scaled", 0)));
    }

    public static XElement Stroke(XElement item)
    {
        var stroke = item.Child("stroke");
        if (!VmlValue.IsOn(item.W("stroked"), true) || !VmlValue.IsOn(stroke.W("on"), true)) return new XElement("ln", new XElement("noFill"));
        var width = VmlValue.Length(item.W("strokeweight") ?? stroke.W("weight")) ?? 1;
        var dash = stroke.W("dashstyle") switch { null or "solid" => null, "1 1" => "sysDot", "shortDash" or "3 1" => "sysDash", "dashDot" => "dashDot", "longDash" => "lgDash", "longDashDot" => "lgDashDot", "longDashDotDot" => "lgDashDotDot", _ => "dash" };
        XElement? End(string name, string attribute) =>
            stroke.W(attribute) is { } kind and not "none" ? new XElement(name, new XAttribute("type", kind switch { "block" => "triangle", "classic" => "stealth", "open" => "arrow", _ => kind })) : null;
        return new XElement("ln", new XAttribute("w", (long)(Math.Clamp(width, 0, 2000) * Units.EmuPerDip)),
            new XElement("solidFill", ColorElement(WithOpacity(VmlValue.Color(item.W("strokecolor") ?? stroke.W("color")) ?? Colors.Black, stroke.W("opacity")))),
            dash is null ? null : new XElement("prstDash", new XAttribute("val", dash)), new XElement("miter"), End("headEnd", "startarrow"), End("tailEnd", "endarrow"));
    }

    private static XElement ColorElement(Color color) =>
        new("srgbClr", new XAttribute("val", $"{color.R:X2}{color.G:X2}{color.B:X2}"), color.A == 255 ? null : new XElement("alpha", new XAttribute("val", Thousandth(color.A / 255.0))));

    private static Color WithOpacity(Color color, string? opacity)
    {
        if (VmlValue.Fraction(opacity) is { } value) color.A = (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
        return color;
    }

    // ---- 自由な形 ----

    /// <summary>v:shape の path を custGeom に直す。直せない書き方（式の番号「@3」・円弧など）が混ざっていれば null。</summary>
    internal static XElement? Path(string? path, System.Windows.Point size)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength || path.Contains('@')) return null;
        var target = new XElement("path", new XAttribute("w", (long)Math.Clamp(size.X, 1, 1e9)), new XAttribute("h", (long)Math.Clamp(size.Y, 1, 1e9)));
        double x = 0, y = 0;
        foreach (Match step in PathStep().Matches(path))
        {
            var numbers = PathNumbers(step.Groups[2].Value);
            var command = step.Groups[1].Value;
            switch (command)
            {
                case "m" or "t":
                    if (numbers.Count >= 2) Move(numbers[0], numbers[1], command == "t");
                    target.Add(new XElement("moveTo", Point(x, y)));
                    break;
                case "l" or "r":
                    for (var k = 0; k + 1 < numbers.Count; k += 2)
                    {
                        Move(numbers[k], numbers[k + 1], command == "r");
                        target.Add(new XElement("lnTo", Point(x, y)));
                    }
                    break;
                case "c" or "v":
                    for (var k = 0; k + 5 < numbers.Count; k += 6)
                    {
                        double baseX = command == "v" ? x : 0, baseY = command == "v" ? y : 0;
                        target.Add(new XElement("cubicBezTo", Point(baseX + numbers[k], baseY + numbers[k + 1]), Point(baseX + numbers[k + 2], baseY + numbers[k + 3]), Point(baseX + numbers[k + 4], baseY + numbers[k + 5])));
                        (x, y) = (baseX + numbers[k + 4], baseY + numbers[k + 5]);
                    }
                    break;
                case "x":
                    target.Add(new XElement("close"));
                    break;
                case "e" or "nf" or "ns":
                    break;
                default:
                    return null;
            }
        }
        return target.HasElements ? new XElement("custGeom", new XElement("pathLst", target)) : null;

        void Move(double toX, double toY, bool relative) => (x, y) = relative ? (x + toX, y + toY) : (toX, toY);

        static XElement Point(double x, double y) => new("pt", new XAttribute("x", (long)Math.Clamp(x, -1e9, 1e9)), new XAttribute("y", (long)Math.Clamp(y, -1e9, 1e9)));
    }

    [GeneratedRegex("(a[elrt]|n[fs]|w[ar]|h[a-i]|q[bxy]|[a-z])([-0-9., ]*)")]
    private static partial Regex PathStep();

    /// <summary>「10,5」「10-5」「,,5」（省いたところは 0）のような数の並び。</summary>
    private static List<double> PathNumbers(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return [];
        var result = new List<double>();
        foreach (var part in text.Split(','))
        {
            var pieces = part.Replace("-", " -").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (pieces.Length == 0) result.Add(0);
            foreach (var piece in pieces) result.Add(double.TryParse(piece, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0);
        }
        return result;
    }
}
