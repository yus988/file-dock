using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Text;

namespace FileDock.Office.Drawings;

/// <summary>影。形を Transform で変えて（倒れた影・縮めた影）ずらす。Blur はぼかしの半径。</summary>
internal sealed record ShadowEffect(Color Color, Vector Offset, double Blur, Matrix Transform);

/// <summary>DrawingML の効果（effectLst）: 影・反射・光彩・縁のぼかし・内側の影。</summary>
internal static class EffectReader
{
    /// <summary>外側の影。bounds は図形の範囲（縮めるときの基準点を決める）。rotation は図形の回転（影の向きは、ふつう図形と一緒に回さない）。</summary>
    public static ShadowEffect? Shadow(XElement? effects, DrawingScope scope, Rect bounds, Color? placeholder, double rotation = 0, string name = "outerShdw")
    {
        if (effects?.Child(name) is not { } shadow || scope.Color(shadow, placeholder) is not { A: > 0 } color) return null;
        double blur = Math.Clamp(Units.Emu(shadow.Attr("blurRad")), 0, 2000), distance = Math.Clamp(Units.Emu(shadow.Attr("dist")), 0, 5000);
        var angle = Units.Angle(shadow.Attr("dir"));
        if (shadow.Attr("rotWithShape") is "0" or "false") angle -= rotation;
        angle *= Math.PI / 180;
        double sx = Scale("sx"), sy = Scale("sy"), kx = Units.Angle(shadow.Attr("kx")), ky = Units.Angle(shadow.Attr("ky"));
        var matrix = Matrix.Identity;
        if (sx != 1 || sy != 1 || kx != 0 || ky != 0)
        {
            var align = shadow.Attr("algn") ?? "b";
            double x = align.EndsWith('l') ? bounds.Left : align.EndsWith('r') && align != "ctr" ? bounds.Right : bounds.X + bounds.Width / 2;
            double y = align.StartsWith('t') ? bounds.Top : align.StartsWith('b') ? bounds.Bottom : bounds.Y + bounds.Height / 2;
            matrix.Translate(-x, -y);
            matrix.Scale(sx, sy);
            if (Math.Abs(kx) < 89 && Math.Abs(ky) < 89) matrix.Skew(kx, ky);
            matrix.Translate(x, y);
        }
        else if (distance < 0.1 && blur < 0.1)
        {
            return null;
        }
        return new ShadowEffect(color, new Vector(Math.Cos(angle) * distance, Math.Sin(angle) * distance), blur, matrix);

        double Scale(string attribute) => Math.Clamp(Units.Percent(shadow.Attr(attribute)) ?? 1, -10, 10);
    }

    public static ReflectionStyle? Reflection(XElement? effects)
    {
        // 下に映るものだけ（ほかの向きの反射は、画面の用意した型には無い）
        if (effects?.Child("reflection") is not { } reflection) return null;
        var result = new ReflectionStyle(
            Part("stA", 1), Part("endA", 0), Part("stPos", 0), Part("endPos", 1), Math.Clamp(Units.Emu(reflection.Attr("dist")), 0, 2000));
        return result.StartAlpha > 0.01 && result.EndPosition > result.StartPosition ? result : null;

        double Part(string name, double fallback) => Math.Clamp(Units.Percent(reflection.Attr(name)) ?? fallback, 0, 1);
    }

    /// <summary>content（下端が bottom、高さ height）の、下に映った姿を描く。</summary>
    public static void PaintReflection(DrawingContext dc, ReflectionStyle reflection, double bottom, double height, Action content)
    {
        if (height < 0.1) return;
        dc.PushTransform(new MatrixTransform(1, 0, 0, -1, 0, 2 * bottom + reflection.Distance));
        var mask = new LinearGradientBrush(
            Color.FromArgb((byte)Math.Round(reflection.StartAlpha * 255), 0, 0, 0), Color.FromArgb((byte)Math.Round(reflection.EndAlpha * 255), 0, 0, 0),
            new Point(0, bottom - reflection.StartPosition * height), new Point(0, bottom - reflection.EndPosition * height)) { MappingMode = BrushMappingMode.Absolute };
        mask.Freeze();
        dc.PushOpacityMask(mask);
        content();
        dc.Pop();
        dc.Pop();
    }

    // ---- ぼかし ----

    // 広がりは正規分布にする（値は、その等分点の位置。外側から順に重ねる）
    private static readonly double[] Steps = [1.73, 1.15, 0.81, 0.55, 0.32, 0.105, -0.105, -0.32, -0.55, -0.81, -1.15, -1.73];

    /// <summary>
    /// 縁をぼかした形。内側から外側まで少しずつ大きさを変えた形を薄く重ねて近づける（ベクターのまま拡大できるように、画像の効果は使わない）。
    /// </summary>
    public static void PaintBlurred(DrawingContext dc, Geometry geometry, Color color, double blur)
    {
        if (blur < 0.5)
        {
            dc.DrawGeometry(ColorReader.Brush(color), null, geometry);
            return;
        }
        PaintLayers(dc, color, Steps.Length, i => Resize(geometry, blur * 0.45 * Steps[i]));
    }

    /// <summary>重なりの全部で color の濃さになるように、形を count 枚重ねる。</summary>
    public static void PaintLayers(DrawingContext dc, Color color, int count, Func<int, Geometry> layer)
    {
        var total = color.A / 255.0;
        for (var i = 0; i < count; i++)
        {
            var alpha = total / count / (1 - total * i / count);
            dc.DrawGeometry(ColorReader.Brush(Color.FromArgb((byte)Math.Clamp(Math.Round(255 * alpha), 1, 255), color.R, color.G, color.B)), null, layer(i));
        }
    }

    /// <summary>縁を外へ amount だけ広げた形（負なら縮める）。</summary>
    public static Geometry Resize(Geometry geometry, double amount)
    {
        if (Math.Abs(amount) < 0.05) return geometry;
        var edge = geometry.GetWidenedPathGeometry(new Pen(Brushes.Black, Math.Abs(amount) * 2) { LineJoin = PenLineJoin.Round }, 0.2, ToleranceType.Absolute);
        return Geometry.Combine(geometry, edge, amount > 0 ? GeometryCombineMode.Union : GeometryCombineMode.Exclude, null, 0.2, ToleranceType.Absolute);
    }

    public static Geometry Transformed(Geometry geometry, Matrix matrix)
    {
        if (matrix.IsIdentity) return geometry;
        var copy = geometry.CloneCurrentValue();
        copy.Transform = new MatrixTransform(matrix);
        return copy.GetFlattenedPathGeometry(0.1, ToleranceType.Absolute);
    }
}
