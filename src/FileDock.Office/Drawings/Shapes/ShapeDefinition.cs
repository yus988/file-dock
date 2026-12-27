using System.IO;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;

namespace FileDock.Office.Drawings.Shapes;

/// <summary>形の中の 1 本の道すじ。Fill は norm・none・lighten・lightenLess・darken・darkenLess。</summary>
internal sealed record PathDefinition(double Width, double Height, string Fill, bool Stroke, IReadOnlyList<(char Command, string[] Arguments)> Steps);

/// <summary>
/// 形の定義（DrawingML の custGeom と同じ作り）: 調整の値・式・文字の入る範囲・道すじ。既定の形（prstGeom）は PresetShapes*.txt に同じ作りで書いてある。
/// </summary>
internal sealed record ShapeDefinition(
    IReadOnlyList<(string Name, string Formula)> Adjusts, IReadOnlyList<(string Name, string Formula)> Guides, string[] TextRect, IReadOnlyList<PathDefinition> Paths)
{
    private static readonly Lazy<Dictionary<string, ShapeDefinition>> Presets = new(LoadPresets);

    public static ShapeDefinition? Preset(string? name) => name is not null && Presets.Value.TryGetValue(name, out var shape) ? shape : null;

    public static IReadOnlyCollection<string> PresetNames => Presets.Value.Keys;

    public static ShapeDefinition FromXml(XElement custom)
    {
        var rect = custom.Child("rect");
        var paths = new List<PathDefinition>();
        foreach (var path in custom.Child("pathLst").Children("path"))
        {
            var steps = new List<(char, string[])>();
            foreach (var step in path.Elements())
            {
                var points = step.Children("pt").SelectMany(p => new[] { p.Attr("x") ?? "0", p.Attr("y") ?? "0" }).ToArray();
                switch (step.Name.LocalName)
                {
                    case "moveTo" when points.Length >= 2: steps.Add(('M', points)); break;
                    case "lnTo" when points.Length >= 2: steps.Add(('L', points)); break;
                    case "quadBezTo" when points.Length >= 4: steps.Add(('Q', points)); break;
                    case "cubicBezTo" when points.Length >= 6: steps.Add(('C', points)); break;
                    case "arcTo": steps.Add(('A', [step.Attr("wR") ?? "0", step.Attr("hR") ?? "0", step.Attr("stAng") ?? "0", step.Attr("swAng") ?? "0"])); break;
                    case "close": steps.Add(('Z', [])); break;
                }
            }
            paths.Add(new PathDefinition(Units.Number(path.Attr("w")) ?? 0, Units.Number(path.Attr("h")) ?? 0, path.Attr("fill") ?? "norm", path.Attr("stroke") is not ("0" or "false"), steps));
        }
        return new ShapeDefinition(Formulas(custom.Child("avLst")), Formulas(custom.Child("gdLst")),
            [rect.Attr("l") ?? "l", rect.Attr("t") ?? "t", rect.Attr("r") ?? "r", rect.Attr("b") ?? "b"], paths);
    }

    /// <summary>avLst・gdLst の中身。</summary>
    public static List<(string Name, string Formula)> Formulas(XElement? list) =>
        [.. list.Children("gd").Select(g => (g.Attr("name") ?? "", g.Attr("fmla") ?? "val 0"))];

    private static Dictionary<string, ShapeDefinition> LoadPresets()
    {
        var result = new Dictionary<string, ShapeDefinition>();
        var assembly = typeof(ShapeDefinition).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("PresetShapes", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            foreach (var (shape, definition) in Parse(reader)) result[shape] = definition;
        }
        return result;
    }

    /// <summary>
    /// 文字で書いた定義を読む（書き方は PresetShapes.txt の先頭）。
    /// </summary>
    internal static IEnumerable<(string Name, ShapeDefinition Definition)> Parse(TextReader reader)
    {
        string[] names = [];
        List<(string, string)> adjusts = [], guides = [];
        string[] rect = ["l", "t", "r", "b"];
        List<PathDefinition> paths = [];
        List<(char, string[])> steps = [];
        while (reader.ReadLine() is { } line)
        {
            var hash = line.IndexOf('#');
            var words = (hash < 0 ? line : line[..hash]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            switch (words[0])
            {
                case "shape":
                    foreach (var name in names) yield return (name, new ShapeDefinition(adjusts, guides, rect, paths));
                    (names, adjusts, guides, rect, paths) = (words[1..], [], [], ["l", "t", "r", "b"], []);
                    break;
                case "av":
                    adjusts.Add((words[1], "val " + words[2]));
                    break;
                case "gd":
                    guides.Add((words[1], string.Join(' ', words[2..])));
                    break;
                case "rect":
                    rect = words[1..5];
                    break;
                case "path":
                    steps = [];
                    double width = 0, height = 0;
                    var fill = "norm";
                    var stroke = true;
                    foreach (var option in words[1..])
                    {
                        var value = option[(option.IndexOf('=') + 1)..];
                        if (option.StartsWith("w=", StringComparison.Ordinal)) width = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                        else if (option.StartsWith("h=", StringComparison.Ordinal)) height = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                        else if (option.StartsWith("fill=", StringComparison.Ordinal)) fill = value;
                        else if (option == "stroke=0") stroke = false;
                        else throw new InvalidDataException("形の定義の書き方が違う: " + line);
                    }
                    paths.Add(new PathDefinition(width, height, fill, stroke, steps));
                    break;
                case "M" or "L" or "A" or "C" or "Q" or "Z":
                    // 1 行に続けて書ける: 「M l t L r t L r b Z」
                    for (var i = 0; i < words.Length;)
                    {
                        var command = words[i][0];
                        var count = command switch { 'M' or 'L' => 2, 'A' or 'Q' => 4, 'C' => 6, 'Z' => 0, _ => throw new InvalidDataException("形の定義の書き方が違う: " + line) };
                        steps.Add((command, words[(i + 1)..(i + 1 + count)]));
                        i += count + 1;
                    }
                    break;
                default:
                    throw new InvalidDataException("形の定義の書き方が違う: " + line);
            }
        }
        foreach (var name in names) yield return (name, new ShapeDefinition(adjusts, guides, rect, paths));
    }
}
