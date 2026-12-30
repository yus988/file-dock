using System.Numerics;

namespace MiruDock.Model3D.IO;

/// <summary>
/// カーブ（ベジェ・NURBS・折れ線）に太さ・押し出し・塗りがある時の面を作る。面を持たないカーブは空のメッシュ。
/// 断面（円・板・角の丸い板）を、線に沿ってねじれの少ない向きで動かす。2D のカーブは、閉じた線の内側を塗る（内側の線は穴になる）。
/// </summary>
internal static class BlendCurveBuilder
{
    private const int Is3D = 1, Front = 2, Back = 4;
    private const int Cyclic = 1;
    private const int TwistZUp = 0;

    /// <summary>1 つのカーブの線の点の上限（壊れた・悪意のある値で際限なく増やさない）。</summary>
    private const long MaxPoints = 4_000_000;

    private sealed class Path
    {
        public readonly List<Vector3> Points = [];
        public readonly List<float> Radius = [];
        public readonly List<float> Tilt = [];
        public bool Closed;
        public bool Smooth;
        public int Material;
        public Vector3 StartDirection;
        public Vector3 EndDirection;

        public void Add(Vector3 p, float radius, float tilt)
        {
            // 同じ位置の続く点は 1 つにする（向きが決まらないため）
            if (Points.Count > 0 && Vector3.DistanceSquared(Points[^1], p) < 1e-14f) return;
            Points.Add(p);
            Radius.Add(radius);
            Tilt.Add(tilt);
        }
    }

    /// <summary>線の長さの合計（物体の配置を当てる前）。</summary>
    public static float Length(BlendRecord curve, CancellationToken ct)
    {
        var length = 0f;
        foreach (var path in Paths(curve, ct))
        {
            for (var i = 0; i + 1 < path.Points.Count; i++) length += Vector3.Distance(path.Points[i], path.Points[i + 1]);
            if (path.Closed && path.Points.Count > 1) length += Vector3.Distance(path.Points[^1], path.Points[0]);
        }
        return length;
    }

    public static BlendMesh Build(BlendRecord curve, SortedSet<string> skipped, CancellationToken ct)
    {
        var flag = curve.Int("flag");
        var flat = (flag & Is3D) == 0;
        var extrude = MathF.Abs(curve.Float("ext1"));
        var depth = MathF.Abs(curve.Float("ext2"));
        var fill = flat && (flag & (Front | Back)) != 0;
        var profile = Profile(flag, extrude, depth, Math.Clamp(curve.Int("bevresol"), 0, 32), out var profileClosed);
        if (curve.Pointer("bevobj") != 0)
        {
            skipped.Add("カーブの断面の物体");
            if (profile.Length == 0 && !fill) return BlendMesh.Empty;
        }
        if (profile.Length == 0 && !fill) return BlendMesh.Empty;
        if (curve.Pointer("taperobj") != 0) skipped.Add("カーブのテーパーの物体");
        if (curve.Float("bevfac1") > 0 || curve.Float("bevfac2", 1) < 1) skipped.Add("カーブの始点と終点の指定");

        var paths = Paths(curve, ct).Where(p => p.Points.Count > 1).ToList();
        var output = new Output();
        var side = curve.Float("width", 1) - 1;
        // 塗る線は、内側から外側への向きをそろえる
        var closed = fill ? paths.Where(p => p.Closed && p.Points.Count > 2).ToList() : [];
        var depths = NestingDepths(closed, ct);
        var frontRows = new List<(int[] Row, int Depth, Path Path)>();
        var backRows = new List<(int[] Row, int Depth, Path Path)>();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            var filled = closed.IndexOf(path);
            if (profile.Length == 0)
            {
                if (filled < 0) continue;
                var row = path.Points.Select(output.Add).ToArray();
                frontRows.Add((row, depths[filled], path));
                continue;
            }
            var frames = flat ? FlatFrames(path) : Frames(path, curve.Int("twist_mode", 3), ct);
            if (filled >= 0)
            {
                // 外側の線は右回りで外が左。穴はその逆
                var outward = SignedArea(path) < 0 == ((depths[filled] & 1) == 0);
                if (!outward) for (var i = 0; i < frames.Length; i++) frames[i].Side = -frames[i].Side;
            }
            int n = path.Points.Count, m = profile.Length;
            ModelLimits.Check((long)n * m * 2 + output.Corners.Count);
            var grid = new int[n * m];
            for (var i = 0; i < n; i++)
            {
                var (sideways, up) = (frames[i].Side, frames[i].Up);
                for (var k = 0; k < m; k++)
                    grid[i * m + k] = output.Add(path.Points[i] + (sideways * (profile[k].X + side) + up * profile[k].Y) * path.Radius[i]);
            }
            // 向きをそろえる: 断面は（横、上）の平面で左回りなので、線の向きと合わせて外が表になる
            var reverse = Vector3.Dot(Vector3.Cross(frames[0].Side, frames[0].Up), Direction(path, 0)) > 0;
            var lastRing = path.Closed ? n : n - 1;
            var lastSide = profileClosed ? m : m - 1;
            for (var i = 0; i < lastRing; i++)
            {
                var next = (i + 1) % n;
                for (var k = 0; k < lastSide; k++)
                {
                    var beside = (k + 1) % m;
                    output.Quad(grid[next * m + k], grid[next * m + beside], grid[i * m + beside], grid[i * m + k], reverse, path);
                }
            }
            if (!path.Closed && profileClosed && (flag & 1 << 14) != 0)
            {
                output.Cap(grid.AsSpan(0, m), reverse, path);
                output.Cap(grid.AsSpan((n - 1) * m, m), !reverse, path);
            }
            if (filled < 0) continue;
            if ((flag & Front) != 0) frontRows.Add((Column(grid, n, m, m - 1), depths[filled], path));
            if ((flag & Back) != 0) backRows.Add((Column(grid, n, m, 0), depths[filled], path));
        }
        Fill(output, frontRows, up: true, ct);
        Fill(output, backRows, up: false, ct);
        return output.Build();
    }

    private static int[] Column(int[] grid, int n, int m, int k)
    {
        var row = new int[n];
        for (var i = 0; i < n; i++) row[i] = grid[i * m + k];
        return row;
    }

    /// <summary>断面（X = 線の左、Y = 上）。下から横を通って上へ、左回り。</summary>
    private static Vector2[] Profile(int flag, float extrude, float depth, int resolution, out bool closed)
    {
        closed = false;
        if (extrude == 0 && depth == 0) return [];
        if (depth == 0) return [new(0, -extrude), new(0, extrude)];
        var sides = flag & (Front | Back);
        var list = new List<Vector2>();
        if (sides == 0 && extrude == 0)
        {
            closed = true;
            var n = 4 + 2 * resolution;
            for (var i = 0; i < n; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * (i + 1) / n);
                list.Add(new Vector2(cos, sin) * depth);
            }
            return [.. list];
        }
        void Arc(int from, float centerY, bool skipFirst)
        {
            for (var i = skipFirst ? 1 : 0; i <= resolution + 1; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.PI / 2 * (from + (float)i / (resolution + 1)));
                list.Add(new Vector2(cos * depth, sin * depth + centerY));
            }
        }
        if (sides != Front) Arc(-1, -extrude, false);
        else if (extrude > 0) list.Add(new Vector2(depth, -extrude));
        if (sides != Back) Arc(0, extrude, extrude == 0 && sides != Front);
        else if (extrude > 0) list.Add(new Vector2(depth, extrude));
        if (sides == 0)
        {
            closed = true;
            Arc(1, extrude, true);
            Arc(2, -extrude, false);
            list.RemoveAt(list.Count - 1);
        }
        return [.. list];
    }

    // ── 線を点の並びにする ──

    private static IEnumerable<Path> Paths(BlendRecord curve, CancellationToken ct)
    {
        long total = 0;
        foreach (var nurb in curve.List("nurb"))
        {
            ct.ThrowIfCancellationRequested();
            var count = nurb.Int("pntsu");
            if (count <= 0 || nurb.Int("pntsv", 1) > 1 || nurb.Int("hide") != 0) continue;
            var resolution = Math.Clamp(nurb.Int("resolu"), 1, 1024);
            var type = nurb.Int("type") & 7;
            total += type == 0 ? count : (long)count * resolution;
            if (total > MaxPoints) throw new ModelLoadException("カーブの点が多すぎるため表示しません");
            var path = new Path { Closed = (nurb.Int("flagu") & Cyclic) != 0, Smooth = (nurb.Int("flag") & 1) != 0, Material = Math.Max(nurb.Int("mat_nr"), 0) };
            var ok = type switch
            {
                0 => Polyline(nurb, count, path),
                1 => Bezier(nurb, count, resolution, path),
                4 => Nurbs(nurb, count, resolution, path),
                _ => false,
            };
            if (!ok) continue;
            if (path.Closed && path.Points.Count > 1 && Vector3.DistanceSquared(path.Points[0], path.Points[^1]) < 1e-14f)
            {
                path.Points.RemoveAt(path.Points.Count - 1);
                path.Radius.RemoveAt(path.Radius.Count - 1);
                path.Tilt.RemoveAt(path.Tilt.Count - 1);
            }
            if (path.Points.Count < 3) path.Closed = false;
            yield return path;
        }
    }

    private static bool Polyline(BlendRecord nurb, int count, Path path)
    {
        for (var i = 0; i < count; i++)
        {
            if (nurb.Follow("bp", i) is not { } p) return false;
            path.Add(p.Vector("vec"), p.Float("radius", 1), p.Float("alfa"));
        }
        return true;
    }

    private static bool Bezier(BlendRecord nurb, int count, int resolution, Path path)
    {
        const int vector = 2;
        static Vector3 At(BlendRecord p, int k) => new(p.Float("vec", 0, k * 3), p.Float("vec", 0, k * 3 + 1), p.Float("vec", 0, k * 3 + 2));
        if (nurb.Follow("bezt", 0) is not { } first) return false;
        var previous = first;
        // 閉じた線は、最後の点から最初の点への区間から始まる
        if (path.Closed && nurb.Follow("bezt", count - 1) is { } last) previous = last;
        for (var i = path.Closed ? 0 : 1; i < count; i++)
        {
            if (nurb.Follow("bezt", i) is not { } next) return false;
            Vector3 a = At(previous, 1), b = At(previous, 2), c = At(next, 0), d = At(next, 1);
            float r0 = previous.Float("radius", 1), r1 = next.Float("radius", 1), t0 = previous.Float("alfa"), t1 = next.Float("alfa");
            // 両側が「ベクトル」のハンドルなら直線
            var steps = previous.Int("h2") == vector && next.Int("h1") == vector ? 1 : resolution;
            for (var k = 0; k < steps; k++)
            {
                float t = (float)k / steps, u = 1 - t;
                path.Add(a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t), r0 + (r1 - r0) * t, t0 + (t1 - t0) * t);
            }
            previous = next;
        }
        if (!path.Closed)
        {
            path.Add(At(previous, 1), previous.Float("radius", 1), previous.Float("alfa"));
            path.StartDirection = BlendMesh.Normalize(At(first, 2) - At(first, 1));
            path.EndDirection = BlendMesh.Normalize(At(previous, 1) - At(previous, 0));
        }
        return true;
    }

    private static Vector3 Towards(Vector4 a, Vector4 b) => BlendMesh.Normalize(new Vector3(b.X - a.X, b.Y - a.Y, b.Z - a.Z));

    private static bool Nurbs(BlendRecord nurb, int count, int resolution, Path path)
    {
        var order = Math.Clamp(nurb.Int("orderu"), 2, 64);
        if (count < order) return false;
        var points = new (Vector4 P, float Radius, float Tilt)[count];
        for (var i = 0; i < count; i++)
        {
            if (nurb.Follow("bp", i) is not { } p) return false;
            points[i] = (new Vector4(p.Vector("vec"), p.Float("vec", 1, 3)), p.Float("radius", 1), p.Float("alfa"));
        }
        // 閉じた線は、初めの点を後ろにも並べる
        var total = path.Closed ? count + order - 1 : count;
        var knots = nurb.ReadArray<float>("knotsu", total + order);
        if (knots is null || knots.Any(k => !float.IsFinite(k)))
        {
            knots = new float[total + order];
            for (var i = 0; i < knots.Length; i++) knots[i] = i;
        }
        float start = knots[order - 1], end = knots[total];
        if (!(end > start)) return false;
        var steps = resolution * (path.Closed ? count : count - 1);
        var basis = new float[order];
        for (var s = 0; s < steps; s++)
        {
            var u = start + (end - start) * s / (path.Closed ? steps : Math.Max(steps - 1, 1));
            var span = order - 1;
            while (span < total - 1 && u >= knots[span + 1]) span++;
            Array.Clear(basis);
            basis[0] = 1;
            for (var k = 1; k < order; k++)
            {
                var saved = 0f;
                for (var j = 0; j < k; j++)
                {
                    float right = knots[span + j + 1], left = knots[span + 1 - k + j], width = right - left;
                    var part = width > 0 ? basis[j] / width : 0;
                    basis[j] = saved + (right - u) * part;
                    saved = (u - left) * part;
                }
                basis[k] = saved;
            }
            var sum = Vector3.Zero;
            float weight = 0, radius = 0, tilt = 0;
            for (var j = 0; j < order; j++)
            {
                var (p, r, t) = points[(span - order + 1 + j) % count];
                var w = basis[j] * p.W;
                sum += new Vector3(p.X, p.Y, p.Z) * w;
                weight += w;
                radius += r * w;
                tilt += t * w;
            }
            if (weight == 0) continue;
            path.Add(sum / weight, radius / weight, tilt / weight);
        }
        if (!path.Closed)
        {
            path.StartDirection = Towards(points[0].P, points[1].P);
            path.EndDirection = Towards(points[^2].P, points[^1].P);
        }
        return true;
    }

    // ── 断面の向き ──

    private struct Frame
    {
        public Vector3 Side;
        public Vector3 Up;
    }

    /// <summary>点での線の向き（前後の向きの真ん中）。</summary>
    private static Vector3 Direction(Path path, int i)
    {
        var p = path.Points;
        var n = p.Count;
        if (!path.Closed && i == 0) return path.StartDirection != Vector3.Zero ? path.StartDirection : BlendMesh.Normalize(p[1] - p[0]);
        if (!path.Closed && i == n - 1) return path.EndDirection != Vector3.Zero ? path.EndDirection : BlendMesh.Normalize(p[n - 1] - p[n - 2]);
        var before = BlendMesh.Normalize(p[i] - p[(i + n - 1) % n]);
        var after = BlendMesh.Normalize(p[(i + 1) % n] - p[i]);
        var both = BlendMesh.Normalize(before + after);
        return both != Vector3.Zero ? both : after;
    }

    /// <summary>2D のカーブ: 上は Z、横は線の左側。角では、幅が変わらないように広げる。</summary>
    private static Frame[] FlatFrames(Path path)
    {
        var frames = new Frame[path.Points.Count];
        for (var i = 0; i < frames.Length; i++)
        {
            var direction = Direction(path, i);
            var left = BlendMesh.Normalize(new Vector3(-direction.Y, direction.X, 0));
            if (path.Closed || i > 0 && i < frames.Length - 1)
            {
                var n = path.Points.Count;
                var after = BlendMesh.Normalize(path.Points[(i + 1) % n] - path.Points[i]);
                var cos = Vector3.Dot(left, new Vector3(-after.Y, after.X, 0));
                if (cos > 1e-3f) left /= cos;
            }
            frames[i] = new Frame { Side = left, Up = Vector3.UnitZ };
        }
        return frames;
    }

    private static Frame ZUp(Vector3 direction)
    {
        var left = BlendMesh.Normalize(Vector3.Cross(Vector3.UnitZ, direction));
        if (left == Vector3.Zero) left = -Vector3.UnitX;
        return new Frame { Side = left, Up = Vector3.Cross(direction, left) };
    }

    private static Vector3 Rotate(Vector3 v, Vector3 axis, float angle) => Vector3.Transform(v, Quaternion.CreateFromAxisAngle(axis, angle));

    /// <summary>3D のカーブ: 最初の点で上を決め、後は線の曲がりの分だけ回す（ねじれを足さない）。</summary>
    private static Frame[] Frames(Path path, int twistMode, CancellationToken ct)
    {
        var n = path.Points.Count;
        var frames = new Frame[n];
        var directions = new Vector3[n];
        for (var i = 0; i < n; i++) directions[i] = Direction(path, i);
        if (twistMode == TwistZUp)
        {
            for (var i = 0; i < n; i++) frames[i] = ZUp(directions[i]);
        }
        else
        {
            // 閉じた線は、最後の点から始める（Blender と同じ）
            var first = path.Closed ? n - 1 : 0;
            frames[first] = ZUp(directions[first]);
            for (var k = 1; k < n; k++)
            {
                if ((k & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                int i = (first + k) % n, before = (i + n - 1) % n;
                frames[i] = Carry(frames[before], directions[before], directions[i]);
            }
            if (path.Closed)
            {
                // 一周した時のずれを、全体に少しずつ配る
                var axis = directions[first];
                var end = Carry(frames[n - 2], directions[n - 2], axis);
                var angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(end.Side, frames[first].Side), axis), Vector3.Dot(end.Side, frames[first].Side));
                for (var k = 0; k < n; k++)
                {
                    var i = (first + k) % n;
                    Turn(ref frames[i], directions[i], angle * (k + 1) / n);
                }
            }
        }
        for (var i = 0; i < n; i++)
        {
            if (path.Tilt[i] != 0) Turn(ref frames[i], directions[i], path.Tilt[i]);
        }
        return frames;
    }

    private static void Turn(ref Frame frame, Vector3 axis, float angle)
    {
        if (axis == Vector3.Zero) return;
        frame.Side = Rotate(frame.Side, axis, angle);
        frame.Up = Rotate(frame.Up, axis, angle);
    }

    private static Frame Carry(Frame frame, Vector3 from, Vector3 to)
    {
        var axis = Vector3.Cross(from, to);
        var sin = axis.Length();
        if (sin < 1e-7f) return frame;
        Turn(ref frame, axis / sin, MathF.Atan2(sin, Vector3.Dot(from, to)));
        return frame;
    }

    // ── 塗り ──

    private static float SignedArea(Path path) => SignedArea(path.Points.Select(p => new Vector2(p.X, p.Y)).ToArray());

    private static float SignedArea(ReadOnlySpan<Vector2> p)
    {
        var area = 0.0;
        for (var i = 0; i < p.Length; i++)
        {
            var q = p[(i + 1) % p.Length];
            area += (double)p[i].X * q.Y - (double)p[i].Y * q.X;
        }
        return (float)(area / 2);
    }

    /// <summary>閉じた線ごとの、ほかの線の内側にある深さ（奇数は穴）。</summary>
    private static int[] NestingDepths(List<Path> paths, CancellationToken ct)
    {
        var depths = new int[paths.Count];
        if (paths.Count < 2) return depths;
        var boxes = paths.Select(p => (Min: p.Points.Aggregate(Vector3.Min), Max: p.Points.Aggregate(Vector3.Max))).ToArray();
        for (var i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = paths[i].Points[0];
            for (var k = 0; k < paths.Count; k++)
            {
                if (k == i || p.X < boxes[k].Min.X || p.X > boxes[k].Max.X || p.Y < boxes[k].Min.Y || p.Y > boxes[k].Max.Y) continue;
                if (Inside(paths[k].Points, p)) depths[i]++;
            }
        }
        return depths;
    }

    private static bool Inside(List<Vector3> polygon, Vector3 p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            Vector3 a = polygon[i], b = polygon[j];
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>外側の線ごとに、すぐ内側の線を穴として切れ目でつなぎ、耳切り法で塗る。</summary>
    private static void Fill(Output output, List<(int[] Row, int Depth, Path Path)> rows, bool up, CancellationToken ct)
    {
        Vector2 At(int v) => new(output.Positions[v].X, output.Positions[v].Y);
        var ear = new EarClipper();
        foreach (var (row, depth, path) in rows)
        {
            if ((depth & 1) != 0) continue;
            ct.ThrowIfCancellationRequested();
            var outline = new List<int>(row);
            if (SignedArea(row.Select(At).ToArray()) < 0) outline.Reverse();
            var holes = new List<int[]>();
            foreach (var (hole, holeDepth, holePath) in rows)
            {
                if (holeDepth != depth + 1 || !Inside(path.Points, holePath.Points[0])) continue;
                var h = (int[])hole.Clone();
                if (SignedArea(h.Select(At).ToArray()) > 0) Array.Reverse(h);
                holes.Add(h);
            }
            foreach (var hole in holes.OrderByDescending(h => h.Max(v => At(v).X))) Bridge(outline, hole, At);
            var points = outline.Select(At).ToArray();
            var triangles = new int[(points.Length - 2) * 3];
            ear.Clip(points, triangles, ct);
            for (var t = 0; t < triangles.Length; t += 3)
                output.Triangle(outline[triangles[t]], outline[triangles[t + 1]], outline[triangles[t + 2]], !up, path);
        }
    }

    /// <summary>穴の一番右の点から、見える外側の点へ切れ目を入れて、1 つの線にする。</summary>
    private static void Bridge(List<int> outline, int[] hole, Func<int, Vector2> at)
    {
        var start = 0;
        for (var i = 1; i < hole.Length; i++)
        {
            if (at(hole[i]).X > at(hole[start]).X) start = i;
        }
        var p = at(hole[start]);
        // 右へ光を飛ばし、一番近い辺の右の端を候補にする
        var hit = float.PositiveInfinity;
        var best = -1;
        for (var i = 0; i < outline.Count; i++)
        {
            Vector2 a = at(outline[i]), b = at(outline[(i + 1) % outline.Count]);
            if (a.Y > p.Y == b.Y > p.Y) continue;
            var x = a.X + (p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X);
            if (x < p.X || x >= hit) continue;
            hit = x;
            best = a.X > b.X ? i : (i + 1) % outline.Count;
        }
        if (best < 0) return;
        // 候補までの三角形の中に凹みの点があれば、その中で一番なす角の小さいものにする
        var target = at(outline[best]);
        var corner = new Vector2(hit, p.Y);
        var steep = float.PositiveInfinity;
        var chosen = best;
        for (var i = 0; i < outline.Count; i++)
        {
            var q = at(outline[i]);
            if (q == target || q.X < p.X || !InTriangle(q, p, corner, target)) continue;
            var tangent = MathF.Abs(q.Y - p.Y) / Math.Max(q.X - p.X, 1e-20f);
            if (tangent >= steep) continue;
            steep = tangent;
            chosen = i;
        }
        var insert = new List<int>(hole.Length + 2);
        for (var i = 0; i <= hole.Length; i++) insert.Add(hole[(start + i) % hole.Length]);
        insert.Add(outline[chosen]);
        outline.InsertRange(chosen + 1, insert);
    }

    private static bool InTriangle(Vector2 q, Vector2 a, Vector2 b, Vector2 c)
    {
        static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        float x = Side(a, b, q), y = Side(b, c, q), z = Side(c, a, q);
        return x >= 0 && y >= 0 && z >= 0 || x <= 0 && y <= 0 && z <= 0;
    }

    private sealed class Output
    {
        public readonly List<Vector3> Positions = [];
        public readonly List<int> Corners = [];
        private readonly List<int> _starts = [0];
        private readonly List<bool> _smooth = [];
        private readonly List<int> _materials = [];

        public int Add(Vector3 p)
        {
            Positions.Add(p);
            return Positions.Count - 1;
        }

        private void End(bool smooth, int material)
        {
            _starts.Add(Corners.Count);
            _smooth.Add(smooth);
            _materials.Add(material);
        }

        public void Quad(int a, int b, int c, int d, bool reverse, Path path)
        {
            if (reverse) (b, d) = (d, b);
            Corners.AddRange([a, b, c, d]);
            End(path.Smooth, path.Material);
        }

        public void Triangle(int a, int b, int c, bool reverse, Path path)
        {
            if (reverse) (b, c) = (c, b);
            Corners.AddRange([a, b, c]);
            End(false, path.Material);
        }

        public void Cap(ReadOnlySpan<int> ring, bool reverse, Path path)
        {
            for (var i = 0; i < ring.Length; i++) Corners.Add(ring[reverse ? ring.Length - 1 - i : i]);
            End(false, path.Material);
        }

        public BlendMesh Build() => new()
        {
            Positions = [.. Positions], FaceStarts = [.. _starts], Corners = [.. Corners], Smooth = [.. _smooth], Materials = [.. _materials],
        };
    }
}
