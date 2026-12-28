using System.Numerics;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// 多角形のメッシュ（モディファイアを当てる間の形）。面 f の角は [FaceStarts[f], FaceStarts[f+1])、角 c の頂点は Corners[c]。
/// 作った後は書き換えない（同じメッシュを使う物体の間で配列を使い回すため）。
/// </summary>
internal sealed class BlendMesh
{
    public required Vector3[] Positions { get; init; }
    public required int[] FaceStarts { get; init; }
    public required int[] Corners { get; init; }

    /// <summary>面ごと: 滑らかに塗るか。</summary>
    public required bool[] Smooth { get; init; }

    /// <summary>角ごとの画像の位置。</summary>
    public Vector2[]? Uv { get; init; }

    /// <summary>面ごとの材質の番号。null なら全部 0。</summary>
    public int[]? Materials { get; init; }

    /// <summary>鋭い辺（EdgeKey）。滑らかな面の間でも法線を区切る。</summary>
    public HashSet<ulong>? SharpEdges { get; init; }

    /// <summary>細分した時に丸めない強さ（0〜1）。</summary>
    public Dictionary<ulong, float>? Creases { get; init; }

    /// <summary>面の向きの差がこれを超える辺を鋭いとみなす（自動スムーズ。ラジアン）。null なら見ない。</summary>
    public float? SharpAngle { get; init; }

    public int FaceCount => FaceStarts.Length - 1;

    public long TriangleCount => Corners.Length - 2L * FaceCount;

    public static readonly BlendMesh Empty = new() { Positions = [], FaceStarts = [0], Corners = [], Smooth = [] };

    public static ulong EdgeKey(int a, int b) => a < b ? (ulong)(uint)a << 32 | (uint)b : (ulong)(uint)b << 32 | (uint)a;

    public BlendMesh WithSharpAngle(float angle) => new()
    {
        Positions = Positions, FaceStarts = FaceStarts, Corners = Corners, Smooth = Smooth, Uv = Uv, Materials = Materials,
        SharpEdges = SharpEdges, Creases = Creases, SharpAngle = angle,
    };

    // ── 法線 ──

    public Vector3[] FaceNormals()
    {
        var normals = new Vector3[FaceCount];
        for (var f = 0; f < normals.Length; f++)
        {
            int s = FaceStarts[f], e = FaceStarts[f + 1];
            var sum = Vector3.Zero;
            var origin = Positions[Corners[s]];
            for (var c = s + 1; c + 1 < e; c++) sum += Vector3.Cross(Positions[Corners[c]] - origin, Positions[Corners[c + 1]] - origin);
            normals[f] = Normalize(sum);
        }
        return normals;
    }

    /// <summary>角の開き（ラジアン）。法線を平均する時の重み。</summary>
    public float CornerAngle(int face, int corner)
    {
        int s = FaceStarts[face], e = FaceStarts[face + 1];
        var p = Positions[Corners[corner]];
        var a = Normalize(Positions[Corners[corner == s ? e - 1 : corner - 1]] - p);
        var b = Normalize(Positions[Corners[corner + 1 == e ? s : corner + 1]] - p);
        return MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1));
    }

    /// <summary>頂点の法線（周りの面の法線を角の開きで重み付けした平均）。</summary>
    public Vector3[] VertexNormals(Vector3[] faceNormals)
    {
        var sum = new Vector3[Positions.Length];
        for (var f = 0; f < FaceCount; f++)
        {
            for (var c = FaceStarts[f]; c < FaceStarts[f + 1]; c++) sum[Corners[c]] += faceNormals[f] * CornerAngle(f, c);
        }
        for (var v = 0; v < sum.Length; v++) sum[v] = Normalize(sum[v]);
        return sum;
    }

    /// <summary>角ごとの法線。平らな面・鋭い辺で区切って平均する。</summary>
    public Vector3[] CornerNormals(CancellationToken ct)
    {
        var faceNormals = FaceNormals();
        var result = new Vector3[Corners.Length];
        bool anySmooth = false, anyFlat = false;
        foreach (var s in Smooth)
        {
            anySmooth |= s;
            anyFlat |= !s;
        }
        if (!anySmooth)
        {
            for (var f = 0; f < FaceCount; f++) result.AsSpan(FaceStarts[f], FaceStarts[f + 1] - FaceStarts[f]).Fill(faceNormals[f]);
            return result;
        }
        if (!anyFlat && SharpAngle is null && SharpEdges is not { Count: > 0 })
        {
            var vertexNormals = VertexNormals(faceNormals);
            for (var c = 0; c < result.Length; c++) result[c] = vertexNormals[Corners[c]];
            return result;
        }
        ct.ThrowIfCancellationRequested();

        // 滑らかにつながる辺の両側の角を同じ組にして、組ごとに足す
        var edges = EdgeTable.Build(this, ct);
        var group = new int[Corners.Length];
        for (var c = 0; c < group.Length; c++) group[c] = c;
        int Root(int c)
        {
            while (group[c] != c) c = group[c] = group[group[c]];
            return c;
        }
        var cosLimit = SharpAngle is { } angle ? MathF.Cos(Math.Clamp(angle, 0, MathF.PI)) : -2f;
        for (var e = 0; e < edges.Count; e++)
        {
            if (edges.Uses[e] != 2) continue;
            int c0 = edges.First[e], c1 = edges.Second[e], f0 = edges.CornerFace[c0], f1 = edges.CornerFace[c1];
            if (!Smooth[f0] || !Smooth[f1]) continue;
            if (Vector3.Dot(faceNormals[f0], faceNormals[f1]) < cosLimit) continue;
            if (SharpEdges is not null && SharpEdges.Contains(EdgeKey(edges.V0[e], edges.V1[e]))) continue;
            int n0 = Next(f0, c0), n1 = Next(f1, c1);
            // 隣り合う面では、同じ辺を逆向きにたどる（同じ向きなら表裏がそろっていないので、つなげない）
            if (Corners[c0] != Corners[n1]) continue;
            group[Root(c0)] = Root(n1);
            group[Root(n0)] = Root(c1);
        }
        for (var f = 0; f < FaceCount; f++)
        {
            for (var c = FaceStarts[f]; c < FaceStarts[f + 1]; c++) result[Root(c)] += faceNormals[f] * CornerAngle(f, c);
        }
        for (var c = 0; c < result.Length; c++)
        {
            if (group[c] == c) result[c] = Normalize(result[c]);
        }
        for (var c = 0; c < result.Length; c++) result[c] = result[Root(c)];
        return result;
    }

    public int Next(int face, int corner) => corner + 1 == FaceStarts[face + 1] ? FaceStarts[face] : corner + 1;

    public static Vector3 Normalize(Vector3 v)
    {
        var length = v.Length();
        return length > 1e-30f && float.IsFinite(length) ? v / length : Vector3.Zero;
    }

    // ── 三角形にする ──

    /// <summary>三角形ごとに 3 つの角の番号。凸の面は扇、凹んだ面は耳切り法。</summary>
    public int[] Triangulate(CancellationToken ct)
    {
        var result = new int[checked((int)TriangleCount * 3)];
        var n = 0;
        var ear = new EarClipper();
        for (var f = 0; f < FaceCount; f++)
        {
            if ((f & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            int s = FaceStarts[f], count = FaceStarts[f + 1] - s;
            if (count == 3)
            {
                result[n++] = s;
                result[n++] = s + 1;
                result[n++] = s + 2;
                continue;
            }
            if (count == 4)
            {
                // 対角線 0-2 で折り返してしまう四角形だけ、1-3 で切る
                Vector3 a = Positions[Corners[s]], b = Positions[Corners[s + 1]], c = Positions[Corners[s + 2]], d = Positions[Corners[s + 3]];
                var flip = Vector3.Dot(Vector3.Cross(b - a, c - a), Vector3.Cross(c - a, d - a)) < 0 ? 1 : 0;
                result[n++] = s + flip;
                result[n++] = s + 1 + flip;
                result[n++] = s + 2 + flip;
                result[n++] = s + flip;
                result[n++] = s + 2 + flip;
                result[n++] = s + (3 + flip) % 4;
                continue;
            }
            ear.Clip(Positions, Corners.AsSpan(s, count), s, result.AsSpan(n, (count - 2) * 3), ct);
            n += (count - 2) * 3;
        }
        return result;
    }
}

/// <summary>辺の表: どの角から始まり、いくつの面が使うか。</summary>
internal sealed class EdgeTable
{
    public int Count { get; private set; }

    /// <summary>角 → その角から次の角への辺。</summary>
    public required int[] CornerEdge { get; init; }

    /// <summary>角 → 面。</summary>
    public required int[] CornerFace { get; init; }
    public required int[] V0 { get; init; }
    public required int[] V1 { get; init; }

    /// <summary>辺を使う 1 つ目・2 つ目の角（無ければ -1）。</summary>
    public required int[] First { get; init; }
    public required int[] Second { get; init; }

    /// <summary>辺を使う面の数。</summary>
    public required int[] Uses { get; init; }

    public static EdgeTable Build(BlendMesh mesh, CancellationToken ct)
    {
        var n = mesh.Corners.Length;
        var table = new EdgeTable
        {
            CornerEdge = new int[n], CornerFace = new int[n], V0 = new int[n], V1 = new int[n], First = new int[n], Second = new int[n], Uses = new int[n],
        };
        var map = new Dictionary<ulong, int>(n / 2 + 1);
        for (var f = 0; f < mesh.FaceCount; f++)
        {
            if ((f & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            for (var c = mesh.FaceStarts[f]; c < mesh.FaceStarts[f + 1]; c++)
            {
                int a = mesh.Corners[c], b = mesh.Corners[mesh.Next(f, c)];
                ref var slot = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(map, BlendMesh.EdgeKey(a, b), out var exists);
                if (!exists)
                {
                    slot = table.Count++;
                    table.V0[slot] = a;
                    table.V1[slot] = b;
                    table.First[slot] = c;
                    table.Second[slot] = -1;
                }
                else if (table.Second[slot] < 0)
                {
                    table.Second[slot] = c;
                }
                table.Uses[slot]++;
                table.CornerEdge[c] = slot;
                table.CornerFace[c] = f;
            }
        }
        return table;
    }
}

/// <summary>多角形を耳切り法で三角形に分ける（作業用の配列を使い回す）。</summary>
internal sealed class EarClipper
{
    /// <summary>これより角の多い凹んだ面は扇で済ませる（手間が角の数の 2 乗に近いため）。</summary>
    private const int MaxCorners = 50_000;

    private Vector2[] _p = [];
    private int[] _next = [];
    private int[] _prev = [];
    private bool[] _reflex = [];

    /// <param name="corners">角の頂点の番号。</param>
    /// <param name="first">最初の角の番号（結果はこれに足した番号）。</param>
    public void Clip(Vector3[] positions, ReadOnlySpan<int> corners, int first, Span<int> result, CancellationToken ct)
    {
        var n = corners.Length;
        if (_p.Length < n)
        {
            _p = new Vector2[n * 2];
            _next = new int[n * 2];
            _prev = new int[n * 2];
            _reflex = new bool[n * 2];
        }
        // 面の向きの一番大きい軸をつぶして平面にする
        var normal = Vector3.Zero;
        var origin = positions[corners[0]];
        for (var i = 1; i + 1 < n; i++) normal += Vector3.Cross(positions[corners[i]] - origin, positions[corners[i + 1]] - origin);
        var abs = Vector3.Abs(normal);
        for (var i = 0; i < n; i++)
        {
            var q = positions[corners[i]] - origin;
            _p[i] = abs.X >= abs.Y && abs.X >= abs.Z ? new Vector2(q.Y, q.Z) * new Vector2(normal.X < 0 ? -1 : 1, 1)
                : abs.Y >= abs.Z ? new Vector2(q.Z, q.X) * new Vector2(normal.Y < 0 ? -1 : 1, 1)
                : new Vector2(q.X, q.Y) * new Vector2(normal.Z < 0 ? -1 : 1, 1);
        }
        Clip(n, first, result, ct);
    }

    /// <summary>平面の多角形（左回り）を分ける。</summary>
    public void Clip(ReadOnlySpan<Vector2> points, Span<int> result, CancellationToken ct)
    {
        var n = points.Length;
        if (_p.Length < n)
        {
            _p = new Vector2[n * 2];
            _next = new int[n * 2];
            _prev = new int[n * 2];
            _reflex = new bool[n * 2];
        }
        points.CopyTo(_p);
        Clip(n, 0, result, ct);
    }

    private static float Cross(Vector2 a, Vector2 b, Vector2 c)
        => (float)(((double)b.X - a.X) * ((double)c.Y - a.Y) - ((double)b.Y - a.Y) * ((double)c.X - a.X));

    private void Clip(int n, int first, Span<int> result, CancellationToken ct)
    {
        var reflexCount = 0;
        for (var i = 0; i < n; i++)
        {
            _next[i] = i + 1 == n ? 0 : i + 1;
            _prev[i] = i == 0 ? n - 1 : i - 1;
        }
        for (var i = 0; i < n; i++)
        {
            _reflex[i] = Cross(_p[_prev[i]], _p[i], _p[_next[i]]) < 0;
            if (_reflex[i]) reflexCount++;
        }
        var w = 0;
        if (reflexCount == 0 || n > MaxCorners)
        {
            for (var i = 1; i + 1 < n; i++)
            {
                result[w++] = first;
                result[w++] = first + i;
                result[w++] = first + i + 1;
            }
            return;
        }
        var current = 0;
        var left = n;
        var tried = 0;
        var steps = 0;
        while (left > 3)
        {
            if ((++steps & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            int a = _prev[current], b = current, c = _next[current];
            // どこも耳にならない（自分と交わる面）ときは、そのまま切って進める
            if (tried <= left && !IsEar(a, b, c, reflexCount))
            {
                current = c;
                tried++;
                continue;
            }
            result[w++] = first + a;
            result[w++] = first + b;
            result[w++] = first + c;
            _next[a] = c;
            _prev[c] = a;
            if (_reflex[b]) reflexCount--;
            Refresh(a, ref reflexCount);
            Refresh(c, ref reflexCount);
            left--;
            tried = 0;
            // 1 つ飛ばして進む（1 点に細い三角形が集まらないように）
            current = _next[c];
        }
        result[w++] = first + _prev[current];
        result[w++] = first + current;
        result[w] = first + _next[current];
    }

    private void Refresh(int i, ref int reflexCount)
    {
        var now = Cross(_p[_prev[i]], _p[i], _p[_next[i]]) < 0;
        if (now == _reflex[i]) return;
        _reflex[i] = now;
        reflexCount += now ? 1 : -1;
    }

    private bool IsEar(int a, int b, int c, int reflexCount)
    {
        Vector2 pa = _p[a], pb = _p[b], pc = _p[c];
        if (_reflex[b] || Cross(pa, pb, pc) < 0) return false;
        if (reflexCount == 0) return true;
        var seen = 0;
        for (var i = _next[c]; i != a && seen < reflexCount; i = _next[i])
        {
            if (!_reflex[i]) continue;
            seen++;
            var p = _p[i];
            // 穴とつなぐ切れ目では同じ位置の点が 2 つあるので、角と同じ位置の点は数えない
            if (p == pa || p == pb || p == pc) continue;
            if (Cross(pa, pb, p) >= 0 && Cross(pb, pc, p) >= 0 && Cross(pc, pa, p) >= 0) return false;
        }
        return true;
    }
}
