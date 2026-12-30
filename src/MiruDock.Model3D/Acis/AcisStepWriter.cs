using System.Globalization;
using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.Acis;

/// <summary>
/// ACIS・ASM のボディを STEP の実体に直す。面・辺・頂点のつながりと、平面・円筒・円錐・球・トーラス・B スプラインの式をそのまま写す。
/// 三角形への分割と、筒の継ぎ目などの手直しは STEP の変換プログラム（Open CASCADE）に任せる。
/// </summary>
internal sealed class AcisStepWriter(AcisFile file, StepText step, CancellationToken ct)
{
    private readonly Dictionary<long, int> _points = [];
    private readonly Dictionary<long, int> _vertices = [];
    private readonly Dictionary<long, int> _curves = [];
    private readonly Dictionary<long, (int Id, bool Reversed)> _edges = [];
    private readonly Dictionary<long, (int Id, bool Inward)?> _surfaces = [];
    private readonly double _mm = file.MillimetersPerUnit;

    /// <summary>書けなかった面の数（曲面の近似が無いなど）。</summary>
    public int SkippedFaces { get; private set; }

    public int WrittenFaces { get; private set; }

    /// <summary>今の形にあるボディの記録の番号（先頭から順）。</summary>
    public static IEnumerable<int> Bodies(AcisFile file)
    {
        for (var i = 0; i < file.ActiveCount; i++)
        {
            if (file.NameOf(i) == "body") yield return i;
        }
    }

    /// <summary>ボディに付いている目印の番号（.f3d の設計データがボディを指すのに使う）。無ければ -1。</summary>
    public static long KeyOf(AcisFile file, int body)
        => file.Read(body) is { Count: > 1 } t && t[1].Kind == AcisTokenKind.Integer ? t[1].Integer : -1;

    /// <summary>ボディの置き場所（回転・拡大・移動）。mm。</summary>
    public Placement PlacementOf(int body)
    {
        var refs = References(file.Read(body));
        // body: 属性・（予備）・lump・wire・transform
        return refs.Count >= 5 && file.NameOf((int)refs[4]) == "transform" ? ReadTransform((int)refs[4]) : Placement.Identity;
    }

    private Placement ReadTransform(int index)
    {
        var t = file.Read(index);
        var v = t.Where(x => x.Kind is AcisTokenKind.Vector or AcisTokenKind.Point).Select(x => x.Vector).ToArray();
        if (v.Length < 4) return Placement.Identity;
        var scale = t.FirstOrDefault(x => x.Kind == AcisTokenKind.Double).X;
        if (!(scale > 0)) scale = 1;
        // 行は x・y・z の軸の行き先
        return new Placement(v[0] * scale, v[1] * scale, v[2] * scale, v[3] * _mm);
    }

    /// <summary>ボディの面を書き、表示の項目（立体か、面の集まり）の番号を返す。面が無ければ空。</summary>
    /// <param name="colorOf">面の記録の番号 → 色（無ければ null）。色のある面は STEP の色も書く。</param>
    /// <param name="styled">色を付ける項目（STEP の番号と色）を足す先。</param>
    public List<int> WriteBody(int body, Func<int, ModelColor?>? colorOf, List<(int Item, ModelColor Color)> styled)
    {
        var items = new List<int>();
        var refs = References(file.Read(body));
        if (refs.Count < 4) return items;
        foreach (var lump in Chain(refs[2], "lump"))
        {
            // lump: 属性・（予備）・次の lump・shell・body
            var lumpRefs = References(file.Read(lump));
            if (lumpRefs.Count < 4) continue;
            foreach (var shell in Chain(lumpRefs[3], "shell"))
            {
                // shell: 属性・（予備）・次の shell・subshell・face・wire・lump
                var shellRefs = References(file.Read(shell));
                if (shellRefs.Count < 5) continue;
                var faces = new List<int>();
                var open = false;
                foreach (var face in Faces(shellRefs))
                {
                    ct.ThrowIfCancellationRequested();
                    var id = WriteFace(face, out var doubleSided);
                    if (id == 0)
                    {
                        SkippedFaces++;
                        open = true;
                        continue;
                    }
                    open |= doubleSided;
                    faces.Add(id);
                    WrittenFaces++;
                    if (colorOf?.Invoke(face) is { } color) styled.Add((id, color));
                }
                if (faces.Count == 0) continue;
                items.Add(open
                    ? step.Add($"SHELL_BASED_SURFACE_MODEL('',(#{step.Add($"OPEN_SHELL('',{StepText.List(faces)})")}))")
                    : step.Add($"MANIFOLD_SOLID_BREP('',#{step.Add($"CLOSED_SHELL('',{StepText.List(faces)})")})"));
            }
        }
        return items;
    }

    /// <summary>シェルの面。下位のシェル（subshell）に分けて持つ形もたどる。</summary>
    private IEnumerable<int> Faces(List<long> shellRefs)
    {
        foreach (var face in Chain(shellRefs[4], "face")) yield return face;
        var pending = new Stack<long>();
        var seen = new HashSet<long>();
        pending.Push(shellRefs[3]);
        while (pending.TryPop(out var sub))
        {
            if (file.NameOf((int)sub) != "subshell" || !seen.Add(sub)) continue;
            // subshell: 属性・（予備）・親・兄弟・子・face・wire
            var refs = References(file.Read((int)sub));
            if (refs.Count < 6) continue;
            pending.Push(refs[3]);
            pending.Push(refs[4]);
            foreach (var face in Chain(refs[5], "face")) yield return face;
        }
    }

    /// <summary>「次」でつながった同じ種類の記録をたどる（輪になっていたら止める）。</summary>
    private IEnumerable<int> Chain(long first, string type)
    {
        var seen = new HashSet<long>();
        for (var i = first; i >= 0 && i < file.ActiveCount && seen.Add(i);)
        {
            var name = file.NameOf((int)i);
            if (name != type && !name.EndsWith("-" + type, StringComparison.Ordinal)) yield break;
            yield return (int)i;
            var refs = References(file.Read((int)i));
            i = refs.Count > 2 ? refs[2] : -1;
        }
    }

    private static List<long> References(List<AcisToken> tokens)
    {
        var refs = new List<long>(8);
        foreach (var t in tokens)
        {
            if (t.Kind == AcisTokenKind.Reference) refs.Add(t.Integer);
        }
        return refs;
    }

    private int WriteFace(int face, out bool doubleSided)
    {
        // face: 属性・（予備）・次の face・loop・shell・subshell・surface、向き（真なら曲面の裏が表）、両面か
        var t = file.Read(face);
        var refs = References(t);
        doubleSided = false;
        if (refs.Count < 7) return 0;
        var flags = t.Where(x => x.Kind is AcisTokenKind.True or AcisTokenKind.False).Select(x => x.Kind == AcisTokenKind.True).ToArray();
        var reversed = flags.Length > 0 && flags[0];
        doubleSided = flags.Length > 1 && flags[1];
        if (WriteSurface(refs[6], refs[3]) is not { } surface) return 0;
        var bounds = new List<int>();
        foreach (var loop in Chain(refs[3], "loop"))
        {
            // loop: 属性・（予備）・次の loop・coedge・face
            var loopRefs = References(file.Read(loop));
            if (loopRefs.Count < 4) continue;
            if (WriteLoop(loopRefs[3]) is { } id) bounds.Add(step.Add($"FACE_BOUND('',#{id},.T.)"));
        }
        if (bounds.Count == 0)
        {
            // 端の無い面（球・トーラスの全体）。STEP は境界が 1 つは要るので、面の上の 1 点だけの境界にする
            if (NaturalVertex(refs[6]) is not { } vertex) return 0;
            bounds.Add(step.Add($"FACE_BOUND('',#{step.Add($"VERTEX_LOOP('',#{vertex})")},.T.)"));
        }
        var same = reversed == surface.Inward;
        return step.Add($"ADVANCED_FACE('',{StepText.List(bounds)},#{surface.Id},{(same ? ".T." : ".F.")})");
    }

    private int? NaturalVertex(long surface)
    {
        var name = file.NameOf((int)surface);
        var t = file.Read((int)surface);
        var origin = t.FirstOrDefault(x => x.Kind == AcisTokenKind.Point).Vector;
        var vectors = t.Where(x => x.Kind == AcisTokenKind.Vector).Select(x => x.Vector).ToArray();
        var numbers = t.Where(x => x.Kind == AcisTokenKind.Double).Select(x => x.X).ToArray();
        Vec3 p;
        if (name.StartsWith("sphere", StringComparison.Ordinal) && vectors.Length > 1 && numbers.Length > 0)
            p = origin + vectors[1].Unit() * Math.Abs(numbers[0]);
        else if (name.StartsWith("torus", StringComparison.Ordinal) && vectors.Length > 0 && numbers.Length > 1)
            p = origin + (vectors.Length > 1 ? vectors[1].Unit() : vectors[0].AnyPerpendicular()) * (Math.Abs(numbers[0]) + Math.Abs(numbers[1]));
        else return null;
        return step.Add($"VERTEX_POINT('',#{step.Point(p * _mm)})");
    }

    private int? WriteLoop(long first)
    {
        var edges = new List<int>();
        var seen = new HashSet<long>();
        int? apex = null;
        for (var i = first; i >= 0 && i < file.ActiveCount && seen.Add(i);)
        {
            // coedge: 属性・（予備）・次・前・相手・edge、向き、持ち主・pcurve
            var t = file.Read((int)i);
            var refs = References(t);
            if (refs.Count < 6) break;
            var reversed = t.FirstOrDefault(x => x.Kind is AcisTokenKind.True or AcisTokenKind.False).Kind == AcisTokenKind.True;
            if (WriteEdge(refs[5], out var vertex) is { } edge)
                edges.Add(step.Add($"ORIENTED_EDGE('',*,*,#{edge},{(reversed ? ".F." : ".T.")})"));
            else if (vertex is not null)
                apex = vertex;
            i = refs[2];
        }
        if (edges.Count > 0) return step.Add($"EDGE_LOOP('',{StepText.List(edges)})");
        // 円錐の先のように、長さの無い辺だけの輪
        return apex is { } v ? step.Add($"VERTEX_LOOP('',#{v})") : null;
    }

    /// <summary>辺を書く。曲線の無い（長さ 0 の）辺は null を返し、その頂点を point に入れる。</summary>
    private int? WriteEdge(long index, out int? point)
    {
        point = null;
        if (_edges.TryGetValue(index, out var known)) return known.Id;
        // edge: 属性・（予備）・始点・（値）・終点・（値）・coedge・curve、向き（真なら曲線と逆向き）
        var t = file.Read((int)index);
        var refs = References(t);
        if (refs.Count < 6) return null;
        if (WriteVertex(refs[2]) is not { } start || WriteVertex(refs[3]) is not { } end) return null;
        if (refs[5] < 0 || WriteCurve(refs[5], out var curveReversed) is not { } curve)
        {
            point = start;
            return null;
        }
        var reversed = t.FirstOrDefault(x => x.Kind is AcisTokenKind.True or AcisTokenKind.False).Kind == AcisTokenKind.True;
        var same = reversed == curveReversed;
        var id = step.Add($"EDGE_CURVE('',#{start},#{end},#{curve},{(same ? ".T." : ".F.")})");
        _edges[index] = (id, false);
        return id;
    }

    private int? WriteVertex(long index)
    {
        if (_vertices.TryGetValue(index, out var known)) return known;
        // vertex: 属性・（予備）・edge・point
        var refs = References(file.Read((int)index));
        if (refs.Count < 4) return null;
        if (!_points.TryGetValue(refs[3], out var point))
        {
            var p = file.Read((int)refs[3]).FirstOrDefault(x => x.Kind is AcisTokenKind.Point or AcisTokenKind.Vector);
            if (p.Kind is not (AcisTokenKind.Point or AcisTokenKind.Vector)) return null;
            _points[refs[3]] = point = step.Point(p.Vector * _mm);
        }
        var id = step.Add($"VERTEX_POINT('',#{point})");
        _vertices[index] = id;
        return id;
    }

    private int? WriteCurve(long index, out bool reversed)
    {
        reversed = false;
        var name = file.NameOf((int)index);
        var t = file.Read((int)index);
        if (name.StartsWith("intcurve", StringComparison.Ordinal))
            reversed = t.FirstOrDefault(x => x.Kind is AcisTokenKind.True or AcisTokenKind.False).Kind == AcisTokenKind.True;
        if (_curves.TryGetValue(index, out var known)) return known;
        var origin = t.FirstOrDefault(x => x.Kind == AcisTokenKind.Point).Vector;
        var vectors = t.Where(x => x.Kind == AcisTokenKind.Vector).Select(x => x.Vector).ToArray();
        int id;
        if (name.StartsWith("straight", StringComparison.Ordinal) && vectors.Length > 0)
        {
            id = step.Add($"LINE('',#{step.Point(origin * _mm)},#{step.Add($"VECTOR('',#{step.Direction(vectors[0])},1.)")})");
        }
        else if (name.StartsWith("ellipse", StringComparison.Ordinal) && vectors.Length > 1)
        {
            // 中心・面の法線・長い方の半径のベクトル、短い方の比
            var ratio = t.FirstOrDefault(x => x.Kind == AcisTokenKind.Double).X;
            var major = vectors[1].Length * _mm;
            if (!(major > 0) || !(Math.Abs(ratio) > 0)) return null;
            var axis = step.Axis(origin * _mm, vectors[0], vectors[1]);
            id = Math.Abs(ratio - 1) < 1e-9
                ? step.Add($"CIRCLE('',#{axis},{StepText.Number(major)})")
                : step.Add($"ELLIPSE('',#{axis},{StepText.Number(major)},{StepText.Number(major * Math.Abs(ratio))})");
        }
        else if (AcisSplines.FindCurve(file, t) is { } spline)
        {
            id = WriteSpline(spline);
        }
        else
        {
            return null;
        }
        _curves[index] = id;
        return id;
    }

    private int WriteSpline(SplineCurve c)
    {
        var points = c.Points.Select(p => step.Point(p * _mm)).ToArray();
        var knots = $"({Join(c.Multiplicities)}),({Join(c.Knots)}),.UNSPECIFIED.";
        if (c.Weights is null)
            return step.Add($"B_SPLINE_CURVE_WITH_KNOTS('',{c.Degree},{StepText.List(points)},.UNSPECIFIED.,.F.,.F.,{knots})");
        return step.Add($"(BOUNDED_CURVE() B_SPLINE_CURVE({c.Degree},{StepText.List(points)},.UNSPECIFIED.,.F.,.F.) B_SPLINE_CURVE_WITH_KNOTS({knots}) "
            + $"CURVE() GEOMETRIC_REPRESENTATION_ITEM() RATIONAL_B_SPLINE_CURVE(({Join(c.Weights)})) REPRESENTATION_ITEM(''))");
    }

    private static string Join(double[] values) => string.Join(',', values.Select(StepText.Number));

    private static string Join(int[] values) => string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));

    /// <summary>曲面を書く。Inward は、ACIS の法線が STEP の法線（円筒などは軸から外向き）と逆か。</summary>
    private (int Id, bool Inward)? WriteSurface(long index, long firstLoop)
    {
        if (_surfaces.TryGetValue(index, out var known)) return known;
        var result = MakeSurface(index, firstLoop);
        // 楕円の円錐は、使う面の範囲に合わせて作るので使い回さない
        if (result is not { Shared: false }) _surfaces[index] = result is { } r ? (r.Id, r.Inward) : null;
        return result is { } x ? (x.Id, x.Inward) : null;
    }

    private (int Id, bool Inward, bool Shared)? MakeSurface(long index, long firstLoop)
    {
        var name = file.NameOf((int)index);
        var t = file.Read((int)index);
        var origin = t.FirstOrDefault(x => x.Kind == AcisTokenKind.Point).Vector * _mm;
        var vectors = t.Where(x => x.Kind == AcisTokenKind.Vector).Select(x => x.Vector).ToArray();
        var numbers = t.Where(x => x.Kind == AcisTokenKind.Double).Select(x => x.X).ToArray();
        switch (name[..Math.Max(0, name.IndexOf('-'))])
        {
            case "plane" when vectors.Length > 0:
                return (step.Add($"PLANE('',#{step.Axis(origin, vectors[0], vectors.Length > 1 ? vectors[1] : vectors[0].AnyPerpendicular())})"), false, true);

            case "sphere" when vectors.Length > 1 && numbers.Length > 0:
                return (step.Add($"SPHERICAL_SURFACE('',#{step.Axis(origin, vectors[1], vectors[0])},{StepText.Number(Math.Abs(numbers[0]) * _mm)})"),
                    numbers[0] < 0, true);

            case "torus" when vectors.Length > 0 && numbers.Length > 1:
            {
                var axis = step.Axis(origin, vectors[0], vectors.Length > 1 ? vectors[1] : vectors[0].AnyPerpendicular());
                double major = numbers[0] * _mm, minor = Math.Abs(numbers[1]) * _mm;
                var inward = numbers[1] < 0;
                // 太さが中心の円より大きいものは自分と交わるので、外側（りんご形）か内側（レモン形）だけを使う
                return major >= minor
                    ? (step.Add($"TOROIDAL_SURFACE('',#{axis},{StepText.Number(major)},{StepText.Number(minor)})"), inward, true)
                    : (step.Add($"DEGENERATE_TOROIDAL_SURFACE('',#{axis},{StepText.Number(Math.Abs(major))},{StepText.Number(minor)},{(major >= 0 ? ".T." : ".F.")})"),
                        inward, true);
            }

            case "cone" when vectors.Length > 1 && numbers.Length > 2:
                return MakeCone(origin, vectors[0].Unit(), vectors[1] * _mm, numbers[0], numbers[1], numbers[2], firstLoop);

            case "spline":
            {
                if (AcisSplines.FindSurface(file, t) is not { } spline) return null;
                var reversed = t.FirstOrDefault(x => x.Kind is AcisTokenKind.True or AcisTokenKind.False).Kind == AcisTokenKind.True;
                return (WriteSpline(spline, _mm), reversed, true);
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// 円筒・円錐（底の円の中心・軸・半径のベクトル、短い方の比、半角の sin と cos）。
    /// 半径は軸の向きへ進むほど sin/cos の割合で変わる。法線は cos が正なら外向き。
    /// </summary>
    private (int Id, bool Inward, bool Shared)? MakeCone(Vec3 origin, Vec3 axis, Vec3 major, double ratio, double sin, double cos, long firstLoop)
    {
        var radius = major.Length;
        if (!(radius > 0) && Math.Abs(sin) < 1e-12) return null;
        var inward = cos < 0;
        if (Math.Abs(cos) < 1e-12) return null;
        var slope = sin / cos;
        if (Math.Abs(ratio - 1) < 1e-9)
        {
            if (Math.Abs(slope) < 1e-12)
                return (step.Add($"CYLINDRICAL_SURFACE('',#{step.Axis(origin, axis, major)},{StepText.Number(radius)})"), inward, true);
            // STEP の円錐は、軸の向きへ進むと広がる
            var direction = slope > 0 ? axis : -axis;
            return (step.Add($"CONICAL_SURFACE('',#{step.Axis(origin, direction, major)},{StepText.Number(radius)},{StepText.Number(Math.Atan(Math.Abs(slope)))})"),
                inward, true);
        }
        // 楕円の筒・錐: STEP に式が無いので、面のある範囲の B スプラインにする（まわりは 2 次の有理、軸の向きは 1 次）
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var p in LoopPoints(firstLoop))
        {
            var h = (p - origin).Dot(axis);
            lo = Math.Min(lo, h);
            hi = Math.Max(hi, h);
        }
        if (!(hi > lo)) return null;
        var margin = (hi - lo) * 0.01 + 1e-3;
        lo -= margin;
        hi += margin;
        if (slope != 0)
        {
            // 先を越えて裏返らないように止める
            var apex = -radius / slope;
            if (slope > 0) lo = Math.Max(lo, apex);
            else hi = Math.Min(hi, apex);
        }
        var minor = axis.Cross(major) * ratio;
        var points = new Vec3[18];
        var weights = new double[18];
        var half = Math.Sqrt(0.5);
        (double X, double Y, double W)[] circle = [(1, 0, 1), (1, 1, half), (0, 1, 1), (-1, 1, half), (-1, 0, 1), (-1, -1, half), (0, -1, 1), (1, -1, half), (1, 0, 1)];
        for (var j = 0; j < 2; j++)
        {
            var h = j == 0 ? lo : hi;
            var s = 1 + h * slope / radius;
            for (var i = 0; i < 9; i++)
            {
                points[j * 9 + i] = origin + axis * h + (major * circle[i].X + minor * circle[i].Y) * s;
                weights[j * 9 + i] = circle[i].W;
            }
        }
        var surface = new SplineSurface(2, 1, [0, 0.25, 0.5, 0.75, 1], [3, 2, 2, 2, 3], [lo, hi], [2, 2], 9, 2, points, weights);
        // まわる向き × 軸の向き = 外向き
        return (WriteSpline(surface, 1), inward, false);
    }

    private IEnumerable<Vec3> LoopPoints(long firstLoop)
    {
        foreach (var loop in Chain(firstLoop, "loop"))
        {
            var loopRefs = References(file.Read(loop));
            if (loopRefs.Count < 4) continue;
            var seen = new HashSet<long>();
            for (var i = loopRefs[3]; i >= 0 && i < file.ActiveCount && seen.Add(i);)
            {
                var refs = References(file.Read((int)i));
                if (refs.Count < 6) yield break;
                var edge = References(file.Read((int)refs[5]));
                foreach (var v in edge.Skip(2).Take(2))
                {
                    var vertex = References(file.Read((int)v));
                    if (vertex.Count < 4) continue;
                    var p = file.Read((int)vertex[3]).FirstOrDefault(x => x.Kind == AcisTokenKind.Point);
                    if (p.Kind == AcisTokenKind.Point) yield return p.Vector * _mm;
                }
                // 斜めに切った筒は、辺の途中が頂点より外へ出る。楕円の中心と半径でも範囲を広げる
                if (edge.Count > 5 && file.NameOf((int)edge[5]).StartsWith("ellipse", StringComparison.Ordinal))
                {
                    var c = file.Read((int)edge[5]);
                    var center = c.FirstOrDefault(x => x.Kind == AcisTokenKind.Point).Vector * _mm;
                    var axes = c.Where(x => x.Kind == AcisTokenKind.Vector).Select(x => x.Vector).ToArray();
                    if (axes.Length > 1)
                    {
                        var r = c.FirstOrDefault(x => x.Kind == AcisTokenKind.Double).X;
                        var a = axes[1] * _mm;
                        var b = axes[0].Unit().Cross(a) * r;
                        yield return center + a;
                        yield return center - a;
                        yield return center + b;
                        yield return center - b;
                    }
                }
                else if (edge.Count > 5 && file.NameOf((int)edge[5]).StartsWith("intcurve", StringComparison.Ordinal)
                    && AcisSplines.FindCurve(file, file.Read((int)edge[5])) is { } spline)
                {
                    foreach (var p in spline.Points) yield return p * _mm;
                }
                i = refs[2];
            }
        }
    }

    private int WriteSpline(SplineSurface s, double scale)
    {
        // STEP は u ごとの行（行の中で v が変わる）
        var rows = new string[s.CountU];
        for (var u = 0; u < s.CountU; u++)
        {
            var ids = new int[s.CountV];
            for (var v = 0; v < s.CountV; v++) ids[v] = step.Point(s.Points[v * s.CountU + u] * scale);
            rows[u] = StepText.List(ids);
        }
        var points = $"({string.Join(',', rows)})";
        var knots = $"({Join(s.MultiplicitiesU)}),({Join(s.MultiplicitiesV)}),({Join(s.KnotsU)}),({Join(s.KnotsV)}),.UNSPECIFIED.";
        if (s.Weights is null)
            return step.Add($"B_SPLINE_SURFACE_WITH_KNOTS('',{s.DegreeU},{s.DegreeV},{points},.UNSPECIFIED.,.F.,.F.,.F.,{knots})");
        var weights = new string[s.CountU];
        for (var u = 0; u < s.CountU; u++)
        {
            var row = new double[s.CountV];
            for (var v = 0; v < s.CountV; v++) row[v] = s.Weights[v * s.CountU + u];
            weights[u] = $"({Join(row)})";
        }
        return step.Add($"(BOUNDED_SURFACE() B_SPLINE_SURFACE({s.DegreeU},{s.DegreeV},{points},.UNSPECIFIED.,.F.,.F.,.F.) B_SPLINE_SURFACE_WITH_KNOTS({knots}) "
            + $"GEOMETRIC_REPRESENTATION_ITEM() RATIONAL_B_SPLINE_SURFACE(({string.Join(',', weights)})) REPRESENTATION_ITEM('') SURFACE())");
    }
}

/// <summary>置き場所: x・y・z の軸の行き先（拡大を含む）と原点の行き先（mm）。</summary>
internal readonly record struct Placement(Vec3 X, Vec3 Y, Vec3 Z, Vec3 Origin)
{
    public static readonly Placement Identity = new(new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), Vec3.Zero);

    public Vec3 Apply(Vec3 p) => X * p.X + Y * p.Y + Z * p.Z + Origin;

    private Vec3 ApplyVector(Vec3 v) => X * v.X + Y * v.Y + Z * v.Z;

    /// <summary>先に inner、次にこれを当てる。</summary>
    public Placement After(Placement inner) => new(ApplyVector(inner.X), ApplyVector(inner.Y), ApplyVector(inner.Z), Apply(inner.Origin));

    public bool IsIdentity => (X - Identity.X).Length < 1e-12 && (Y - Identity.Y).Length < 1e-12 && (Z - Identity.Z).Length < 1e-12 && Origin.Length < 1e-9;
}
