namespace FileDock.Model3D.Drawing;

/// <summary>始点からつながる線（ベジエと直線）。向きを逆にできる（ハッチングの境界は、辺の向きがそろっていないことがある）。</summary>
internal sealed class Curve
{
    private readonly List<(bool Cubic, Point2 C1, Point2 C2, Point2 End)> _segments = [];

    public Curve(Point2 start) => Start = start;

    public Point2 Start { get; }
    public Point2 End => _segments.Count == 0 ? Start : _segments[^1].End;
    public int Count => _segments.Count;

    public void Line(Point2 p) => _segments.Add((false, default, default, p));

    public void Cubic(Point2 c1, Point2 c2, Point2 p) => _segments.Add((true, c1, c2, p));

    /// <summary>ほかの線の辺をそのまま続ける（始点は見ない）。</summary>
    public void Append(Curve other) => _segments.AddRange(other._segments);

    public Curve Reversed()
    {
        var result = new Curve(End);
        for (var i = _segments.Count - 1; i >= 0; i--)
        {
            var s = _segments[i];
            var to = i == 0 ? Start : _segments[i - 1].End;
            if (s.Cubic) result.Cubic(s.C2, s.C1, to);
            else result.Line(to);
        }
        return result;
    }

    public bool IsFinite => Start.IsFinite && _segments.TrueForAll(s => s.End.IsFinite && s.C1.IsFinite && s.C2.IsFinite);

    /// <summary>変換して path に足す。join なら今の点から続ける（離れていれば直線でつなぐ）。</summary>
    public void AddTo(DrawingPath path, Affine2 t, bool join = false)
    {
        if (!join) path.Move(t.Apply(Start));
        else if (path.Points[^1].DistanceTo(t.Apply(Start)) > 0) path.Line(t.Apply(Start));
        foreach (var s in _segments)
        {
            if (s.Cubic) path.Cubic(t.Apply(s.C1), t.Apply(s.C2), t.Apply(s.End));
            else path.Line(t.Apply(s.End));
        }
    }

    /// <summary>楕円の弧（軸 u・v。円は同じ長さで直交する u・v）。角度は u から v の向きへのラジアン。sweep は負なら逆回り。</summary>
    public static Curve Arc(Point2 center, Point2 u, Point2 v, double start, double sweep)
    {
        sweep = Math.Clamp(sweep, -2 * Math.PI, 2 * Math.PI);
        Point2 At(double a) => center + u * Math.Cos(a) + v * Math.Sin(a);
        Point2 Tangent(double a) => v * Math.Cos(a) - u * Math.Sin(a);
        var curve = new Curve(At(start));
        // 45° ごとのベジエなら、円との差は半径の 0.0004% ほど
        var n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 4) - 1e-9));
        var step = sweep / n;
        var k = 4.0 / 3 * Math.Tan(step / 4);
        for (var i = 0; i < n; i++)
        {
            var a = start + step * i;
            var b = a + step;
            curve.Cubic(At(a) + Tangent(a) * k, At(b) - Tangent(b) * k, At(b));
        }
        return curve;
    }

    public static Curve Circle(Point2 center, double radius, double start = 0, double sweep = 2 * Math.PI)
        => Arc(center, new Point2(radius, 0), new Point2(0, radius), start, sweep);

    /// <summary>ポリラインの膨らみ（bulge = 円弧の角度の 1/4 の正接。正なら反時計回り）のある 1 辺を足す。</summary>
    public void Bulge(Point2 to, double bulge)
    {
        var from = End;
        var chord = to - from;
        var length = from.DistanceTo(to);
        if (!double.IsFinite(bulge) || Math.Abs(bulge) < 1e-9 || length == 0)
        {
            Line(to);
            return;
        }
        // 中心は弦の中点から、弦に垂直に (1 - b²) / 4b 倍だけ離れた所
        var h = (1 - bulge * bulge) / (4 * bulge);
        var center = from + chord * 0.5 + new Point2(-chord.Y, chord.X) * h;
        var r = from - center;
        var arc = Arc(center, r, new Point2(-r.Y, r.X), 0, 4 * Math.Atan(bulge));
        _segments.AddRange(arc._segments);
        // 端の丸めの誤差を残さない
        var last = _segments[^1];
        _segments[^1] = last with { End = to };
    }

    /// <summary>
    /// B スプライン（weights があれば有理）。節点の区間ごとに両端の位置と接線を取ってベジエにする（3 次で重みが無ければ正確）。
    /// 形が読めなければ null。
    /// </summary>
    public static Curve? Spline(int degree, IReadOnlyList<double> knots, IReadOnlyList<Point2> control, IReadOnlyList<double>? weights)
    {
        var n = control.Count;
        if (degree < 1 || degree > 25 || n < degree + 1 || knots.Count < n + degree + 1) return null;
        for (var i = 1; i < knots.Count; i++)
        {
            if (!(knots[i] >= knots[i - 1])) return null;
        }
        // 重みを掛けた座標（x w, y w, w）
        var p = new (double X, double Y, double W)[n];
        for (var i = 0; i < n; i++)
        {
            var w = weights is not null && i < weights.Count && weights[i] > 0 ? weights[i] : 1;
            p[i] = (control[i].X * w, control[i].Y * w, w);
        }
        var rational = p.Any(q => q.W != p[0].W);
        var parts = degree <= 3 && !rational ? 1 : 4;
        Curve? curve = null;
        for (var span = degree; span < n; span++)
        {
            var a = knots[span];
            var b = knots[span + 1];
            if (!(b > a)) continue;
            for (var i = 0; i < parts; i++)
            {
                var u0 = a + (b - a) * i / parts;
                var u1 = i == parts - 1 ? b : a + (b - a) * (i + 1) / parts;
                var (p0, d0) = Evaluate(p, knots, degree, span, u0);
                var (p1, d1) = Evaluate(p, knots, degree, span, u1);
                curve ??= new Curve(p0);
                var k = (u1 - u0) / 3;
                curve.Cubic(p0 + d0 * k, p1 - d1 * k, p1);
            }
        }
        return curve;
    }

    /// <summary>節点の区間 span の多項式の、u での位置と微分（de Boor の方法。最後の段の 2 点の差が微分になる）。</summary>
    private static (Point2 Position, Point2 Derivative) Evaluate((double X, double Y, double W)[] p, IReadOnlyList<double> t, int degree, int span, double u)
    {
        Span<(double X, double Y, double W)> d = stackalloc (double, double, double)[degree + 1];
        for (var j = 0; j <= degree; j++) d[j] = p[span - degree + j];
        for (var r = 1; r < degree; r++)
        {
            for (var j = degree; j >= r; j--) d[j] = Mix(d[j - 1], d[j], Ratio(t, span - degree + j, span + 1 + j - r, u));
        }
        var (a, b) = (d[degree - 1], d[degree]);
        var width = t[span + 1] - t[span];
        var q = Mix(a, b, Ratio(t, span, span + 1, u));
        var s = degree / width;
        var (dx, dy, dw) = ((b.X - a.X) * s, (b.Y - a.Y) * s, (b.W - a.W) * s);
        var position = new Point2(q.X / q.W, q.Y / q.W);
        return (position, new Point2((dx - dw * position.X) / q.W, (dy - dw * position.Y) / q.W));

        static double Ratio(IReadOnlyList<double> t, int lo, int hi, double u) => t[hi] > t[lo] ? (u - t[lo]) / (t[hi] - t[lo]) : 0;

        static (double X, double Y, double W) Mix((double X, double Y, double W) a, (double X, double Y, double W) b, double k)
            => (a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.W + (b.W - a.W) * k);
    }

    /// <summary>点を滑らかに通る線（スプラインが制御点を持たず、通過点だけのとき）。</summary>
    public static Curve Through(IReadOnlyList<Point2> points, bool closed)
    {
        var curve = new Curve(points[0]);
        var n = points.Count;
        if (n == 2)
        {
            curve.Line(points[1]);
            return curve;
        }
        Point2 At(int i) => closed ? points[((i % n) + n) % n] : points[Math.Clamp(i, 0, n - 1)];
        for (var i = 0; i < (closed ? n : n - 1); i++)
        {
            var (a, b) = (At(i), At(i + 1));
            curve.Cubic(a + (b - At(i - 1)) * (1.0 / 6), b - (At(i + 2) - a) * (1.0 / 6), b);
        }
        return curve;
    }
}
