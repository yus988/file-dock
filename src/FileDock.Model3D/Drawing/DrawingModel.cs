namespace FileDock.Model3D.Drawing;

/// <summary>図面の上の点（Y が上）。</summary>
public readonly record struct Point2(double X, double Y)
{
    /// <summary>描ける大きさの値か（無限大・NaN のほか、壊れたファイルの桁違いに大きな値も除く）。</summary>
    public bool IsFinite => Math.Abs(X) < 1e15 && Math.Abs(Y) < 1e15;
    public static Point2 operator +(Point2 a, Point2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Point2 operator -(Point2 a, Point2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Point2 operator *(Point2 a, double k) => new(a.X * k, a.Y * k);
    public double DistanceTo(Point2 b) => Math.Sqrt((X - b.X) * (X - b.X) + (Y - b.Y) * (Y - b.Y));
}

/// <summary>図形が入る四角。空なら IsEmpty。</summary>
public readonly record struct DrawingBounds(double MinX, double MinY, double MaxX, double MaxY)
{
    public static DrawingBounds Empty { get; } = new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    public bool IsEmpty => !(MinX <= MaxX && MinY <= MaxY);
    public double Width => IsEmpty ? 0 : MaxX - MinX;
    public double Height => IsEmpty ? 0 : MaxY - MinY;
    public Point2 Center => IsEmpty ? default : new((MinX + MaxX) / 2, (MinY + MaxY) / 2);

    public DrawingBounds Include(Point2 p) => new(Math.Min(MinX, p.X), Math.Min(MinY, p.Y), Math.Max(MaxX, p.X), Math.Max(MaxY, p.Y));

    public DrawingBounds Union(DrawingBounds b) => new(Math.Min(MinX, b.MinX), Math.Min(MinY, b.MinY), Math.Max(MaxX, b.MaxX), Math.Max(MaxY, b.MaxY));
}

/// <summary>色。Foreground は地の色に合わせた文字の色（DXF の 7 番。白地なら黒、黒地なら白）。</summary>
public readonly record struct DrawingColor(int Rgb)
{
    public static DrawingColor Foreground { get; } = new(-1);
    public bool IsForeground => Rgb < 0;
}

/// <summary>線の引き方。Dash は破線の長さ（図面の単位。正 = 線・負 = 空き・0 = 点）、Width は図面の単位の太さ（0 = 細線）。</summary>
public sealed record StrokeStyle(DrawingColor Color, string DashKey, double Width)
{
    public IReadOnlyList<double> Dash { get; init; } = [];

    public bool Equals(StrokeStyle? other) => other is not null && Color == other.Color && DashKey == other.DashKey && Width.Equals(other.Width);

    public override int GetHashCode() => HashCode.Combine(Color, DashKey, Width);
}

public enum PathOp : byte
{
    /// <summary>点 1 つ: ここから新しい線。</summary>
    Move,
    /// <summary>点 1 つ: 直線。</summary>
    Line,
    /// <summary>点 3 つ: 3 次ベジエ（円弧・楕円・スプラインもこれにする。どんな変換を掛けても形が正しい）。</summary>
    Cubic,
    /// <summary>点なし: 始点へ閉じる。</summary>
    Close,
}

/// <summary>線の集まり（まとめて描く単位）。</summary>
public sealed class DrawingPath
{
    private readonly List<PathOp> _ops = [];
    private readonly List<Point2> _points = [];

    public IReadOnlyList<PathOp> Ops => _ops;
    public IReadOnlyList<Point2> Points => _points;
    public DrawingBounds Bounds { get; private set; } = DrawingBounds.Empty;

    public void Move(Point2 p)
    {
        _ops.Add(PathOp.Move);
        _points.Add(p);
        Bounds = Bounds.Include(p);
    }

    public void Line(Point2 p)
    {
        _ops.Add(PathOp.Line);
        _points.Add(p);
        Bounds = Bounds.Include(p);
    }

    public void Cubic(Point2 c1, Point2 c2, Point2 p)
    {
        var from = _points[^1];
        _ops.Add(PathOp.Cubic);
        _points.Add(c1);
        _points.Add(c2);
        _points.Add(p);
        var bounds = Bounds.Include(p);
        foreach (var t in Extrema(from.X, c1.X, c2.X, p.X).Concat(Extrema(from.Y, c1.Y, c2.Y, p.Y)))
            bounds = bounds.Include(At(from, c1, c2, p, t));
        Bounds = bounds;
    }

    public void Close() => _ops.Add(PathOp.Close);

    public static Point2 At(Point2 a, Point2 b, Point2 c, Point2 d, double t)
    {
        var u = 1 - t;
        return a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);
    }

    /// <summary>1 つの座標が端になる位置（0〜1 の内側）。</summary>
    private static IEnumerable<double> Extrema(double a, double b, double c, double d)
    {
        // 制御点が端の間に収まっていれば、端が最大・最小
        if (Math.Min(b, c) >= Math.Min(a, d) && Math.Max(b, c) <= Math.Max(a, d)) yield break;
        var qa = d - 3 * c + 3 * b - a;
        var qb = 2 * (c - 2 * b + a);
        var qc = b - a;
        if (Math.Abs(qa) < 1e-12 * (Math.Abs(qb) + Math.Abs(qc)))
        {
            if (qb != 0 && -qc / qb is > 0 and < 1 and var t) yield return t;
            yield break;
        }
        var disc = qb * qb - 4 * qa * qc;
        if (disc < 0) yield break;
        var root = Math.Sqrt(disc);
        if ((-qb + root) / (2 * qa) is > 0 and < 1 and var t1) yield return t1;
        if ((-qb - root) / (2 * qa) is > 0 and < 1 and var t2) yield return t2;
    }
}

/// <summary>塗り（ハッチング・SOLID）。Translucent は模様のハッチング（範囲が分かるように薄く塗る）。</summary>
public sealed record DrawingFill(DrawingColor Color, bool Translucent, DrawingPath Path);

public enum TextHAlign
{
    Left,
    Center,
    Right,
}

public enum TextVAlign
{
    Baseline,
    Bottom,
    Middle,
    Top,
}

/// <summary>
/// 文字。Transform は「基準点が原点・X が書字の向き・Y が上」の座標から図面の座標へ（長さは図面の単位）。
/// Height は大文字の高さ。FitWidth が正なら 1 行の幅をその長さに合わせる。WrapWidth が正なら折り返す。
/// </summary>
public sealed record DrawingText(string Text, Affine2 Transform, double Height, DrawingColor Color)
{
    public double WidthFactor { get; init; } = 1;
    public double Oblique { get; init; }
    public TextHAlign HAlign { get; init; }
    public TextVAlign VAlign { get; init; }
    public double FitWidth { get; init; }

    /// <summary>FitWidth に合わせるとき、高さも同じ割合で変えるか（DXF の「両端揃え」。false は「フィット」で幅だけ）。</summary>
    public bool FitKeepsRatio { get; init; }

    /// <summary>複数行の中での行の寄せ（null なら HAlign と同じ。基準点の位置は HAlign のまま）。</summary>
    public TextHAlign? LineAlign { get; init; }
    public double WrapWidth { get; init; }
    public double LineSpacing { get; init; } = 1;
}

public sealed record DrawingPoint(Point2 Position, DrawingColor Color);

/// <summary>読み込んだ図面（2 次元の図形）。</summary>
public sealed class DrawingModel
{
    public required IReadOnlyList<(StrokeStyle Style, IReadOnlyList<DrawingPath> Paths)> Strokes { get; init; }
    public required IReadOnlyList<DrawingFill> Fills { get; init; }
    public required IReadOnlyList<DrawingText> Texts { get; init; }
    public required IReadOnlyList<DrawingPoint> Points { get; init; }
    /// <summary>全体が入る四角。文字は、書体が決まる前のおおよその大きさ。</summary>
    public required DrawingBounds Bounds { get; init; }

    /// <summary>線・塗り・点だけが入る四角（文字を除く。無ければ空）。</summary>
    public required DrawingBounds ShapeBounds { get; init; }

    /// <summary>描いた図形の数（ブロックの中身は、置いた回数だけ数える）。</summary>
    public required int EntityCount { get; init; }

    /// <summary>長さの単位（"mm" など）。ファイルに指定が無ければ null。</summary>
    public required string? Unit { get; init; }

    /// <summary>表示していない種類と数（3DSOLID など）。</summary>
    public required IReadOnlyDictionary<string, int> Skipped { get; init; }

    /// <summary>大きすぎて途中までしか入れていないか。</summary>
    public required bool Truncated { get; init; }

    /// <summary>ファイルが途中で切れている・壊れているため、そこまでを読んだか。</summary>
    public required bool Damaged { get; init; }
}

/// <summary>平面の変換: X' = A x + C y + E、Y' = B x + D y + F。</summary>
public readonly record struct Affine2(double A, double B, double C, double D, double E, double F)
{
    public static Affine2 Identity { get; } = new(1, 0, 0, 1, 0, 0);

    public Point2 Apply(Point2 p) => new(A * p.X + C * p.Y + E, B * p.X + D * p.Y + F);

    public Point2 Direction(double x, double y) => new(A * x + C * y, B * x + D * y);

    /// <summary>長さの倍率（面積の比の平方根）。</summary>
    public double Scale => Math.Sqrt(Math.Abs(A * D - B * C));

    /// <summary>先に inner、次にこれを掛ける。</summary>
    public Affine2 Compose(Affine2 inner)
    {
        var x = Direction(inner.A, inner.B);
        var y = Direction(inner.C, inner.D);
        var o = Apply(new Point2(inner.E, inner.F));
        return new Affine2(x.X, x.Y, y.X, y.Y, o.X, o.Y);
    }
}

internal readonly record struct Point3(double X, double Y, double Z)
{
    public static Point3 operator +(Point3 a, Point3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3 operator -(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3 operator *(Point3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Point3 Normalized => Length is > 0 and var n ? this * (1 / n) : new Point3(0, 0, 1);
    public static Point3 Cross(Point3 a, Point3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public Point2 Flat => new(X, Y);
}

/// <summary>空間の変換（X・Y・Z の軸の行き先と原点）。図形は最後に真上から見て平面にする（Z を捨てる）。</summary>
internal readonly record struct Transform3(Point3 X, Point3 Y, Point3 Z, Point3 O)
{
    public static Transform3 Identity { get; } = new(new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), default);

    public Point3 Direction(Point3 p) => X * p.X + Y * p.Y + Z * p.Z;

    public Point3 Apply(Point3 p) => Direction(p) + O;

    /// <summary>先に inner、次にこれを掛ける。</summary>
    public Transform3 Compose(Transform3 inner) => new(Direction(inner.X), Direction(inner.Y), Direction(inner.Z), Apply(inner.O));

    public static Transform3 Translate(Point3 p) => Identity with { O = p };

    public static Transform3 Scale(double x, double y, double z) => new(new(x, 0, 0), new(0, y, 0), new(0, 0, z), default);

    public static Transform3 RotateZ(double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        return new(new(cos, sin, 0), new(-sin, cos, 0), new(0, 0, 1), default);
    }

    /// <summary>
    /// DXF の OCS（押し出し方向 normal の図形が持つ座標）から世界の座標へ。軸の決め方は DXF の仕様の「任意の軸」。
    /// 押し出し方向が (0, 0, -1) の図形（裏から描いたもの）は左右が逆になる。
    /// </summary>
    public static Transform3 FromExtrusion(Point3 normal)
    {
        var n = normal.Normalized;
        if (n is { X: 0, Y: 0, Z: 1 }) return Identity;
        var world = Math.Abs(n.X) < 1.0 / 64 && Math.Abs(n.Y) < 1.0 / 64 ? new Point3(0, 1, 0) : new Point3(0, 0, 1);
        var x = Point3.Cross(world, n).Normalized;
        return new(x, Point3.Cross(n, x).Normalized, n, default);
    }

    /// <summary>高さ z の面の上の座標から、真上から見た平面へ。</summary>
    public Affine2 Plane(double z)
    {
        var o = Apply(new Point3(0, 0, z));
        return new Affine2(X.X, X.Y, Y.X, Y.Y, o.X, o.Y);
    }
}
