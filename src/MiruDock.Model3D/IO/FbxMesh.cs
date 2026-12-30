using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.IO;

/// <summary>
/// FBX の形（Geometry。6.1 は Model の中）を三角形にしたもの。位置は形の座標のまま（配置は FbxReader が掛ける）。
/// </summary>
internal sealed class FbxMesh
{
    /// <summary>使っている頂点だけの x,y,z。</summary>
    public required double[] Vertices { get; init; }

    public required int[] Indices { get; init; }

    public float[]? Normals { get; init; }

    public float[]? TexCoords { get; init; }

    /// <summary>三角形ごとの、Model につながる材質の順の番号（-1 は無し）。</summary>
    public int[]? Materials { get; init; }

    /// <summary>三角形ごとの、Model に直につながる画像の順の番号（6.1 まで。-1 は無し）。</summary>
    public int[]? Textures { get; init; }

    /// <summary>原点から一番遠い座標の値（配置の違いが目に見えるかの目安）。</summary>
    public required double Radius { get; init; }

    public int TriangleCount => Indices.Length / 3;

    /// <param name="damaged">範囲の外の頂点を指す面などを捨てた。</param>
    /// <returns>面が無ければ null。</returns>
    public static FbxMesh? Read(FbxNode node, CancellationToken ct, out bool damaged)
    {
        damaged = false;
        if (node.Child("Vertices") is not { } vertexNode || node.Child("PolygonVertexIndex") is not { } indexNode) return null;
        var vertices = vertexNode.ReadArray<double>(ct);
        var corners = indexNode.ReadArray<int>(ct);
        var vertexCount = vertices.Length / 3;

        // 三角形の数を先に数える（上限を超えるものに大きな配列を作らない）
        long triangles = 0;
        for (int i = 0, first = 0; i < corners.Length; i++)
        {
            if (corners[i] >= 0) continue;
            triangles += Math.Max(0, i - first - 1);
            first = i + 1;
        }
        ModelLimits.Check(triangles);
        if (triangles == 0)
        {
            damaged = corners.Length > 0;
            return null;
        }

        // 角の番号（PolygonVertexIndex の中の位置）と面の番号で三角形を持ち、法線・UV はその番号で引く
        var triangleCorners = new int[triangles * 3];
        var trianglePolygons = new int[triangles];
        var count = 0;
        var polygon = 0;
        var triangulator = new PolygonTriangulator(vertices, corners);
        var start = 0;
        for (var i = 0; i < corners.Length; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (corners[i] >= 0) continue;
            corners[i] = ~corners[i];
            var n = i - start + 1;
            var usable = true;
            for (var k = start; k <= i && usable; k++)
            {
                var v = corners[k];
                usable = v < vertexCount && double.IsFinite(vertices[v * 3] + vertices[v * 3 + 1] + vertices[v * 3 + 2]);
            }
            if (!usable)
            {
                damaged = true;
            }
            else if (n >= 3)
            {
                triangulator.Triangulate(start, n, triangleCorners.AsSpan(count * 3, (n - 2) * 3), ct);
                trianglePolygons.AsSpan(count, n - 2).Fill(polygon);
                count += n - 2;
            }
            polygon++;
            start = i + 1;
        }
        // 最後の面が閉じていない（途中で切れた）
        if (start < corners.Length) damaged = true;
        if (count == 0) return null;
        if (count < triangles)
        {
            Array.Resize(ref triangleCorners, count * 3);
            Array.Resize(ref trianglePolygons, count);
        }

        var lookup = new Lookup(triangleCorners, trianglePolygons, corners);
        var normals = Layer.Find(node, "LayerElementNormal", "Normals", "NormalsIndex", 3, ct)?.Corners(lookup, ct);
        var uvs = Layer.Find(node, "LayerElementUV", "UV", "UVIndex", 2, ct)?.Corners(lookup, ct);
        var materials = Triangles(node, "LayerElementMaterial", "Materials", lookup, ct);
        var textures = Triangles(node, "LayerElementTexture", "TextureId", lookup, ct);

        // 使う頂点だけを残す（同じ形を何度も置く時に、使わない頂点まで写さない）
        var remap = new int[vertexCount];
        var used = 0;
        var indices = new int[triangleCorners.Length];
        for (var i = 0; i < indices.Length; i++)
        {
            ref var slot = ref remap[corners[triangleCorners[i]]];
            if (slot == 0) slot = ++used;
            indices[i] = slot - 1;
        }
        var compact = new double[used * 3];
        for (var v = 0; v < vertexCount; v++)
        {
            if (remap[v] == 0) continue;
            vertices.AsSpan(v * 3, 3).CopyTo(compact.AsSpan((remap[v] - 1) * 3));
        }
        return new FbxMesh { Vertices = compact, Radius = compact.Max(Math.Abs), Indices = indices, Normals = normals, TexCoords = uvs, Materials = materials, Textures = textures };
    }

    /// <summary>三角形ごとの番号（材質・画像）。番号そのものがデータなので、IndexToDirect でも Direct でも読み方は同じ。</summary>
    private static int[]? Triangles(FbxNode geometry, string element, string data, Lookup lookup, CancellationToken ct)
    {
        if (geometry.Child(element) is not { } node || node.Child(data) is not { } values) return null;
        var mapping = Layer.MappingOf(node);
        if (mapping is Mapping.None) return null;
        var ids = values.ReadArray<int>(ct);
        if (ids.Length == 0) return null;
        var result = new int[lookup.Polygons.Length];
        for (var t = 0; t < result.Length; t++)
        {
            var i = lookup.Index(mapping, t * 3);
            result[t] = i < ids.Length && ids[i] >= 0 ? ids[i] : -1;
        }
        return result;
    }

    private enum Mapping
    {
        None,
        Corner,
        Vertex,
        Polygon,
        All,
    }

    private readonly record struct Lookup(int[] Corners, int[] Polygons, int[] CornerVertices)
    {
        /// <summary>i 番目の三角形の角が、対応付けの何番目のデータを使うか。</summary>
        public int Index(Mapping mapping, int i) => mapping switch
        {
            Mapping.Corner => Corners[i],
            Mapping.Vertex => CornerVertices[Corners[i]],
            Mapping.Polygon => Polygons[i / 3],
            _ => 0,
        };
    }

    /// <summary>法線・UV の組（値の並びと、角・頂点・面との対応）。</summary>
    private sealed class Layer(float[] values, int[]? index, Mapping mapping, int size)
    {
        public static Mapping MappingOf(FbxNode node) => node.Child("MappingInformationType")?.Text(0) switch
        {
            "ByPolygonVertex" => Mapping.Corner,
            "ByVertex" or "ByVertice" => Mapping.Vertex,
            "ByPolygon" => Mapping.Polygon,
            "AllSame" => Mapping.All,
            _ => Mapping.None,
        };

        public static Layer? Find(FbxNode geometry, string element, string data, string indexName, int size, CancellationToken ct)
        {
            if (geometry.Child(element) is not { } node || node.Child(data) is not { } valueNode) return null;
            var mapping = MappingOf(node);
            if (mapping is Mapping.None) return null;
            var values = valueNode.ReadArray<float>(ct);
            if (values.Length < size) return null;
            var direct = node.Child("ReferenceInformationType")?.Text(0) == "Direct";
            var index = direct ? null : node.Child(indexName)?.ReadArray<int>(ct);
            return new Layer(values, index, mapping, size);
        }

        /// <summary>角ごとの値。1 つも引けなければ null（足りない角は 0）。</summary>
        public float[]? Corners(Lookup lookup, CancellationToken ct)
        {
            var result = new float[lookup.Corners.Length * size];
            var any = false;
            for (var c = 0; c < lookup.Corners.Length; c++)
            {
                if ((c & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
                var i = lookup.Index(mapping, c);
                if (index is not null) i = i < index.Length ? index[i] : -1;
                if (i < 0 || (long)(i + 1L) * size > values.Length) continue;
                any = true;
                for (var k = 0; k < size; k++)
                {
                    var v = values[i * size + k];
                    result[c * size + k] = float.IsFinite(v) ? v : 0;
                }
            }
            return any ? result : null;
        }
    }
}
