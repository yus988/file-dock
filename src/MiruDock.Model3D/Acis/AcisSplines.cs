namespace MiruDock.Model3D.Acis;

/// <summary>B スプラインの曲線。節点の重複度は端も含めた全部（端は次数 + 1）。Weights が null なら有理でない。</summary>
internal sealed record SplineCurve(int Degree, double[] Knots, int[] Multiplicities, Vec3[] Points, double[]? Weights)
{
    public Vec3 Evaluate(double t) => SplineMath.Curve(Degree, SplineMath.Expand(Knots, Multiplicities), i => (Points[i], Weights?[i] ?? 1), Points.Length, t);
}

/// <summary>B スプラインの曲面。Points は u が先に変わる並び（[v * CountU + u]）。</summary>
internal sealed record SplineSurface(int DegreeU, int DegreeV, double[] KnotsU, int[] MultiplicitiesU, double[] KnotsV, int[] MultiplicitiesV,
    int CountU, int CountV, Vec3[] Points, double[]? Weights)
{
    public Vec3 Evaluate(double u, double v)
    {
        var ku = SplineMath.Expand(KnotsU, MultiplicitiesU);
        var row = new (Vec3 P, double W)[CountV];
        for (var j = 0; j < CountV; j++)
        {
            var start = j * CountU;
            row[j] = SplineMath.Homogeneous(DegreeU, ku, i => (Points[start + i], Weights?[start + i] ?? 1), CountU, u);
        }
        var (p, w) = SplineMath.HomogeneousRaw(DegreeV, SplineMath.Expand(KnotsV, MultiplicitiesV), i => row[i], CountV, v);
        return p * (1 / w);
    }
}

/// <summary>B スプラインの点を求める（de Boor）。確かめと、曲面の範囲を決めるために使う。</summary>
internal static class SplineMath
{
    public static double[] Expand(double[] knots, int[] multiplicities)
    {
        var list = new List<double>();
        for (var i = 0; i < knots.Length; i++)
        {
            for (var k = 0; k < multiplicities[i]; k++) list.Add(knots[i]);
        }
        return [.. list];
    }

    public static Vec3 Curve(int degree, double[] knots, Func<int, (Vec3 P, double W)> control, int count, double t)
    {
        var (p, w) = Homogeneous(degree, knots, control, count, t);
        return p * (1 / w);
    }

    /// <summary>重みを掛けていない制御点から、同次座標（重みを掛けた点と重み）を求める。</summary>
    public static (Vec3 P, double W) Homogeneous(int degree, double[] knots, Func<int, (Vec3 P, double W)> control, int count, double t)
        => HomogeneousRaw(degree, knots, i =>
        {
            var (p, w) = control(i);
            return (p * w, w);
        }, count, t);

    public static (Vec3 P, double W) HomogeneousRaw(int degree, double[] knots, Func<int, (Vec3 P, double W)> control, int count, double t)
    {
        t = Math.Clamp(t, knots[degree], knots[count]);
        var span = degree;
        while (span < count - 1 && t >= knots[span + 1]) span++;
        var d = new (Vec3 P, double W)[degree + 1];
        for (var j = 0; j <= degree; j++) d[j] = control(span - degree + j);
        for (var r = 1; r <= degree; r++)
        {
            for (var j = degree; j >= r; j--)
            {
                var lo = knots[span - degree + j];
                var hi = knots[span + 1 + j - r];
                var a = hi > lo ? (t - lo) / (hi - lo) : 0;
                d[j] = (d[j - 1].P * (1 - a) + d[j].P * a, d[j - 1].W * (1 - a) + d[j].W * a);
            }
        }
        return d[degree];
    }
}

/// <summary>
/// 曲線・曲面の定義（{ 種類の名前 … }）から、B スプラインの近似（nubs・nurbs）を取り出す。
/// 角の丸め・押し出し・交線などの種類ごとの作り方は読まず、どの種類にも添えられている近似だけを使う。
/// </summary>
internal static class AcisSplines
{
    private const int MaxControlPoints = 4_000_000;

    public static SplineCurve? FindCurve(AcisFile file, List<AcisToken> tokens, int from = 0)
        => Find(file, tokens, from, 0, static (t, i) => TryCurve(t, i));

    public static SplineSurface? FindSurface(AcisFile file, List<AcisToken> tokens, int from = 0)
        => Find(file, tokens, from, 0, static (t, i) => TrySurface(t, i), last: true);

    private static T? Find<T>(AcisFile file, List<AcisToken> tokens, int from, int nested, Func<List<AcisToken>, int, T?> parse, bool last = false)
        where T : class
    {
        var depth = 0;
        T? result = null;
        for (var i = from; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == AcisTokenKind.Begin)
            {
                depth++;
                // { ref 番号 }: 前に出てきた定義を使う
                if (depth == 1 && i + 2 < tokens.Count && tokens[i + 1] is { Kind: AcisTokenKind.Name, Text: "ref" } && nested < 4)
                    return Find(file, file.ReadSubtype(tokens[i + 2].Integer), 0, nested + 1, parse, last);
                continue;
            }
            if (token.Kind == AcisTokenKind.End)
            {
                if (--depth <= 0) break;
                continue;
            }
            if (depth != 1 || token is not { Kind: AcisTokenKind.Name, Text: "nubs" or "nurbs" }) continue;
            if (parse(tokens, i) is not { } found) continue;
            result = found;
            if (!last) break;
        }
        return result;
    }

    private static SplineCurve? TryCurve(List<AcisToken> t, int i)
    {
        var rational = t[i++].Text == "nurbs";
        if (!Integer(t, ref i, out var degree) || degree is < 1 or > 60) return null;
        // 開閉の印（nurbs は、その前に有理の印が付く版がある）
        if (!Enumerations(t, ref i, 1, 2)) return null;
        if (!Integer(t, ref i, out var knotCount) || !Knots(t, ref i, knotCount, out var knots, out var mult)) return null;
        var count = mult.Sum() - degree + 1;
        if (count < degree + 1 || count > MaxControlPoints || !Points(t, ref i, count, rational, out var points, out var weights)) return null;
        mult[0]++;
        mult[^1]++;
        return new SplineCurve(degree, knots, mult, points, weights);
    }

    private static SplineSurface? TrySurface(List<AcisToken> t, int i)
    {
        var rational = t[i++].Text == "nurbs";
        if (!Integer(t, ref i, out var du) || !Integer(t, ref i, out var dv) || du is < 1 or > 60 || dv is < 1 or > 60) return null;
        if (!Enumerations(t, ref i, 4, 5)) return null;
        if (!Integer(t, ref i, out var nu) || !Integer(t, ref i, out var nv)) return null;
        if (!Knots(t, ref i, nu, out var ku, out var mu) || !Knots(t, ref i, nv, out var kv, out var mv)) return null;
        long cu = mu.Sum() - du + 1, cv = mv.Sum() - dv + 1;
        if (cu < du + 1 || cv < dv + 1 || cu * cv > MaxControlPoints || !Points(t, ref i, (int)(cu * cv), rational, out var points, out var weights)) return null;
        mu[0]++;
        mu[^1]++;
        mv[0]++;
        mv[^1]++;
        return new SplineSurface(du, dv, ku, mu, kv, mv, (int)cu, (int)cv, points, weights);
    }

    private static bool Integer(List<AcisToken> t, ref int i, out int value)
    {
        value = 0;
        if (i >= t.Count || t[i].Kind != AcisTokenKind.Integer || t[i].Integer is < 0 or > int.MaxValue) return false;
        value = (int)t[i++].Integer;
        return true;
    }

    private static bool Enumerations(List<AcisToken> t, ref int i, int min, int max)
    {
        var n = 0;
        while (i < t.Count && n < max && t[i].Kind is AcisTokenKind.Enumeration or AcisTokenKind.Name)
        {
            i++;
            n++;
        }
        return n >= min;
    }

    private static bool Knots(List<AcisToken> t, ref int i, int count, out double[] knots, out int[] multiplicities)
    {
        knots = [];
        multiplicities = [];
        if (count < 2 || i + count * 2L > t.Count) return false;
        knots = new double[count];
        multiplicities = new int[count];
        for (var k = 0; k < count; k++)
        {
            if (t[i].Kind != AcisTokenKind.Double || t[i + 1].Kind != AcisTokenKind.Integer || t[i + 1].Integer is < 1 or > 100) return false;
            knots[k] = t[i].X;
            multiplicities[k] = (int)t[i + 1].Integer;
            if (k > 0 && !(knots[k] > knots[k - 1])) return false;
            i += 2;
        }
        return true;
    }

    private static bool Points(List<AcisToken> t, ref int i, int count, bool rational, out Vec3[] points, out double[]? weights)
    {
        points = [];
        weights = null;
        var stride = rational ? 4 : 3;
        if (i + (long)count * stride > t.Count) return false;
        points = new Vec3[count];
        weights = rational ? new double[count] : null;
        for (var k = 0; k < count; k++)
        {
            for (var c = 0; c < stride; c++)
            {
                if (t[i + c].Kind != AcisTokenKind.Double) return false;
            }
            points[k] = new Vec3(t[i].X, t[i + 1].X, t[i + 2].X);
            if (weights is not null)
            {
                weights[k] = t[i + 3].X;
                if (!(weights[k] > 0)) return false;
            }
            if (!points[k].IsFinite) return false;
            i += stride;
        }
        return true;
    }
}
