using System.Collections.Concurrent;

namespace FileDock.Model3D.Geometry;

/// <summary>
/// 読み込んだ部品から描画用のメッシュを作る。ファイルの法線は使わない:
/// 1. 位置が同じ頂点を溶接する（ビットが同じもの。-0 と 0 は同じ）。溶接で潰れた三角形は捨てる。
/// 2. 頂点ごとに、周りの三角形のうち面の向きの差が折れ角（既定 30°）以内のものの法線を足して、角ごとの法線にする
///    （平面は平らに、曲面は滑らかに）。同じ法線の角は 1 つの描画の頂点にまとめる。
/// 3. 面の向きの差が折れ角を超える辺・三角形が 1 つしか無い辺（境界）・3 つ以上ある辺を輪郭の線にする。
/// 部品が角ごとの法線を持つとき（FBX・Blender）は、それを使う。輪郭の線は、折れていて法線も切れている辺だけにする
/// （粗いメッシュを滑らかに見せているところに、線を引かないため）。
/// </summary>
public static class RenderMeshBuilder
{
    public const double DefaultCreaseAngleDegrees = 30;

    private const float SameNormalDot = 0.9999f;

    public static RenderMesh Build(RawModel model, double creaseAngleDegrees = DefaultCreaseAngleDegrees, CancellationToken cancellationToken = default)
        => Build(model.Parts, creaseAngleDegrees, cancellationToken);

    /// <param name="textures">画素にした画像（ModelTexture → TextureImage）。無い画像は材質の色だけで描く。</param>
    public static RenderMesh Build(IReadOnlyList<ModelPart> parts, double creaseAngleDegrees = DefaultCreaseAngleDegrees, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<ModelTexture, TextureImage>? textures = null)
    {
        var cosCrease = (float)Math.Cos(creaseAngleDegrees * Math.PI / 180);
        var built = new List<PartMesh>(parts.Count);
        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (part.TriangleCount == 0) continue;
            built.Add(BuildPart(part, cosCrease, cancellationToken));
        }

        var vertexCount = built.Sum(p => p.X.Length);
        var indexCount = built.Sum(p => p.Indices.Length);
        var edgeCount = built.Sum(p => p.Edges.Length);
        var x = new float[vertexCount];
        var y = new float[vertexCount];
        var z = new float[vertexCount];
        var nx = new float[vertexCount];
        var ny = new float[vertexCount];
        var nz = new float[vertexCount];
        var r = new float[vertexCount];
        var g = new float[vertexCount];
        var b = new float[vertexCount];
        var indices = new int[indexCount];
        var edges = new int[edgeCount];
        var bounds = BoundingBox.Empty;
        var images = new List<TextureImage>();
        var imageIndex = new Dictionary<TextureImage, int>(ReferenceEqualityComparer.Instance);
        float[]? u = null, v = null;
        int[]? triangleTextures = null;
        if (textures is { Count: > 0 } && built.Any(p => p.U is not null))
        {
            u = new float[vertexCount];
            v = new float[vertexCount];
            triangleTextures = new int[indexCount / 3];
            Array.Fill(triangleTextures, -1);
        }
        int vOff = 0, iOff = 0, eOff = 0;
        foreach (var p in built)
        {
            var n = p.X.Length;
            p.X.CopyTo(x, vOff);
            p.Y.CopyTo(y, vOff);
            p.Z.CopyTo(z, vOff);
            p.NX.CopyTo(nx, vOff);
            p.NY.CopyTo(ny, vOff);
            p.NZ.CopyTo(nz, vOff);
            if (p.VertexMaterials is { } vm)
            {
                for (var i = 0; i < n; i++)
                {
                    var c = p.ColorOf(vm[i]);
                    r[vOff + i] = c.R;
                    g[vOff + i] = c.G;
                    b[vOff + i] = c.B;
                }
            }
            else
            {
                Array.Fill(r, p.Color.R, vOff, n);
                Array.Fill(g, p.Color.G, vOff, n);
                Array.Fill(b, p.Color.B, vOff, n);
            }
            if (u is not null && v is not null && triangleTextures is not null && p is { U: not null, V: not null, VertexMaterials: not null, Materials: not null })
            {
                p.U.CopyTo(u, vOff);
                p.V.CopyTo(v, vOff);
                var ofMaterial = new int[p.Materials.Count];
                for (var m = 0; m < ofMaterial.Length; m++)
                {
                    ofMaterial[m] = -1;
                    if (p.Materials[m].Texture is not { } texture || !textures!.TryGetValue(texture, out var image)) continue;
                    if (!imageIndex.TryGetValue(image, out var id))
                    {
                        imageIndex[image] = id = images.Count;
                        images.Add(image);
                    }
                    ofMaterial[m] = id;
                }
                for (var t = 0; t < p.Indices.Length / 3; t++)
                {
                    var material = p.VertexMaterials[p.Indices[t * 3]];
                    if (material >= 0) triangleTextures[iOff / 3 + t] = ofMaterial[material];
                }
            }
            for (var i = 0; i < p.Indices.Length; i++) indices[iOff + i] = p.Indices[i] + vOff;
            for (var i = 0; i < p.Edges.Length; i++) edges[eOff + i] = p.Edges[i] + vOff;
            bounds = bounds.Union(p.Bounds);
            vOff += n;
            iOff += p.Indices.Length;
            eOff += p.Edges.Length;
        }
        return new RenderMesh(x, y, z, nx, ny, nz, r, g, b, indices, edges, bounds, built.Count)
        {
            U = u,
            V = v,
            TriangleTextures = triangleTextures,
            Textures = images,
        };
    }

    private sealed record PartMesh(float[] X, float[] Y, float[] Z, float[] NX, float[] NY, float[] NZ, int[] Indices, int[] Edges,
        BoundingBox Bounds, ModelColor Color)
    {
        /// <summary>描画の頂点ごとの材質の番号（-1 は材質なし）。材質を持たない部品は null。</summary>
        public int[]? VertexMaterials { get; init; }
        public IReadOnlyList<ModelMaterial>? Materials { get; init; }
        public float[]? U { get; init; }
        public float[]? V { get; init; }

        public ModelColor ColorOf(int material) => Materials is not null && (uint)material < (uint)Materials.Count ? Materials[material].Color : Color;
    }

    private static PartMesh BuildPart(ModelPart part, float cosCrease, CancellationToken ct)
    {
        // 1. 溶接
        var (wx, wy, wz, map) = Weld(part.Positions);
        var nv = wx.Length;
        var src = part.Indices;
        var buffer = new int[src.Length];
        // 残した三角形の、元の番号（角ごとの法線・画像の位置・材質を引くため）
        var attributes = part.CornerNormals is not null || part.CornerTexCoords is not null || part.TriangleMaterials is not null
            ? new CornerAttributes(part, new int[src.Length / 3])
            : null;
        var nt = 0;
        for (var t = 0; t < src.Length; t += 3)
        {
            int i0 = src[t], i1 = src[t + 1], i2 = src[t + 2];
            if ((uint)i0 >= (uint)map.Length || (uint)i1 >= (uint)map.Length || (uint)i2 >= (uint)map.Length) continue;
            int a = map[i0], b = map[i1], c = map[i2];
            if (a < 0 || b < 0 || c < 0 || a == b || b == c || a == c) continue;
            buffer[nt * 3] = a;
            buffer[nt * 3 + 1] = b;
            buffer[nt * 3 + 2] = c;
            if (attributes is not null) attributes.Source[nt] = t / 3;
            nt++;
        }
        var T = buffer.AsSpan(0, nt * 3).ToArray();
        ct.ThrowIfCancellationRequested();

        // 面の法線（面積の重み付き）と単位法線
        var fx = new float[nt];
        var fy = new float[nt];
        var fz = new float[nt];
        var ux = new float[nt];
        var uy = new float[nt];
        var uz = new float[nt];
        Parallel.For(0, nt, t =>
        {
            int a = T[t * 3], b = T[t * 3 + 1], c = T[t * 3 + 2];
            float e1x = wx[b] - wx[a], e1y = wy[b] - wy[a], e1z = wz[b] - wz[a];
            float e2x = wx[c] - wx[a], e2y = wy[c] - wy[a], e2z = wz[c] - wz[a];
            var cx = e1y * e2z - e1z * e2y;
            var cy = e1z * e2x - e1x * e2z;
            var cz = e1x * e2y - e1y * e2x;
            fx[t] = cx;
            fy[t] = cy;
            fz[t] = cz;
            var len = MathF.Sqrt(cx * cx + cy * cy + cz * cz);
            if (len > 0 && float.IsFinite(len))
            {
                ux[t] = cx / len;
                uy[t] = cy / len;
                uz[t] = cz / len;
            }
        });
        ct.ThrowIfCancellationRequested();

        // 頂点 → 角（三角形の番号 * 3 + 角）の表
        var start = new int[nv + 1];
        foreach (var v in T) start[v + 1]++;
        for (var i = 0; i < nv; i++) start[i + 1] += start[i];
        var corners = new int[T.Length];
        var fill = (int[])start.Clone();
        for (var c = 0; c < T.Length; c++) corners[fill[T[c]]++] = c;

        // 2. 角ごとの法線。1 回目は頂点ごとの描画の頂点の数を数え、2 回目に書き込む（角ごとの法線を大きな表に持たないため）
        var uniqueCount = new int[nv];
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, nv, 4096), () => new CornerScratch(), (range, _, s) =>
        {
            for (var v = range.Item1; v < range.Item2; v++)
                uniqueCount[v] = s.Compute(v, start, corners, T, fx, fy, fz, ux, uy, uz, cosCrease, attributes, null);
            return s;
        }, _ => { });
        ct.ThrowIfCancellationRequested();

        var baseIndex = new int[nv + 1];
        for (var v = 0; v < nv; v++) baseIndex[v + 1] = baseIndex[v] + uniqueCount[v];
        var renderCount = baseIndex[nv];
        var rx = new float[renderCount];
        var ry = new float[renderCount];
        var rz = new float[renderCount];
        var rnx = new float[renderCount];
        var rny = new float[renderCount];
        var rnz = new float[renderCount];
        var outIndices = new int[T.Length];
        var output = new CornerOutput(rx, ry, rz, rnx, rny, rnz, outIndices, baseIndex, wx, wy, wz)
        {
            U = attributes?.HasTexCoords == true ? new float[renderCount] : null,
            V = attributes?.HasTexCoords == true ? new float[renderCount] : null,
            Materials = attributes?.HasMaterials == true ? new int[renderCount] : null,
        };
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, nv, 4096), () => new CornerScratch(), (range, _, s) =>
        {
            for (var v = range.Item1; v < range.Item2; v++)
                s.Compute(v, start, corners, T, fx, fy, fz, ux, uy, uz, cosCrease, attributes, output);
            return s;
        }, _ => { });
        ct.ThrowIfCancellationRequested();

        // 3. 輪郭の線
        var edgeLists = new ConcurrentBag<List<int>>();
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, nv, 4096), () => new EdgeScratch(), (range, _, s) =>
        {
            for (var a = range.Item1; a < range.Item2; a++) s.Collect(a, start, corners, T, ux, uy, uz, cosCrease, baseIndex, attributes);
            return s;
        }, s => edgeLists.Add(s.Edges));
        var edgeTotal = edgeLists.Sum(l => l.Count);
        var edges = new int[edgeTotal];
        var eo = 0;
        foreach (var l in edgeLists)
        {
            l.CopyTo(edges, eo);
            eo += l.Count;
        }

        var bounds = BoundingBox.Empty;
        for (var v = 0; v < nv; v++)
        {
            if (uniqueCount[v] == 0) continue;
            bounds = bounds.Include(new System.Numerics.Vector3(wx[v], wy[v], wz[v]));
        }
        return new PartMesh(rx, ry, rz, rnx, rny, rnz, outIndices, edges, bounds, part.Color ?? ModelColor.Default)
        {
            VertexMaterials = output.Materials,
            Materials = part.Materials,
            U = output.U,
            V = output.V,
        };
    }

    /// <summary>部品の角ごとの法線・画像の位置と、三角形ごとの材質を、残した三角形の角の番号で引く。</summary>
    private sealed class CornerAttributes
    {
        private readonly float[]? _normals;
        private readonly float[]? _texCoords;
        private readonly int[]? _materials;
        private readonly int _materialCount;

        public CornerAttributes(ModelPart part, int[] source)
        {
            Source = source;
            if (part.CornerNormals is { } n && n.Length == part.Indices.Length * 3) _normals = n;
            if (part.CornerTexCoords is { } t && t.Length == part.Indices.Length * 2) _texCoords = t;
            if (part.TriangleMaterials is { } m && m.Length == part.TriangleCount && part.Materials is { Count: > 0 }) _materials = m;
            _materialCount = part.Materials?.Count ?? 0;
        }

        public int[] Source { get; }

        public bool HasNormals => _normals is not null;

        public bool HasTexCoords => _texCoords is not null;

        public bool HasMaterials => _materials is not null;

        /// <summary>角の法線（単位の長さ）。無い・長さ 0 なら false。</summary>
        public bool Normal(int corner, out float x, out float y, out float z)
        {
            x = y = z = 0;
            if (_normals is null) return false;
            var i = (Source[corner / 3] * 3 + corner % 3) * 3;
            x = _normals[i];
            y = _normals[i + 1];
            z = _normals[i + 2];
            var length = MathF.Sqrt(x * x + y * y + z * z);
            if (!(length > 1e-6f) || !float.IsFinite(length)) return false;
            x /= length;
            y /= length;
            z /= length;
            return true;
        }

        public (float U, float V) TexCoord(int corner)
        {
            if (_texCoords is null) return default;
            var i = (Source[corner / 3] * 3 + corner % 3) * 2;
            float u = _texCoords[i], v = _texCoords[i + 1];
            return (float.IsFinite(u) ? u : 0, float.IsFinite(v) ? v : 0);
        }

        public int Material(int corner)
        {
            if (_materials is null) return -1;
            var m = _materials[Source[corner / 3]];
            return (uint)m < (uint)_materialCount ? m : -1;
        }
    }

    private sealed record CornerOutput(float[] X, float[] Y, float[] Z, float[] NX, float[] NY, float[] NZ, int[] Indices, int[] Base,
        float[] WX, float[] WY, float[] WZ)
    {
        public float[]? U { get; init; }
        public float[]? V { get; init; }
        public int[]? Materials { get; init; }
    }

    /// <summary>頂点 1 つ分の角の法線を求める作業領域（スレッドごと）。</summary>
    private sealed class CornerScratch
    {
        private float[] _nx = new float[32];
        private float[] _ny = new float[32];
        private float[] _nz = new float[32];
        private int[] _local = new int[32];
        private (float U, float V, int Material)[] _extra = new (float, float, int)[32];

        public int Compute(int v, int[] start, int[] corners, int[] T, float[] fx, float[] fy, float[] fz, float[] ux, float[] uy, float[] uz,
            float cosCrease, CornerAttributes? attributes, CornerOutput? output)
        {
            int s = start[v], e = start[v + 1], d = e - s;
            if (d == 0) return 0;
            if (_nx.Length < d)
            {
                var size = Math.Max(d, _nx.Length * 2);
                _nx = new float[size];
                _ny = new float[size];
                _nz = new float[size];
                _local = new int[size];
                _extra = new (float, float, int)[size];
            }
            var unique = 0;
            for (var i = 0; i < d; i++)
            {
                var ti = corners[s + i] / 3;
                float sx = 0, sy = 0, sz = 0;
                var degenerate = ux[ti] == 0 && uy[ti] == 0 && uz[ti] == 0;
                (float U, float V, int Material) extra = default;
                if (attributes is not null)
                {
                    var (eu, ev) = attributes.TexCoord(corners[s + i]);
                    extra = (eu, ev, attributes.Material(corners[s + i]));
                }
                var given = attributes is not null && attributes.Normal(corners[s + i], out sx, out sy, out sz);
                for (var j = 0; j < d && !given; j++)
                {
                    var tj = corners[s + j] / 3;
                    if (degenerate || i == j || ux[ti] * ux[tj] + uy[ti] * uy[tj] + uz[ti] * uz[tj] >= cosCrease)
                    {
                        sx += fx[tj];
                        sy += fy[tj];
                        sz += fz[tj];
                    }
                }
                var len = MathF.Sqrt(sx * sx + sy * sy + sz * sz);
                if (len > 0 && float.IsFinite(len))
                {
                    sx /= len;
                    sy /= len;
                    sz /= len;
                }
                else
                {
                    sx = ux[ti];
                    sy = uy[ti];
                    sz = uz[ti];
                }
                // 同じ法線の角は 1 つの描画の頂点にまとめる
                var found = -1;
                for (var k = 0; k < i; k++)
                {
                    if (_local[k] < 0) continue;
                    if (_nx[k] * sx + _ny[k] * sy + _nz[k] * sz > SameNormalDot && (attributes is null || _extra[k] == extra))
                    {
                        found = _local[k];
                        break;
                    }
                }
                _nx[i] = sx;
                _ny[i] = sy;
                _nz[i] = sz;
                _extra[i] = extra;
                if (found >= 0)
                {
                    _local[i] = -1;
                    if (output is not null) output.Indices[corners[s + i]] = output.Base[v] + found;
                    continue;
                }
                _local[i] = unique;
                if (output is not null)
                {
                    var id = output.Base[v] + unique;
                    output.Indices[corners[s + i]] = id;
                    output.X[id] = output.WX[v];
                    output.Y[id] = output.WY[v];
                    output.Z[id] = output.WZ[v];
                    output.NX[id] = sx;
                    output.NY[id] = sy;
                    output.NZ[id] = sz;
                    if (output.U is not null) output.U[id] = extra.U;
                    if (output.V is not null) output.V[id] = extra.V;
                    if (output.Materials is not null) output.Materials[id] = extra.Material;
                }
                unique++;
            }
            return unique;
        }
    }

    /// <summary>頂点 a から出る辺（a より大きい番号の頂点へ）を調べる作業領域（スレッドごと）。</summary>
    private sealed class EdgeScratch
    {
        private (int Other, int Tri)[] _pairs = new (int, int)[64];

        public List<int> Edges { get; } = [];

        public void Collect(int a, int[] start, int[] corners, int[] T, float[] ux, float[] uy, float[] uz, float cosCrease, int[] baseIndex,
            CornerAttributes? attributes)
        {
            int s = start[a], e = start[a + 1];
            var n = 0;
            for (var i = s; i < e; i++)
            {
                var c = corners[i];
                var t = c / 3;
                if (ux[t] == 0 && uy[t] == 0 && uz[t] == 0) continue;
                var k = c % 3;
                var b1 = T[t * 3 + (k + 1) % 3];
                var b2 = T[t * 3 + (k + 2) % 3];
                if (n + 2 > _pairs.Length) Array.Resize(ref _pairs, _pairs.Length * 2);
                if (b1 > a) _pairs[n++] = (b1, t);
                if (b2 > a) _pairs[n++] = (b2, t);
            }
            if (n == 0) return;
            Array.Sort(_pairs, 0, n, PairComparer.Instance);
            var i0 = 0;
            while (i0 < n)
            {
                var i1 = i0 + 1;
                while (i1 < n && _pairs[i1].Other == _pairs[i0].Other) i1++;
                var count = i1 - i0;
                bool feature;
                if (count == 2)
                {
                    int t1 = _pairs[i0].Tri, t2 = _pairs[i0 + 1].Tri;
                    feature = ux[t1] * ux[t2] + uy[t1] * uy[t2] + uz[t1] * uz[t2] < cosCrease;
                    if (feature && attributes is { HasNormals: true })
                        feature = NormalsDiffer(attributes, T, t1, t2, a) || NormalsDiffer(attributes, T, t1, t2, _pairs[i0].Other);
                }
                else
                {
                    // 境界（1 つ）か、3 つ以上の三角形が共有する辺
                    feature = true;
                }
                if (feature)
                {
                    Edges.Add(baseIndex[a]);
                    Edges.Add(baseIndex[_pairs[i0].Other]);
                }
                i0 = i1;
            }
        }

        /// <summary>辺の両側の三角形の、頂点 v での法線が切れているか（10° 以上）。</summary>
        private static bool NormalsDiffer(CornerAttributes attributes, int[] T, int t1, int t2, int v)
            => !attributes.Normal(CornerOf(T, t1, v), out var x1, out var y1, out var z1)
                || !attributes.Normal(CornerOf(T, t2, v), out var x2, out var y2, out var z2)
                || x1 * x2 + y1 * y2 + z1 * z2 < 0.985f;

        private static int CornerOf(int[] T, int t, int v) => t * 3 + (T[t * 3] == v ? 0 : T[t * 3 + 1] == v ? 1 : 2);

        private sealed class PairComparer : IComparer<(int Other, int Tri)>
        {
            public static readonly PairComparer Instance = new();

            public int Compare((int Other, int Tri) x, (int Other, int Tri) y) => x.Other.CompareTo(y.Other);
        }
    }

    /// <summary>位置のビットが同じ頂点を 1 つにする。戻り値は溶接後の位置と、元の頂点 → 溶接後の番号（NaN を含む頂点は -1）。</summary>
    internal static (float[] X, float[] Y, float[] Z, int[] Map) Weld(float[] positions)
    {
        var n = positions.Length / 3;
        var map = new int[n];
        var capacity = 16;
        while (capacity < n * 2) capacity <<= 1;
        var table = new int[capacity];
        Array.Fill(table, -1);
        var mask = capacity - 1;
        var ox = new float[n];
        var oy = new float[n];
        var oz = new float[n];
        var count = 0;
        for (var i = 0; i < n; i++)
        {
            float x = positions[i * 3], y = positions[i * 3 + 1], z = positions[i * 3 + 2];
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                map[i] = -1;
                continue;
            }
            // -0 と 0 を同じにする
            if (x == 0) x = 0;
            if (y == 0) y = 0;
            if (z == 0) z = 0;
            var bx = BitConverter.SingleToUInt32Bits(x);
            var by = BitConverter.SingleToUInt32Bits(y);
            var bz = BitConverter.SingleToUInt32Bits(z);
            var h = (bx * 0x9E3779B1u) ^ (by * 0x85EBCA77u) ^ (bz * 0xC2B2AE3Du);
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 13;
            var slot = (int)(h & (uint)mask);
            while (true)
            {
                var existing = table[slot];
                if (existing < 0)
                {
                    table[slot] = count;
                    ox[count] = x;
                    oy[count] = y;
                    oz[count] = z;
                    map[i] = count++;
                    break;
                }
                if (ox[existing] == x && oy[existing] == y && oz[existing] == z)
                {
                    map[i] = existing;
                    break;
                }
                slot = (slot + 1) & mask;
            }
        }
        Array.Resize(ref ox, count);
        Array.Resize(ref oy, count);
        Array.Resize(ref oz, count);
        return (ox, oy, oz, map);
    }
}
