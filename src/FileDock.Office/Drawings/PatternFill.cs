using System.Windows;
using System.Windows.Media;

namespace FileDock.Office.Drawings;

/// <summary>模様の塗り（pattFill）。8×8 の点の絵をくり返す。</summary>
internal static class PatternFill
{
    // 1 行 1 バイト（上位のビットが左）、上から 8 行。1 が前景
    private static readonly Dictionary<string, ulong> Patterns = new()
    {
        ["pct5"] = 0x8000000008000000, ["pct10"] = 0x8000080080000800, ["pct20"] = 0x8800220088002200, ["pct25"] = 0x8822882288228822, ["pct30"] = 0xAA44AA11AA44AA11, ["pct40"] = 0xAA55AA44AA55AA11,
        ["pct50"] = 0xAA55AA55AA55AA55, ["pct60"] = 0xEE55BB55EE55BB55, ["pct70"] = 0x77DD77DD77DD77DD, ["pct75"] = 0x77FFDDFF77FFDDFF, ["pct80"] = 0xEFFF7FFFFEFFF7FF, ["pct90"] = 0xFFFFFFF7FFFFFF7F,
        ["horz"] = 0xFF000000FF000000, ["vert"] = 0x8888888888888888, ["ltHorz"] = 0xFF000000FF000000, ["ltVert"] = 0x8888888888888888, ["dkHorz"] = 0xFFFF0000FFFF0000, ["dkVert"] = 0xCCCCCCCCCCCCCCCC,
        ["narHorz"] = 0xFF00FF00FF00FF00, ["narVert"] = 0xAAAAAAAAAAAAAAAA, ["cross"] = 0xFF88888888888888, ["ltDnDiag"] = 0x8844221188442211, ["ltUpDiag"] = 0x1122448811224488, ["dkDnDiag"] = 0xCC663399CC663399,
        ["dkUpDiag"] = 0x3366CC993366CC99, ["wdDnDiag"] = 0xC1E070381C0E0783, ["wdUpDiag"] = 0x83070E1C3870E0C1, ["dnDiag"] = 0x8040201008040201, ["upDiag"] = 0x0102040810204080, ["diagCross"] = 0x8142241818244281,
        ["smGrid"] = 0xFF888888FF888888, ["lgGrid"] = 0xFF80808080808080, ["smCheck"] = 0x9966669999666699, ["lgCheck"] = 0xF0F0F0F00F0F0F0F, ["dotGrid"] = 0xAA00800080008000,
    };

    public static Brush Create(string? name, Color foreground, Color background)
    {
        if (name is null || !Patterns.TryGetValue(name, out var bits)) bits = 0xAA55AA55AA55AA55;
        var dots = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (var y = 0; y < 8; y++)
        {
            var row = (byte)(bits >> (56 - 8 * y));
            for (var x = 0; x < 8;)
            {
                var length = 0;
                while (x + length < 8 && (row & (0x80 >> (x + length))) != 0) length++;
                if (length > 0) dots.Children.Add(new RectangleGeometry(new Rect(x, y, length, 1)));
                x += Math.Max(1, length);
            }
        }
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(ColorReader.Brush(background), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        drawing.Children.Add(new GeometryDrawing(ColorReader.Brush(foreground), null, dots));
        var brush = new DrawingBrush(drawing) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 8, 8), ViewboxUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }
}
