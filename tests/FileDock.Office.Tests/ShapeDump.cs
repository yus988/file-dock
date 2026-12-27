using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using FileDock.Office.Drawings.Shapes;

namespace FileDock.Office.Tests;

/// <summary>
/// 既定の形の道すじを書き出す（PowerPoint の PDF と座標で見比べる用。ふだんは何もしない）。
/// FILEDOCK_SHAPES に「|」区切りの一覧（1 行に「名前 幅 高さ 調整の名前=値,…」。大きさはポイント）。横に .out を書く。
/// </summary>
public class ShapeDump
{
    [Fact]
    public void DumpRequestedShapes()
    {
        if (Environment.GetEnvironmentVariable("FILEDOCK_SHAPES") is not { Length: > 0 } inputs) return;
        foreach (var input in inputs.Split('|'))
        {
            var output = new StringBuilder();
            foreach (var line in File.ReadLines(input).Where(l => l.Length > 0))
            {
                var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (ShapeDefinition.Preset(words[0]) is null)
                {
                    output.AppendLine("missing");
                    continue;
                }
                var adjusts = words.Length > 3 ? words[3].Split(',').Select(a => a.Split('=')).Select(a => (a[0], double.Parse(a[1], CultureInfo.InvariantCulture))).ToArray() : [];
                try
                {
                    var shape = ShapeGeometry.Preset(words[0], Units.Point(double.Parse(words[1], CultureInfo.InvariantCulture)), Units.Point(double.Parse(words[2], CultureInfo.InvariantCulture)), adjusts);
                    var r = shape.TextRect;
                    output.Append(Text(r.X)).Append(' ').Append(Text(r.Y)).Append(' ').Append(Text(r.Right)).Append(' ').Append(Text(r.Bottom));
                    foreach (var path in shape.Paths)
                    {
                        output.Append('|').Append(path.Fill).Append(path.Stroke ? " 1" : " 0");
                        foreach (var figure in path.Geometry.GetFlattenedPathGeometry(0.01, ToleranceType.Absolute).Figures)
                        {
                            output.Append(figure.IsClosed ? ";1" : ";0").Append(' ').Append(Text(figure.StartPoint.X)).Append(' ').Append(Text(figure.StartPoint.Y));
                            foreach (var p in figure.Segments.SelectMany(s => s is PolyLineSegment many ? many.Points.AsEnumerable() : [((LineSegment)s).Point])) output.Append(' ').Append(Text(p.X)).Append(' ').Append(Text(p.Y));
                        }
                    }
                    output.AppendLine();
                }
                catch (FormatException ex)
                {
                    output.AppendLine("error " + ex.Message);
                }
            }
            File.WriteAllText(input + ".out", output.ToString());
        }
    }

    private static string Text(double dip) => (dip * 72 / 96).ToString("0.###", CultureInfo.InvariantCulture);
}
