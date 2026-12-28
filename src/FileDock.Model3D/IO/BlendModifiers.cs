using System.Numerics;

namespace FileDock.Model3D.IO;

/// <summary>
/// 見た目を大きく変えるモディファイア（ミラー・配列・サブディビジョン サーフェス・厚み付け）を、並びの順にメッシュへ当てる。
/// .blend には当てる前の形しか入っていないので、ここで作り直す。対応しないものは飛ばして、種類の名前を Skipped に集める。
/// </summary>
/// <param name="world">物体の配置（ほかの物体を基準にする指定のため）。</param>
/// <param name="curveLength">カーブの物体の長さ（配列の「カーブに合わせる」のため）。分からなければ null。</param>
internal sealed class BlendModifiers(Func<BlendRecord, Matrix4x4> world, Func<BlendRecord, float?> curveLength, CancellationToken ct)
{
    private const int Subsurf = 1, Mirror = 5, Armature = 8, Array = 12, EdgeSplit = 13, Collision = 23, Multires = 29, Surface = 30, Solidify = 33,
        NormalEdit = 50, WeightedNormal = 54, Nodes = 57, UvProject = 15, UvWarp = 45, DataTransfer = 49, Triangulate = 44;

    private const int Realtime = 1;

    /// <summary>細分した後の三角形の上限。超える時は段数を下げる。</summary>
    private const long MaxSubdivided = 2_000_000;

    private const int MaxSubdivisionLevels = 3;

    private static readonly Dictionary<int, string> Names = new()
    {
        [2] = "ラティス", [3] = "カーブ", [4] = "ビルド", [6] = "デシメート", [7] = "波", [9] = "フック", [10] = "ソフトボディ", [11] = "ブーリアン",
        [14] = "ディスプレイス", [16] = "スムーズ", [17] = "キャスト", [18] = "メッシュ変形", [19] = "パーティクル", [20] = "パーティクル インスタンス",
        [21] = "爆発", [22] = "クロス", [24] = "ベベル", [25] = "シュリンクラップ", [26] = "流体", [27] = "マスク", [28] = "シンプル変形",
        [Multires] = "多重解像度", [31] = "流体", [34] = "スクリュー", [35] = "ワープ", [39] = "海洋", [40] = "ダイナミック ペイント", [41] = "リメッシュ",
        [42] = "スキン", [43] = "ラプラシアン スムーズ", [46] = "メッシュ キャッシュ", [47] = "ラプラシアン変形", [48] = "ワイヤーフレーム",
        [51] = "スムーズ（補正）", [52] = "メッシュ シーケンス キャッシュ", [53] = "サーフェス変形", [55] = "溶接", [56] = "流体",
        [Nodes] = "ジオメトリ ノード", [58] = "メッシュのボリューム化", [59] = "ボリューム ディスプレイス", [60] = "ボリュームのメッシュ化",
    };

    /// <summary>反映していないものの日本語名。</summary>
    public SortedSet<string> Skipped { get; } = new(StringComparer.Ordinal);

    public BlendMesh Apply(BlendRecord ob, BlendMesh mesh, int materialCount)
    {
        foreach (var record in ob.List("modifiers"))
        {
            ct.ThrowIfCancellationRequested();
            if (record.Sub("modifier") is not { } common || (common.Int("mode") & Realtime) == 0) continue;
            switch (common.Int("type"))
            {
                case Mirror: mesh = ApplyMirror(ob, record, mesh); break;
                case Array: mesh = ApplyArray(ob, record, mesh); break;
                case Subsurf: mesh = ApplySubsurf(record, mesh); break;
                case Solidify: mesh = ApplySolidify(record, mesh, materialCount); break;
                case Nodes when SmoothAngle(record) is { } angle: mesh = mesh.WithSharpAngle(angle); break;
                case Nodes when record.Pointer("node_group") == 0: break;
                case Multires when record.Int("lvl") == 0: break;
                // 形を変えないもの・骨組み（姿勢は出さない）
                case Armature or EdgeSplit or Collision or Surface or NormalEdit or WeightedNormal or UvProject or UvWarp or DataTransfer or Triangulate: break;
                // 頂点グループの重みだけを変えるもの
                case 36 or 37 or 38: break;
                case var type: Skipped.Add(Names.GetValueOrDefault(type, "その他")); break;
            }
        }
        return mesh;
    }

    /// <summary>4.1 からの自動スムーズ（付属のジオメトリ ノード「Smooth by Angle」）なら、その角度。</summary>
    private static float? SmoothAngle(BlendRecord record)
    {
        if (record.Follow("node_group") is not { } group || !group.IdName.StartsWith("Smooth by Angle", StringComparison.Ordinal)) return null;
        var angle = MathF.PI / 6;
        if (record.Sub("settings")?.Follow("properties")?.Sub("data") is not { } data) return angle;
        foreach (var property in data.List("group"))
        {
            if (property.Text("name") != "Input_1" || property.Sub("data") is not { } value) continue;
            // 数の種類: 2 = float、8 = double（どちらも整数の欄にビットのまま入っている）
            int low = value.Int("val"), high = value.Int("val2");
            if (property.Int("type") == 2) angle = BitConverter.Int32BitsToSingle(low);
            else if (property.Int("type") == 8) angle = (float)BitConverter.Int64BitsToDouble((long)high << 32 | (uint)low);
        }
        return float.IsFinite(angle) ? angle : null;
    }

    // ── ミラー ──

    private BlendMesh ApplyMirror(BlendRecord ob, BlendRecord md, BlendMesh mesh)
    {
        var flag = md.Int("flag");
        var axes = flag >> 3 & 7;
        // 2.4x は軸を番号で持つ
        if (axes == 0) axes = 1 << Math.Clamp(md.Int("axis"), 0, 2);
        if ((flag >> 8 & axes) != 0) Skipped.Add("ミラーの二等分");
        var merge = (flag & 1 << 7) == 0;
        var tolerance = md.Float("tolerance");
        var toLocal = Matrix4x4.Identity;
        var fromLocal = Matrix4x4.Identity;
        if (md.Follow("mirror_ob") is { } reference && Matrix4x4.Invert(world(reference), out var inverse))
        {
            toLocal = world(ob) * inverse;
            if (!Matrix4x4.Invert(toLocal, out fromLocal)) return mesh;
        }
        for (var axis = 0; axis < 3; axis++)
        {
            if ((axes >> axis & 1) == 0) continue;
            var scale = new Vector3(axis == 0 ? -1 : 1, axis == 1 ? -1 : 1, axis == 2 ? -1 : 1);
            mesh = MirrorOnce(mesh, toLocal * Matrix4x4.CreateScale(scale) * fromLocal, merge ? tolerance : -1);
        }
        return mesh;
    }

    private BlendMesh MirrorOnce(BlendMesh mesh, Matrix4x4 matrix, float tolerance)
    {
        var n = mesh.Positions.Length;
        CheckSize(mesh, 2);
        var builder = new Builder(mesh, 2);
        var map = new int[n];
        for (var v = 0; v < n; v++)
        {
            var p = mesh.Positions[v];
            var q = Vector3.Transform(p, matrix);
            if (tolerance >= 0 && Vector3.DistanceSquared(p, q) < tolerance * tolerance)
            {
                // 鏡の上の頂点は 1 つにして、真ん中に置く
                map[v] = v;
                builder.Positions[v] = (p + q) * 0.5f;
            }
            else
            {
                map[v] = builder.Add(q);
            }
        }
        // 鏡の上に丸ごと載っている面は、写しと重なるので足さない
        builder.AddFaces(mesh, map, reverse: true, skip: static (_, all) => all);
        return builder.Build();
    }

    // ── 配列 ──

    private BlendMesh ApplyArray(BlendRecord ob, BlendRecord md, BlendMesh mesh)
    {
        int type = md.Int("offset_type"), flags = md.Int("flags"), count = md.Int("count");
        if (mesh.Positions.Length == 0) return mesh;
        var offset = Vector3.Zero;
        if ((type & 1) != 0) offset += md.Vector("offset");
        if ((type & 2) != 0)
        {
            var (min, max) = (mesh.Positions[0], mesh.Positions[0]);
            foreach (var p in mesh.Positions)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            offset += md.Vector("scale") * (max - min);
        }
        var step = Matrix4x4.CreateTranslation(offset);
        if ((type & 4) != 0 && md.Follow("offset_ob") is { } reference && Matrix4x4.Invert(world(ob), out var inverse))
            step = world(reference) * inverse * step;
        if (md.Pointer("start_cap") != 0 || md.Pointer("end_cap") != 0) Skipped.Add("配列の両端の物体");

        var fit = md.Int("fit_type");
        if (fit != 0)
        {
            var length = md.Float("length");
            if (fit == 2) length = md.Follow("curve_ob") is { } curve ? curveLength(curve) ?? 0 : 0;
            var distance = step.Translation.Length();
            count = distance > 1e-6f ? (int)Math.Min((length + 1e-6) / distance + 1, 1e8) : 1;
        }
        count = Math.Max(count, 1);
        if (count == 1) return mesh;
        CheckSize(mesh, count);

        var n = mesh.Positions.Length;
        var merge = (flags & 1) != 0;
        var distanceLimit = md.Float("merge_dist");
        var twins = merge ? Twins(mesh.Positions, mesh.Positions, step, distanceLimit) : null;
        var builder = new Builder(mesh, count);
        var map = new int[n];
        for (var v = 0; v < n; v++) map[v] = v;
        var matrix = Matrix4x4.Identity;
        for (var i = 1; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            matrix *= step;
            var current = new int[n];
            // 前の写しとつないだ頂点（1）、最初のものとつないだ頂点（2）
            var merged = new byte[n];
            // 最後の写しは、頼まれていれば最初のものともつなぐ
            var closing = merge && (flags & 2) != 0 && i == count - 1 ? Twins(mesh.Positions, mesh.Positions, matrix, distanceLimit) : null;
            for (var v = 0; v < n; v++)
            {
                if (closing is not null && closing[v] >= 0)
                {
                    current[v] = closing[v];
                    merged[v] = 2;
                }
                else if (twins is not null && twins[v] >= 0)
                {
                    current[v] = map[twins[v]];
                    merged[v] = 1;
                }
                else
                {
                    current[v] = builder.Add(Vector3.Transform(mesh.Positions[v], matrix));
                }
            }
            // 丸ごと隣とつながった面は、隣の面と重なるので足さない
            builder.AddFaces(mesh, current, reverse: false, skip: twins is null ? null : (face, _) =>
            {
                var side = merged[mesh.Corners[mesh.FaceStarts[face]]];
                for (var c = mesh.FaceStarts[face] + 1; c < mesh.FaceStarts[face + 1]; c++)
                {
                    if (merged[mesh.Corners[c]] != side) return false;
                }
                return side != 0;
            });
            map = current;
        }
        return builder.Build();
    }

    /// <summary>moved を step で動かした時に、base の近く（limit 以内）に来る頂点の番号。無ければ -1。</summary>
    private int[] Twins(Vector3[] basePositions, Vector3[] moved, Matrix4x4 step, float limit)
    {
        var cell = Math.Max(limit, 1e-6f);
        (long, long, long) Cell(Vector3 p) => ((long)Math.Floor((double)p.X / cell), (long)Math.Floor((double)p.Y / cell), (long)Math.Floor((double)p.Z / cell));
        var head = new Dictionary<(long, long, long), int>();
        var next = new int[basePositions.Length];
        for (var v = 0; v < basePositions.Length; v++)
        {
            var key = Cell(basePositions[v]);
            next[v] = head.TryGetValue(key, out var first) ? first : -1;
            head[key] = v;
        }
        var result = new int[moved.Length];
        for (var v = 0; v < moved.Length; v++)
        {
            if ((v & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            var p = Vector3.Transform(moved[v], step);
            var (x, y, z) = Cell(p);
            var best = -1;
            var bestDistance = limit * limit;
            for (var k = 0; k < 27; k++)
            {
                if (!head.TryGetValue((x + k % 3 - 1, y + k / 3 % 3 - 1, z + k / 9 - 1), out var at)) continue;
                for (; at >= 0; at = next[at])
                {
                    var d = Vector3.DistanceSquared(basePositions[at], p);
                    if (d > bestDistance) continue;
                    best = at;
                    bestDistance = d;
                }
            }
            result[v] = best;
        }
        return result;
    }

    // ── サブディビジョン サーフェス ──

    private BlendMesh ApplySubsurf(BlendRecord md, BlendMesh mesh)
    {
        var levels = Math.Clamp(md.Int("levels"), 0, MaxSubdivisionLevels);
        // 1 段目で角の数だけの四角形になり、その後は 4 倍ずつ
        while (levels > 1 && ((long)mesh.Corners.Length << 2 * (levels - 1)) * 2 > MaxSubdivided) levels--;
        if (mesh.Corners.Length * 2L > ModelLimits.MaxTriangles) return mesh;
        var flags = md.Int("flags");
        return BlendSubdivision.Subdivide(mesh, levels, simple: md.Int("subdivType") == 1, limit: (flags & 64) == 0, Math.Clamp(md.Int("quality", 3), 1, 6), useCreases: (flags & 16) != 0,
            sharpCorners: md.Int("boundary_smooth") == 1, ct);
    }

    // ── 厚み付け ──

    private BlendMesh ApplySolidify(BlendRecord md, BlendMesh mesh, int materialCount)
    {
        const int rim = 1, even = 2, flip = 32, noShell = 64;
        var flags = md.Int("flag");
        var thickness = md.Float("offset");
        if (md.Text("defgrp_name").Length > 0) Skipped.Add("厚み付けの頂点グループ");
        CheckSize(mesh, 4);
        var n = mesh.Positions.Length;
        var faceNormals = mesh.FaceNormals();
        var normals = mesh.VertexNormals(faceNormals);
        if ((flags & even) != 0)
        {
            // 面からの距離が厚みと同じになるように、斜めの頂点ほど遠くへ動かす
            var weight = new float[n];
            var sum = new float[n];
            for (var f = 0; f < mesh.FaceCount; f++)
            {
                for (var c = mesh.FaceStarts[f]; c < mesh.FaceStarts[f + 1]; c++)
                {
                    var v = mesh.Corners[c];
                    var angle = mesh.CornerAngle(f, c);
                    var cos = MathF.Abs(Vector3.Dot(normals[v], faceNormals[f]));
                    weight[v] += angle;
                    sum[v] += angle * (cos < 1e-8f ? 1 : 1 / cos);
                }
            }
            for (var v = 0; v < n; v++)
            {
                if (weight[v] > 0) normals[v] *= sum[v] / weight[v];
            }
        }
        // 元の側と、反対の側（片寄り -1 なら内側へ、1 なら外側へ）
        var back = -((-md.Float("offset_fac", -1) + 1) * 0.5f * thickness);
        var front = thickness + back;
        var builder = new Builder(mesh, 2) { MaterialLimit = Math.Max(materialCount, 1) };
        var map = new int[n];
        var shell = (flags & noShell) == 0;
        for (var v = 0; v < n; v++)
        {
            builder.Positions[v] = mesh.Positions[v] + normals[v] * front;
            map[v] = builder.Add(mesh.Positions[v] + normals[v] * back);
        }
        if (shell) builder.AddFaces(mesh, map, reverse: true, skip: null, md.Int("mat_ofs"));
        if ((flags & rim) != 0)
        {
            var edges = EdgeTable.Build(mesh, ct);
            for (var e = 0; e < edges.Count; e++)
            {
                if (edges.Uses[e] != 1) continue;
                int face = edges.CornerFace[edges.First[e]], c = edges.First[e], d = mesh.Next(face, c);
                builder.AddQuad(mesh, face, (d, false), (c, false), (c, true), (d, true), map, md.Int("mat_ofs_rim"));
            }
        }
        var result = builder.Build();
        // 厚みが負の時は表裏が逆になる
        return (flags & flip) != 0 != thickness < 0 ? Flip(result) : result;
    }

    /// <summary>面を裏返す。</summary>
    private static BlendMesh Flip(BlendMesh mesh)
    {
        var corners = (int[])mesh.Corners.Clone();
        var uv = (Vector2[]?)mesh.Uv?.Clone();
        for (var f = 0; f < mesh.FaceCount; f++)
        {
            int s = mesh.FaceStarts[f], n = mesh.FaceStarts[f + 1] - s;
            corners.AsSpan(s, n).Reverse();
            uv?.AsSpan(s, n).Reverse();
        }
        return new BlendMesh
        {
            Positions = mesh.Positions, FaceStarts = mesh.FaceStarts, Corners = corners, Smooth = mesh.Smooth, Materials = mesh.Materials, Uv = uv,
            SharpEdges = mesh.SharpEdges, Creases = mesh.Creases, SharpAngle = mesh.SharpAngle,
        };
    }

    private static void CheckSize(BlendMesh mesh, long copies)
    {
        ModelLimits.Check(mesh.TriangleCount * copies);
        if ((mesh.Positions.LongLength + mesh.Corners.LongLength) * copies > ModelLimits.MaxTriangles * 6L)
            throw new ModelLoadException("モディファイアを当てた形が大きすぎるため表示しません");
    }

    /// <summary>元のメッシュに、写しを足していく。</summary>
    private sealed class Builder
    {
        private readonly BlendMesh _source;
        private readonly List<int> _starts;
        private readonly List<int> _corners;
        private readonly List<bool> _smooth;
        private List<int>? _materials;
        private readonly List<Vector2>? _uv;
        private HashSet<ulong>? _sharp;
        private Dictionary<ulong, float>? _creases;

        public Builder(BlendMesh source, int copies)
        {
            _source = source;
            Positions = Copy(source.Positions, copies);
            _starts = Copy(source.FaceStarts, copies);
            _corners = Copy(source.Corners, copies);
            _smooth = Copy(source.Smooth, copies);
            _materials = source.Materials is null ? null : Copy(source.Materials, copies);
            _uv = source.Uv is null ? null : Copy(source.Uv, copies);
            _sharp = source.SharpEdges is null ? null : [.. source.SharpEdges];
            _creases = source.Creases is null ? null : new(source.Creases);
        }

        public List<Vector3> Positions { get; }

        public int MaterialLimit { get; init; } = int.MaxValue;

        private static List<T> Copy<T>(T[] source, int copies)
        {
            var list = new List<T>((int)Math.Min((long)source.Length * copies, int.MaxValue / 16));
            list.AddRange(source);
            return list;
        }

        public int Add(Vector3 p)
        {
            Positions.Add(p);
            return Positions.Count - 1;
        }

        /// <summary>mesh の全部の面を、頂点を map で置き換えて足す。</summary>
        /// <param name="skip">足さない面（面の番号、全部の頂点が元と同じか）。</param>
        public void AddFaces(BlendMesh mesh, int[] map, bool reverse, Func<int, bool, bool>? skip, int materialOffset = 0)
        {
            for (var f = 0; f < mesh.FaceCount; f++)
            {
                int s = mesh.FaceStarts[f], e = mesh.FaceStarts[f + 1];
                if (skip is not null)
                {
                    var same = true;
                    for (var c = s; same && c < e; c++) same = map[mesh.Corners[c]] == mesh.Corners[c];
                    if (skip(f, same)) continue;
                }
                for (var i = 0; i < e - s; i++)
                {
                    // 裏返す時も最初の角は同じにする
                    var c = !reverse ? s + i : i == 0 ? s : e - i;
                    _corners.Add(map[mesh.Corners[c]]);
                    _uv?.Add(mesh.Uv is null ? Vector2.Zero : mesh.Uv[c]);
                }
                AddFace(mesh, f, materialOffset);
            }
            if (mesh.SharpEdges is not null)
            {
                _sharp ??= [];
                foreach (var key in mesh.SharpEdges.ToArray()) _sharp.Add(Mapped(key, map));
            }
            if (mesh.Creases is not null)
            {
                _creases ??= [];
                foreach (var (key, value) in mesh.Creases.ToArray()) _creases.TryAdd(Mapped(key, map), value);
            }
        }

        private static ulong Mapped(ulong key, int[] map) => BlendMesh.EdgeKey(map[(int)(key >> 32)], map[(int)(uint)key]);

        private void AddFace(BlendMesh mesh, int face, int materialOffset)
        {
            _starts.Add(_corners.Count);
            _smooth.Add(mesh.Smooth[face]);
            var material = mesh.Materials is null ? 0 : mesh.Materials[face];
            if (materialOffset != 0) material = (int)Math.Clamp((long)material + materialOffset, 0, MaterialLimit - 1);
            if (_materials is null)
            {
                if (material == 0) return;
                _materials = [.. Enumerable.Repeat(0, _smooth.Count - 1)];
            }
            _materials.Add(material);
        }

        /// <summary>縁の四角形。角は（元の角の番号、反対の側か）。</summary>
        public void AddQuad(BlendMesh mesh, int face, (int Corner, bool Other) a, (int Corner, bool Other) b, (int Corner, bool Other) c,
            (int Corner, bool Other) d, int[] map, int materialOffset)
        {
            foreach (var (corner, other) in new[] { a, b, c, d })
            {
                var v = mesh.Corners[corner];
                _corners.Add(other ? map[v] : v);
                _uv?.Add(mesh.Uv is null ? Vector2.Zero : mesh.Uv[corner]);
            }
            AddFace(mesh, face, materialOffset);
        }

        public BlendMesh Build() => new()
        {
            Positions = [.. Positions], FaceStarts = [.. _starts], Corners = [.. _corners], Smooth = [.. _smooth], Materials = _materials?.ToArray(),
            Uv = _uv?.ToArray(), SharpEdges = _sharp, Creases = _creases, SharpAngle = _source.SharpAngle,
        };
    }
}
