using System.Numerics;

namespace MiruDock.Model3D.IO;

/// <summary>
/// サブディビジョン サーフェス（Catmull–Clark と「単純」）。段数だけ分けた後、頂点を極限の曲面の上へ動かす（Blender の既定と同じ）。
/// 鋭さ（crease）は OpenSubdiv の決まりに合わせ、1 段ごとに 1 減る。境界の辺・3 面以上が使う辺は、いつまでも鋭い。
/// </summary>
internal static class BlendSubdivision
{
    private const float Infinite = 10f;

    private const long MaxExtraCorners = 4_000_000;

    /// <param name="limit">極限の曲面の上へ動かすか。</param>
    /// <param name="quality">鋭い辺・角のまわりを何段まで分けて極限を求めるか。</param>
    public static BlendMesh Subdivide(BlendMesh mesh, int levels, bool simple, bool limit, int quality, bool useCreases, bool sharpCorners, CancellationToken ct)
    {
        if (levels <= 0 || mesh.FaceCount == 0) return mesh;
        Dictionary<ulong, float>? sharpness = null;
        if (useCreases && !simple && mesh.Creases is { Count: > 0 } creases)
        {
            sharpness = new Dictionary<ulong, float>(creases.Count);
            foreach (var (key, crease) in creases) sharpness[key] = crease >= 1 ? Infinite : crease * crease * Infinite;
        }
        var state = new State(mesh, sharpness, sharpCorners && !simple ? FindCorners(mesh) : null);
        for (var i = 0; i < levels; i++) state = Refine(state, simple, ct);
        var result = state.Mesh;
        if (simple || !limit) return result;

        // Blender は決まった段数（quality）まで分けた形から極限を求める。鋭さの残る辺があると値が変わるので、同じ段数まで分けて、
        // 元からある頂点の位置だけをもらう
        var single = FindCorners(mesh);
        var deep = state;
        if (deep.HasFinite || Array.IndexOf(single, true) >= 0)
        {
            for (var i = levels; i < quality && deep.Mesh.Corners.LongLength * 4 <= MaxExtraCorners; i++) deep = Refine(deep, false, ct);
        }
        var limits = LimitPositions(deep, single, ct);
        return new BlendMesh
        {
            Positions = limits.AsSpan(0, result.Positions.Length).ToArray(), FaceStarts = result.FaceStarts, Corners = result.Corners, Smooth = result.Smooth,
            Uv = result.Uv, Materials = result.Materials, SharpEdges = result.SharpEdges, SharpAngle = result.SharpAngle,
        };
    }

    /// <param name="Sharpness">鋭い辺だけ。</param>
    /// <param name="Corner">動かさない頂点（無ければ null）。</param>
    private sealed record State(BlendMesh Mesh, Dictionary<ulong, float>? Sharpness, bool[]? Corner)
    {
        public bool HasFinite => Sharpness is not null && Sharpness.Values.Any(s => s is > 0 and < Infinite);
    }

    /// <summary>1 つの面だけが使う頂点。</summary>
    private static bool[] FindCorners(BlendMesh mesh)
    {
        var uses = new int[mesh.Positions.Length];
        foreach (var v in mesh.Corners) uses[v]++;
        return Array.ConvertAll(uses, u => u == 1);
    }

    /// <summary>頂点ごとの、鋭い辺の数と、その 2 つの向こうの頂点（鋭い辺がちょうど 2 つなら折り目の線になる）。</summary>
    private struct Crease
    {
        public int Count;
        public int A;
        public int B;

        public void Add(int other)
        {
            if (Count == 0) A = other;
            else if (Count == 1) B = other;
            Count++;
        }
    }

    private static float[] EdgeSharpness(State state, EdgeTable edges)
    {
        var values = new float[edges.Count];
        for (var e = 0; e < values.Length; e++)
        {
            if (edges.Uses[e] != 2) values[e] = Infinite;
            else if (state.Sharpness is not null && state.Sharpness.TryGetValue(BlendMesh.EdgeKey(edges.V0[e], edges.V1[e]), out var s)) values[e] = s;
        }
        return values;
    }

    private static State Refine(State state, bool simple, CancellationToken ct)
    {
        var mesh = state.Mesh;
        ct.ThrowIfCancellationRequested();
        var edges = EdgeTable.Build(mesh, ct);
        int nv = mesh.Positions.Length, ne = edges.Count, nf = mesh.FaceCount, nc = mesh.Corners.Length;
        ModelLimits.Check(nc * 2L);
        var p = mesh.Positions;
        var positions = new Vector3[checked(nv + ne + nf)];
        var facePoints = positions.AsSpan(nv + ne);
        for (var f = 0; f < nf; f++)
        {
            var sum = Vector3.Zero;
            for (var c = mesh.FaceStarts[f]; c < mesh.FaceStarts[f + 1]; c++) sum += p[mesh.Corners[c]];
            facePoints[f] = sum / (mesh.FaceStarts[f + 1] - mesh.FaceStarts[f]);
        }
        var sharpness = EdgeSharpness(state, edges);
        for (var e = 0; e < ne; e++)
        {
            var middle = (p[edges.V0[e]] + p[edges.V1[e]]) * 0.5f;
            var s = simple ? Infinite : sharpness[e];
            if (s < 1)
            {
                var round = (middle * 2 + facePoints[edges.CornerFace[edges.First[e]]] + facePoints[edges.CornerFace[edges.Second[e]]]) * 0.25f;
                middle = Vector3.Lerp(round, middle, s);
            }
            positions[nv + e] = middle;
        }
        ct.ThrowIfCancellationRequested();
        if (simple) p.CopyTo(positions, 0);
        else MoveVertices(state, edges, sharpness, positions);

        // 角ごとに四角形 1 つ: 頂点 → 次の辺の中点 → 面の中点 → 前の辺の中点
        var starts = new int[nc + 1];
        var corners = new int[nc * 4];
        var smooth = new bool[nc];
        var materials = mesh.Materials is null ? null : new int[nc];
        var uv = mesh.Uv is null ? null : new Vector2[nc * 4];
        for (var f = 0; f < nf; f++)
        {
            int s = mesh.FaceStarts[f], e = mesh.FaceStarts[f + 1];
            var uvCenter = Vector2.Zero;
            if (uv is not null)
            {
                for (var c = s; c < e; c++) uvCenter += mesh.Uv![c];
                uvCenter /= e - s;
            }
            for (var c = s; c < e; c++)
            {
                int prev = c == s ? e - 1 : c - 1, next = c + 1 == e ? s : c + 1, q = c * 4;
                starts[c + 1] = q + 4;
                // 四角形の面では、4 つとも元の面と同じ向きの格子にそろえる（三角形に切る対角線の向きが Blender と同じになる）
                var turn = e - s == 4 ? c - s : 0;
                int At(int k) => q + (k + turn & 3);
                corners[At(0)] = mesh.Corners[c];
                corners[At(1)] = nv + edges.CornerEdge[c];
                corners[At(2)] = nv + ne + f;
                corners[At(3)] = nv + edges.CornerEdge[prev];
                smooth[c] = mesh.Smooth[f];
                if (materials is not null) materials[c] = mesh.Materials![f];
                if (uv is null) continue;
                var here = mesh.Uv![c];
                uv[At(0)] = here;
                uv[At(1)] = (here + mesh.Uv[next]) * 0.5f;
                uv[At(2)] = uvCenter;
                uv[At(3)] = (here + mesh.Uv[prev]) * 0.5f;
            }
        }

        // 辺の鋭さ・鋭い辺の印を、半分ずつの辺へ引き継ぐ
        Dictionary<ulong, float>? childSharpness = null;
        HashSet<ulong>? sharpEdges = null;
        if (state.Sharpness is not null || mesh.SharpEdges is not null)
        {
            for (var e = 0; e < ne; e++)
            {
                int a = edges.V0[e], b = edges.V1[e];
                var key = BlendMesh.EdgeKey(a, b);
                if (state.Sharpness is not null && state.Sharpness.TryGetValue(key, out var s))
                {
                    var child = s >= Infinite ? Infinite : s - 1;
                    if (child > 0)
                    {
                        childSharpness ??= [];
                        childSharpness[BlendMesh.EdgeKey(a, nv + e)] = child;
                        childSharpness[BlendMesh.EdgeKey(b, nv + e)] = child;
                    }
                }
                if (mesh.SharpEdges is not null && mesh.SharpEdges.Contains(key))
                {
                    sharpEdges ??= [];
                    sharpEdges.Add(BlendMesh.EdgeKey(a, nv + e));
                    sharpEdges.Add(BlendMesh.EdgeKey(b, nv + e));
                }
            }
        }
        var corner = state.Corner;
        if (corner is not null) Array.Resize(ref corner, positions.Length);
        var refined = new BlendMesh
        {
            Positions = positions, FaceStarts = starts, Corners = corners, Smooth = smooth, Materials = materials, Uv = uv, SharpEdges = sharpEdges,
            SharpAngle = mesh.SharpAngle,
        };
        return new State(refined, childSharpness, corner);
    }

    private static void MoveVertices(State state, EdgeTable edges, float[] sharpness, Vector3[] positions)
    {
        var mesh = state.Mesh;
        var p = mesh.Positions;
        int nv = p.Length, ne = edges.Count;
        var valence = new int[nv];
        var edgeSum = new Vector3[nv];
        var parent = new Crease[nv];
        var child = new Crease[nv];
        // この段で鋭さが無くなる辺の鋭さの平均で、2 つの決まりを混ぜる
        Dictionary<int, (float Sum, int Count)>? fading = null;
        for (var e = 0; e < ne; e++)
        {
            int a = edges.V0[e], b = edges.V1[e];
            valence[a]++;
            valence[b]++;
            edgeSum[a] += p[b];
            edgeSum[b] += p[a];
            var s = sharpness[e];
            if (s <= 0) continue;
            parent[a].Add(b);
            parent[b].Add(a);
            if (s > 1)
            {
                child[a].Add(b);
                child[b].Add(a);
            }
            else
            {
                fading ??= [];
                foreach (var v in new[] { a, b })
                {
                    var (sum, count) = fading.GetValueOrDefault(v);
                    fading[v] = (sum + s, count + 1);
                }
            }
        }
        var faceSum = new Vector3[nv];
        for (var c = 0; c < mesh.Corners.Length; c++) faceSum[mesh.Corners[c]] += positions[nv + ne + edges.CornerFace[c]];

        Vector3 Rule(int v, in Crease crease)
        {
            if (crease.Count > 2) return p[v];
            if (crease.Count == 2) return p[v] * 0.75f + (p[crease.A] + p[crease.B]) * 0.125f;
            float n = valence[v];
            return p[v] * ((n - 2) / n) + (edgeSum[v] + faceSum[v]) / (n * n);
        }
        for (var v = 0; v < nv; v++)
        {
            if (valence[v] == 0 || state.Corner is not null && state.Corner[v])
            {
                positions[v] = p[v];
                continue;
            }
            positions[v] = Rule(v, parent[v]);
            if (fading is null || !fading.TryGetValue(v, out var f)) continue;
            int before = Math.Clamp(parent[v].Count, 1, 3), after = Math.Clamp(child[v].Count, 1, 3);
            if (before != after) positions[v] = Vector3.Lerp(Rule(v, child[v]), positions[v], f.Sum / f.Count);
        }
    }

    /// <summary>全部四角形になったメッシュの頂点を、際限なく分けた時の位置へ動かす。</summary>
    /// <param name="single">元のメッシュで 1 つの面だけが使う頂点（Blender と同じく、分けた位置のままにする）。</param>
    private static Vector3[] LimitPositions(State state, bool[] single, CancellationToken ct)
    {
        var mesh = state.Mesh;
        var p = mesh.Positions;
        var edges = EdgeTable.Build(mesh, ct);
        var sharpness = EdgeSharpness(state, edges);
        var valence = new int[p.Length];
        var edgeSum = new Vector3[p.Length];
        var faceSum = new Vector3[p.Length];
        var crease = new Crease[p.Length];
        for (var e = 0; e < edges.Count; e++)
        {
            int a = edges.V0[e], b = edges.V1[e];
            valence[a]++;
            valence[b]++;
            edgeSum[a] += p[b];
            edgeSum[b] += p[a];
            // ここまで分けても残った鋭さは、Blender も見ない
            if (sharpness[e] < Infinite) continue;
            crease[a].Add(b);
            crease[b].Add(a);
        }
        for (var c = 0; c < mesh.Corners.Length; c++) faceSum[mesh.Corners[c]] += p[mesh.Corners[c ^ 2]];
        var result = new Vector3[p.Length];
        for (var v = 0; v < p.Length; v++)
        {
            float n = valence[v];
            if (n == 0 || crease[v].Count > 2 || v < single.Length && single[v] || state.Corner is not null && state.Corner[v]) result[v] = p[v];
            else if (crease[v].Count == 2) result[v] = (p[v] * 4 + p[crease[v].A] + p[crease[v].B]) / 6;
            else result[v] = (p[v] * (n * n) + edgeSum[v] * 4 + faceSum[v]) / (n * (n + 5));
        }
        return result;
    }
}
