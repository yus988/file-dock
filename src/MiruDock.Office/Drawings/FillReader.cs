using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using MiruDock.Documents.Ooxml;

namespace MiruDock.Office.Drawings;

/// <summary>DrawingML の塗り（単色・グラデーション・画像・模様）を WPF のブラシにする。</summary>
internal static class FillReader
{
    private static readonly HashSet<string> FillNames = ["noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill"];

    /// <summary>塗りの要素（spPr・rPr・ln・tcPr の直下）。指定が無ければ null（継承する）。</summary>
    public static XElement? Find(XElement? properties) => properties?.Elements().FirstOrDefault(e => FillNames.Contains(e.Name.LocalName));

    /// <summary>ブラシ（Freeze 済み）。塗らないなら null。bounds はグラデーション・画像が広がる範囲。</summary>
    public static Brush? Create(XElement? fill, DrawingScope scope, Rect bounds, Color? placeholder = null)
    {
        switch (fill?.Name.LocalName)
        {
            case "solidFill":
                return scope.Color(fill, placeholder) is { } color ? ColorReader.Brush(color) : null;
            case "gradFill":
                return Gradient(fill, scope, bounds, placeholder);
            case "blipFill":
                return Picture(fill, scope, bounds, placeholder);
            case "pattFill":
                return PatternFill.Create(fill.Attr("prst"), scope.Color(fill.Child("fgClr"), placeholder) ?? Colors.Black, scope.Color(fill.Child("bgClr"), placeholder) ?? Colors.White);
            case "grpFill" when scope.GroupFill is { } group && group.Fill.Name.LocalName != "grpFill":
                return Create(group.Fill, scope, group.Bounds, placeholder);
            default:
                return null;
        }
    }

    /// <summary>塗りを代表する 1 色（文字のグラデーションなど、範囲の決まらないところ用）。</summary>
    public static Color? MainColor(XElement? fill, DrawingScope scope, Color? placeholder = null) => fill?.Name.LocalName switch
    {
        "solidFill" => scope.Color(fill, placeholder),
        "gradFill" => scope.Color(fill.Child("gsLst")?.Elements().FirstOrDefault(), placeholder),
        "pattFill" => scope.Color(fill.Child("fgClr"), placeholder),
        _ => null,
    };

    /// <summary>文字の塗り。グラデーションは、字の並びの範囲に広げる。</summary>
    public static Brush? CreateForText(XElement? fill, DrawingScope scope, double size)
    {
        if (Create(fill, scope, new Rect(0, 0, fill?.Name.LocalName == "gradFill" ? 1 : size, fill?.Name.LocalName == "gradFill" ? 1 : size)) is not { } brush) return null;
        if (brush is not LinearGradientBrush linear) return brush;
        var relative = linear.Clone();
        relative.MappingMode = BrushMappingMode.RelativeToBoundingBox;
        relative.Freeze();
        return relative;
    }

    private static Brush? Gradient(XElement fill, DrawingScope scope, Rect bounds, Color? placeholder)
    {
        var stops = new GradientStopCollection();
        foreach (var stop in fill.Child("gsLst").Children("gs").OrderBy(g => Units.Percent(g.Attr("pos")) ?? 0))
            if (scope.Color(stop, placeholder) is { } color) stops.Add(new GradientStop(color, Math.Clamp(Units.Percent(stop.Attr("pos")) ?? 0, 0, 1)));
        if (stops.Count == 0) return null;
        if (stops.Count == 1) return ColorReader.Brush(stops[0].Color);
        if (bounds.IsEmpty || bounds.Width < 0.01 || bounds.Height < 0.01) return ColorReader.Brush(stops[0].Color);
        GradientBrush brush;
        if (fill.Child("path") is { } path)
        {
            // 中心（fillToRect）から外へ広がる。四角形に沿う形（rect・shape）も、円で近づける
            var to = path.Child("fillToRect");
            double left = Units.Percent(to.Attr("l")) ?? 0, right = Units.Percent(to.Attr("r")) ?? 0, top = Units.Percent(to.Attr("t")) ?? 0, bottom = Units.Percent(to.Attr("b")) ?? 0;
            // 左右・上下の合計が 100% を超えていたら、左・上を取る
            var center = new Point(left + right > 1 ? Math.Clamp(left, 0, 1) : (left + 1 - right) / 2, top + bottom > 1 ? Math.Clamp(top, 0, 1) : (top + 1 - bottom) / 2);
            double radiusX = Math.Max(center.X, 1 - center.X), radiusY = Math.Max(center.Y, 1 - center.Y);
            if (path.Attr("path") == "circle") (radiusX, radiusY) = (radiusX * Math.Sqrt(2), radiusY * Math.Sqrt(2));
            brush = new RadialGradientBrush(stops) { Center = center, GradientOrigin = center, RadiusX = Math.Max(0.01, radiusX), RadiusY = Math.Max(0.01, radiusY) };
        }
        else
        {
            var angle = Units.Angle(fill.Child("lin").Attr("ang"));
            if (XmlNames.IsTrue(fill.Child("lin").Attr("scaled")) && angle % 90 != 0)
                angle = Math.Atan2(Math.Sin(angle * Math.PI / 180) * bounds.Height, Math.Cos(angle * Math.PI / 180) * bounds.Width) * 180 / Math.PI;
            var (dx, dy) = (Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180));
            // 範囲の角がちょうど 0% と 100% になる長さ
            var half = (Math.Abs(dx) * bounds.Width + Math.Abs(dy) * bounds.Height) / 2;
            var middle = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            brush = new LinearGradientBrush(stops, new Point(middle.X - dx * half, middle.Y - dy * half), new Point(middle.X + dx * half, middle.Y + dy * half)) { MappingMode = BrushMappingMode.Absolute };
        }
        // Office は、途中の色を光の量で混ぜる（sRGB の値のまま混ぜると、中間がくすむ）
        brush.ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation;
        brush.Freeze();
        return brush;
    }

    /// <summary>画像の塗り。bounds いっぱいに伸ばすか、並べる。</summary>
    private static ImageBrush? Picture(XElement fill, DrawingScope scope, Rect bounds, Color? placeholder)
    {
        if (LoadPicture(fill, scope, bounds, placeholder) is not { } image) return null;
        var brush = new ImageBrush(image) { ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        var (l, t, r, b) = Edges(fill.Child("srcRect"));
        if (fill.Child("tile") is { } tile)
        {
            double sx = Units.Percent(tile.Attr("sx")) ?? 1, sy = Units.Percent(tile.Attr("sy")) ?? 1;
            double width = Math.Max(1, image.Width * Math.Abs(sx)), height = Math.Max(1, image.Height * Math.Abs(sy));
            double x = bounds.X + Units.Emu(tile.Attr("tx")), y = bounds.Y + Units.Emu(tile.Attr("ty"));
            var align = tile.Attr("algn") ?? "tl";
            if (align is "t" or "ctr" or "b") x += (bounds.Width - width) / 2;
            else if (align is "tr" or "r" or "br") x += bounds.Width - width;
            if (align is "l" or "ctr" or "r") y += (bounds.Height - height) / 2;
            else if (align is "bl" or "b" or "br") y += bounds.Height - height;
            brush.Viewport = new Rect(x, y, width, height);
            brush.TileMode = tile.Attr("flip") switch { "x" => TileMode.FlipX, "y" => TileMode.FlipY, "xy" => TileMode.FlipXY, _ => TileMode.Tile };
        }
        else
        {
            var (left, top, right, bottom) = Edges(fill.Child("stretch")?.Child("fillRect"));
            brush.Viewport = new Rect(bounds.X + bounds.Width * left, bounds.Y + bounds.Height * top, Math.Max(0.01, bounds.Width * (1 - left - right)), Math.Max(0.01, bounds.Height * (1 - top - bottom)));
            brush.TileMode = TileMode.None;
        }
        // 切り抜き。負の値（画像より外）は、画像の無いところが透明になる
        brush.Viewbox = new Rect(l, t, Math.Max(0.001, 1 - l - r), Math.Max(0.001, 1 - t - b));
        if (fill.Child("blip")?.Child("alphaModFix") is { } alpha) brush.Opacity = Math.Clamp(Units.Percent(alpha.Attr("amt")) ?? 1, 0, 1);
        brush.Freeze();
        return brush;
    }

    private static BitmapSource? LoadPicture(XElement fill, DrawingScope scope, Rect bounds, Color? placeholder)
    {
        var blip = fill.Child("blip");
        if (scope.Image(blip?.RelationId("embed"), bounds.Width, bounds.Height) is not { } image) return null;
        foreach (var effect in blip!.Elements())
        {
            switch (effect.Name.LocalName)
            {
                case "grayscl":
                    image = ImageStore.Map(image, c => { var g = Gray(c); return Color.FromArgb(c.A, g, g, g); });
                    break;
                case "biLevel":
                    var threshold = (Units.Percent(effect.Attr("thresh")) ?? 0.5) * 255;
                    image = ImageStore.Map(image, c => { var g = Gray(c) >= threshold ? (byte)255 : (byte)0; return Color.FromArgb(c.A, g, g, g); });
                    break;
                case "duotone":
                    var colors = effect.Elements().Select(e => scope.Color(e, placeholder)).ToList();
                    if (colors is [{ } dark, { } light])
                        image = ImageStore.Map(image, c => { var k = Gray(c) / 255.0; return Color.FromArgb(c.A, Mix(dark.R, light.R, k), Mix(dark.G, light.G, k), Mix(dark.B, light.B, k)); });
                    break;
                case "lum":
                    double bright = Units.Percent(effect.Attr("bright")) ?? 0, contrast = Units.Percent(effect.Attr("contrast")) ?? 0;
                    var slope = contrast >= 0 ? 1 / Math.Max(0.01, 1 - contrast) : 1 + contrast;
                    image = ImageStore.Map(image, c => Color.FromArgb(c.A, Level(c.R), Level(c.G), Level(c.B)));
                    byte Level(byte v) => (byte)Math.Clamp(((v / 255.0 - 0.5) * slope + 0.5 + bright) * 255, 0, 255);
                    break;
                case "clrChange" when scope.Color(effect.Child("clrFrom")) is { } from && scope.Color(effect.Child("clrTo")) is { } to:
                    image = ImageStore.Map(image, c => Math.Abs(c.R - from.R) < 4 && Math.Abs(c.G - from.G) < 4 && Math.Abs(c.B - from.B) < 4 ? to : c);
                    break;
            }
        }
        return image;

        static byte Gray(Color c) => (byte)Math.Round(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);
        static byte Mix(byte a, byte b, double k) => (byte)Math.Round(a + (b - a) * k);
    }

    private static (double L, double T, double R, double B) Edges(XElement? rect) =>
        (Units.Percent(rect.Attr("l")) ?? 0, Units.Percent(rect.Attr("t")) ?? 0, Units.Percent(rect.Attr("r")) ?? 0, Units.Percent(rect.Attr("b")) ?? 0);
}
