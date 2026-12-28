using System.Numerics;

namespace FileDock.Model3D.IO;

/// <summary>
/// .blend の Mesh を読む。持ち方は版で 3 通りあり、新しいものから順に探す:
/// 名前の付いた属性（5.0 からは AttributeStorage、3.5〜4.x は CustomData の層）→ MPoly・MLoop・MVert（2.63〜3.x）→ MFace（2.62 まで）。
/// </summary>
internal static class BlendMeshReader
{
    // CustomData の層の種類
    private const int CdMVert = 0, CdMEdge = 3, CdMFace = 4, CdMTFace = 5, CdInt32 = 11, CdMLoopUv = 16, CdMPoly = 25, CdMLoop = 26, CdCrease = 30,
        CdInt32Pair = 46, CdFloat3 = 48, CdFloat2 = 49, CdBool = 50, CdFloat = 10;

    // AttributeStorage の種類
    private const int AtBool = 0, AtInt32 = 3, AtInt32Pair = 4, AtFloat = 5, AtFloat2 = 6, AtFloat3 = 7;

    private const int MeshAutoSmooth = 1 << 5;
    private const int EdgeSharp = 1 << 9;

    /// <summary>これより遠い頂点を使う面は捨てる（壊れた値。計算があふれる）。</summary>
    private const float MaxCoordinate = 1e12f;

    private readonly record struct EdgeVertices(int A, int B);

    /// <summary>どの要素の属性か。Points・Edges・Faces・Corners の順は AttributeStorage の domain と同じ。</summary>
    private enum Domain
    {
        Point,
        Edge,
        Face,
        Corner,
    }

    private static readonly string[] LayerFields = ["vdata", "edata", "pdata", "ldata"];

    public static BlendMesh Read(BlendRecord me, CancellationToken ct)
    {
        int vertexCount = me.Int("totvert"), edgeCount = me.Int("totedge"), faceCount = me.Int("totpoly"), cornerCount = me.Int("totloop");
        if (vertexCount <= 0) return BlendMesh.Empty;
        var positions = Attribute<Vector3>(me, "position", Domain.Point, AtFloat3, CdFloat3, vertexCount) ?? OldPositions(me, vertexCount);
        if (positions is null) return BlendMesh.Empty;
        ct.ThrowIfCancellationRequested();
        if (faceCount <= 0 || cornerCount <= 0) return ReadOldFaces(me, positions, ct);
        ModelLimits.Check(cornerCount - 2L * faceCount);

        int[] starts, sizes;
        bool[]? smooth = null;
        int[]? materials = null;
        if (me.ReadArray<int>("poly_offset_indices", faceCount + 1L) is { } offsets)
        {
            starts = new int[faceCount];
            sizes = new int[faceCount];
            for (var f = 0; f < faceCount; f++)
            {
                starts[f] = offsets[f];
                sizes[f] = (int)Math.Clamp((long)offsets[f + 1] - offsets[f], 0, int.MaxValue);
            }
        }
        else if (Table(me, "mpoly", Domain.Face, CdMPoly, faceCount) is { } polys)
        {
            starts = polys.Ints("loopstart");
            sizes = polys.Ints("totloop");
            materials = polys.Ints("mat_nr");
            smooth = Array.ConvertAll(polys.Ints("flag"), f => (f & 1) != 0);
        }
        else
        {
            return BlendMesh.Empty;
        }
        var corners = Attribute<int>(me, ".corner_vert", Domain.Corner, AtInt32, CdInt32, cornerCount) ?? Table(me, "mloop", Domain.Corner, CdMLoop, cornerCount)?.Ints("v");
        if (corners is null) return BlendMesh.Empty;
        ct.ThrowIfCancellationRequested();

        materials = Attribute<int>(me, "material_index", Domain.Face, AtInt32, CdInt32, faceCount) ?? materials;
        if (Attribute<byte>(me, "sharp_face", Domain.Face, AtBool, CdBool, faceCount) is { } flat) smooth = Array.ConvertAll(flat, b => b == 0);
        // 印の無い新しいメッシュは全部滑らか
        smooth ??= Filled(faceCount, true);

        var (sharp, creases, angle) = ReadEdges(me, edgeCount, vertexCount);
        return Pack(positions, starts, sizes, corners, smooth, materials, ReadUv(me, cornerCount), sharp, creases, angle, ct);
    }

    private static bool[] Filled(int count, bool value)
    {
        var a = new bool[count];
        Array.Fill(a, value);
        return a;
    }

    /// <summary>番号を確かめながら、面を隙間なく詰める。</summary>
    private static BlendMesh Pack(Vector3[] positions, int[] starts, int[] sizes, int[] corners, bool[] smooth, int[]? materials, Vector2[]? uv,
        HashSet<ulong>? sharp, Dictionary<ulong, float>? creases, float? angle, CancellationToken ct)
    {
        var valid = Array.ConvertAll(positions, p => Vector3.Abs(p) is var a && a.X < MaxCoordinate && a.Y < MaxCoordinate && a.Z < MaxCoordinate);
        var keep = new bool[starts.Length];
        long total = 0;
        var faces = 0;
        for (var f = 0; f < starts.Length; f++)
        {
            int s = starts[f], n = sizes[f];
            var ok = n >= 3 && s >= 0 && (long)s + n <= corners.Length;
            for (var c = 0; ok && c < n; c++) ok = (uint)corners[s + c] < (uint)positions.Length && valid[corners[s + c]];
            if (!ok) continue;
            keep[f] = true;
            faces++;
            total += n;
            // 同じ角を何度も使う壊れた面で、元より大きくならないように
            if (total > corners.Length) throw new ModelLoadException("メッシュのデータが壊れているため表示できません");
        }
        ct.ThrowIfCancellationRequested();
        var newStarts = new int[faces + 1];
        var newCorners = new int[total];
        var newSmooth = new bool[faces];
        var newMaterials = materials is null ? null : new int[faces];
        var newUv = uv is null ? null : new Vector2[total];
        int at = 0, k = 0;
        for (var f = 0; f < starts.Length; f++)
        {
            if (!keep[f]) continue;
            newStarts[k] = at;
            corners.AsSpan(starts[f], sizes[f]).CopyTo(newCorners.AsSpan(at));
            uv?.AsSpan(starts[f], sizes[f]).CopyTo(newUv.AsSpan(at));
            newSmooth[k] = smooth[f];
            if (newMaterials is not null) newMaterials[k] = materials![f];
            at += sizes[f];
            k++;
        }
        newStarts[k] = at;
        return new BlendMesh
        {
            Positions = positions, FaceStarts = newStarts, Corners = newCorners, Smooth = newSmooth, Materials = newMaterials, Uv = newUv,
            SharpEdges = sharp, Creases = creases, SharpAngle = angle,
        };
    }

    // ── 属性を探す ──

    /// <summary>名前の付いた属性（AttributeStorage → CustomData の層の順）。無い・型が違う・短い時は null。</summary>
    private static T[]? Attribute<T>(BlendRecord me, string name, Domain domain, int storageType, int layerType, int count) where T : unmanaged
    {
        if (StoredAttribute(me, a => a.Text("name") == name, domain, storageType) is { } attribute)
        {
            if (attribute.Follow("data") is { } data)
            {
                // 全部同じ値の時は 1 つだけ書かれている
                if (attribute.Int("storage_type") == 1 || data.Int("is_single") != 0)
                {
                    if (data.ReadArray<T>("data", 1) is { } one)
                    {
                        var all = new T[count];
                        Array.Fill(all, one[0]);
                        return all;
                    }
                }
                else if (data.ReadArray<T>("data", count) is { } values)
                {
                    return values;
                }
            }
        }
        foreach (var layer in Layers(me, domain))
        {
            if (layer.Int("type") == layerType && layer.Text("name") == name) return layer.ReadArray<T>("data", count);
        }
        return null;
    }

    private static BlendRecord? StoredAttribute(BlendRecord me, Func<BlendRecord, bool> match, Domain domain, int storageType)
    {
        if (me.Sub("attribute_storage") is not { } storage) return null;
        var n = storage.Int("dna_attributes_num");
        for (var i = 0; i < n; i++)
        {
            if (storage.Follow("dna_attributes", i) is not { } a) break;
            if (a.Int("domain") == (int)domain && a.Int("data_type") == storageType && match(a)) return a;
        }
        return null;
    }

    private static IEnumerable<BlendRecord> Layers(BlendRecord me, Domain domain) => Layers(me, LayerFields[(int)domain]);

    private static IEnumerable<BlendRecord> Layers(BlendRecord me, string field)
    {
        if (me.Sub(field) is not { } data) yield break;
        var n = data.Int("totlayer");
        for (var i = 0; i < n; i++)
        {
            if (data.Follow("layers", i) is not { } layer) yield break;
            yield return layer;
        }
    }

    /// <summary>古い構造体の並び（MVert・MPoly など）。Mesh の欄か、CustomData の層から。</summary>
    private static StructTable? Table(BlendRecord me, string field, Domain domain, int layerType, int count)
        => StructTable.Create(me, field, count)
            ?? Layers(me, domain).Where(l => l.Int("type") == layerType).Select(l => StructTable.Create(l, "data", count)).FirstOrDefault(t => t is not null);

    // ── 個々のデータ ──

    private static Vector3[]? OldPositions(BlendRecord me, int count) => Table(me, "mvert", Domain.Point, CdMVert, count)?.Vectors("co");

    private static Vector2[]? ReadUv(BlendRecord me, int cornerCount)
    {
        // 描画に使う組（無ければ編集中の組、それも無ければ最初の組）
        foreach (var wanted in new[] { me.Text("default_uv_map_attribute"), me.Text("active_uv_map_attribute") })
        {
            if (wanted.Length > 0 && Attribute<Vector2>(me, wanted, Domain.Corner, AtFloat2, CdFloat2, cornerCount) is { } uv) return uv;
        }
        if (StoredAttribute(me, a => !a.Text("name").StartsWith('.'), Domain.Corner, AtFloat2) is { } first
            && Attribute<Vector2>(me, first.Text("name"), Domain.Corner, AtFloat2, CdFloat2, cornerCount) is { } stored) return stored;
        foreach (var type in new[] { CdFloat2, CdMLoopUv })
        {
            var layers = Layers(me, Domain.Corner).Where(l => l.Int("type") == type).ToList();
            if (layers.Count == 0) continue;
            var active = layers[0].Int("active_rnd");
            var layer = layers[(uint)active < (uint)layers.Count ? active : 0];
            var uv = type == CdFloat2 ? layer.ReadArray<Vector2>("data", cornerCount) : StructTable.Create(layer, "data", cornerCount)?.Vectors2("uv");
            if (uv is not null) return uv;
        }
        return StructTable.Create(me, "mloopuv", cornerCount)?.Vectors2("uv");
    }

    private static (HashSet<ulong>? Sharp, Dictionary<ulong, float>? Creases, float? Angle) ReadEdges(BlendRecord me, int edgeCount, int vertexCount)
    {
        // 4.0 までは、自動スムーズが有効な時だけ鋭い辺を使う
        var useSharp = true;
        float? angle = null;
        if (me.File.Version < 401)
        {
            useSharp = (me.Int("flag") & MeshAutoSmooth) != 0;
            if (useSharp) angle = me.Type.Fields.TryGetValue("smoothresh", out var f) && f.Type == "float" ? me.Float("smoothresh") : me.Int("smoothresh") * MathF.PI / 180;
        }
        if (edgeCount <= 0) return (null, null, angle);
        var old = Table(me, "medge", Domain.Edge, CdMEdge, edgeCount);
        var sharpFlags = useSharp ? Attribute<byte>(me, "sharp_edge", Domain.Edge, AtBool, CdBool, edgeCount) : null;
        var creaseValues = Attribute<float>(me, "crease_edge", Domain.Edge, AtFloat, CdFloat, edgeCount)
            ?? Layers(me, Domain.Edge).Where(l => l.Int("type") == CdCrease).Select(l => l.ReadArray<float>("data", edgeCount)).FirstOrDefault(a => a is not null);
        var oldFlags = useSharp && sharpFlags is null ? old?.Ints("flag") : null;
        var oldCreases = creaseValues is null ? old?.Ints("crease") : null;
        if (sharpFlags is null && creaseValues is null && oldFlags is null && oldCreases is null) return (null, null, angle);

        var pairs = Attribute<EdgeVertices>(me, ".edge_verts", Domain.Edge, AtInt32Pair, CdInt32Pair, edgeCount);
        if (pairs is null)
        {
            if (old is null) return (null, null, angle);
            int[] a = old.Ints("v1"), b = old.Ints("v2");
            pairs = new EdgeVertices[edgeCount];
            for (var e = 0; e < edgeCount; e++) pairs[e] = new EdgeVertices(a[e], b[e]);
        }
        HashSet<ulong>? sharp = null;
        Dictionary<ulong, float>? creases = null;
        for (var e = 0; e < edgeCount; e++)
        {
            var (a, b) = pairs[e];
            if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount) continue;
            if (sharpFlags is not null ? sharpFlags[e] != 0 : oldFlags is not null && (oldFlags[e] & EdgeSharp) != 0)
                (sharp ??= []).Add(BlendMesh.EdgeKey(a, b));
            var crease = creaseValues is not null ? creaseValues[e] : oldCreases is not null ? oldCreases[e] / 255f : 0;
            if (crease > 0) (creases ??= [])[BlendMesh.EdgeKey(a, b)] = Math.Min(crease, 1);
        }
        return (sharp, creases, angle);
    }

    /// <summary>2.62 までの三角形・四角形だけの面。</summary>
    private static BlendMesh ReadOldFaces(BlendRecord me, Vector3[] positions, CancellationToken ct)
    {
        var count = me.Int("totface");
        if (count <= 0) return BlendMesh.Empty;
        ModelLimits.Check(count);
        var faces = StructTable.Create(me, "mface", count)
            ?? Layers(me, "fdata").Where(l => l.Int("type") == CdMFace).Select(l => StructTable.Create(l, "data", count)).FirstOrDefault(t => t is not null);
        if (faces is null) return BlendMesh.Empty;
        var v = new[] { faces.Ints("v1"), faces.Ints("v2"), faces.Ints("v3"), faces.Ints("v4") };
        ct.ThrowIfCancellationRequested();

        StructTable? uvTable = null;
        var uvLayers = Layers(me, "fdata").Where(l => l.Int("type") == CdMTFace).ToList();
        if (uvLayers.Count > 0)
        {
            var active = uvLayers[0].Int("active_rnd");
            uvTable = StructTable.Create(uvLayers[(uint)active < (uint)uvLayers.Count ? active : 0], "data", count);
        }
        uvTable ??= StructTable.Create(me, "mtface", count) ?? StructTable.Create(me, "tface", count);

        var starts = new int[count];
        var sizes = new int[count];
        var corners = new int[count * 4];
        var uv = uvTable is null ? null : new Vector2[count * 4];
        for (var f = 0; f < count; f++)
        {
            starts[f] = f * 4;
            // 三角形は 4 つ目が 0（0 番の頂点を使う四角形は、0 が 4 つ目に来ないように書かれている）
            sizes[f] = v[3][f] != 0 ? 4 : 3;
            for (var c = 0; c < 4; c++)
            {
                corners[f * 4 + c] = v[c][f];
                if (uv is not null) uv[f * 4 + c] = new Vector2(uvTable!.Float(f, "uv", c * 2), uvTable.Float(f, "uv", c * 2 + 1));
            }
        }
        var smooth = Array.ConvertAll(faces.Ints("flag"), x => (x & 1) != 0);
        var (sharp, creases, angle) = ReadEdges(me, me.Int("totedge"), positions.Length);
        return Pack(positions, starts, sizes, corners, smooth, faces.Ints("mat_nr"), uv, sharp, creases, angle, ct);
    }

    /// <summary>古い構造体の並び。欄ごとに数の配列にする。</summary>
    private sealed class StructTable
    {
        private readonly BlendFile _file;
        private readonly BlendBlock _block;
        private readonly BlendStruct _type;
        private readonly int _count;

        private StructTable(BlendFile file, BlendBlock block, BlendStruct type, int count)
        {
            _file = file;
            _block = block;
            _type = type;
            _count = count;
        }

        public static StructTable? Create(BlendRecord owner, string field, int count)
            => owner.Follow(field) is { } r && (long)r.Type.Size * count <= r.Block.Length ? new StructTable(owner.File, r.Block, r.Type, count) : null;

        private BlendField? Field(string name, string type)
            => _type.Fields.TryGetValue(name, out var f) && !f.IsPointer && (type != "float" || f.Type == "float") && f.Offset + f.TotalSize <= _type.Size ? f : null;

        public int[] Ints(string name)
        {
            var result = new int[_count];
            if (Field(name, "int") is not { } f) return result;
            var bytes = _file.Bytes(_block);
            for (var i = 0; i < result.Length; i++)
            {
                var s = bytes[(i * _type.Size + f.Offset)..];
                result[i] = f.ElementSize switch
                {
                    1 => s[0],
                    2 => _file.I16(s),
                    4 => _file.I32(s),
                    _ => 0,
                };
            }
            return result;
        }

        public float Float(int row, string name, int index)
            => Field(name, "float") is { } f && index < f.Count ? _file.F32(_file.Bytes(_block)[(row * _type.Size + f.Offset + index * 4)..]) : 0;

        public Vector3[]? Vectors(string name)
        {
            if (Field(name, "float") is not { Count: >= 3 } f) return null;
            var result = new Vector3[_count];
            var bytes = _file.Bytes(_block);
            for (var i = 0; i < result.Length; i++)
            {
                var s = bytes.Slice(i * _type.Size + f.Offset, 12);
                result[i] = new Vector3(_file.F32(s), _file.F32(s[4..]), _file.F32(s[8..]));
            }
            return result;
        }

        public Vector2[]? Vectors2(string name)
        {
            if (Field(name, "float") is not { Count: >= 2 } f) return null;
            var result = new Vector2[_count];
            var bytes = _file.Bytes(_block);
            for (var i = 0; i < result.Length; i++)
            {
                var s = bytes.Slice(i * _type.Size + f.Offset, 8);
                result[i] = new Vector2(_file.F32(s), _file.F32(s[4..]));
            }
            return result;
        }
    }
}
