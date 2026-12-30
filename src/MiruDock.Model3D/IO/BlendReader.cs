using System.IO;
using System.Numerics;
using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.IO;

/// <summary>
/// Blender（.blend）: 有効なシーンの、ビューで見えている物体を、1 つずつ部品にする。Blender が入っていなくても読めるように、ファイルを直接読む。
/// .blend にはモディファイアを当てる前の形と、部品としての配置の値だけが入っているので、配置・モディファイア・法線はここで作り直す。
/// 位置は mm（Blender の 1 は、シーンの単位の設定が無ければ 1 m）、上の軸は Z。拘束とアニメーションは見ない。
/// </summary>
public static class BlendReader
{
    public static RawModel Read(string path, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return Read(stream, path, cancellationToken);
    }

    /// <param name="stream">位置を動かせるストリーム（読み終わると閉じる）。</param>
    /// <param name="path">外の画像を探すための .blend の場所（無ければ探さない）。</param>
    public static RawModel Read(Stream stream, string? path = null, CancellationToken cancellationToken = default)
    {
        using var file = BlendFile.Open(stream, cancellationToken);
        try
        {
            return new SceneReader(file, path, cancellationToken).Read();
        }
        catch (Exception ex) when (ex is OverflowException or InvalidDataException or EndOfStreamException)
        {
            throw new ModelLoadException("Blender のファイルが壊れているため読めません", ex);
        }
    }

    private sealed class SceneReader
    {
        // 物体の種類
        private const int Mesh = 1, Curve = 2;

        private static readonly Dictionary<int, string> OtherKinds = new()
        {
            [3] = "サーフェス", [4] = "テキスト", [5] = "メタボール", [26] = "グリース ペンシル", [27] = "ヘア カーブ", [28] = "点群", [29] = "ボリューム",
            [30] = "グリース ペンシル",
        };

        private const int HideViewport = 1;
        private const int BaseHidden = 1 << 8;
        private const int LayerExclude = 1 << 4, LayerHidden = 1 << 7;
        private const int InstanceVertices = 1 << 4, InstanceCollection = 1 << 8, InstanceFaces = 1 << 9;
        private const int DisplaySolid = 3;

        private const int MaxInstanceDepth = 16;

        /// <summary>物体の配置の数の上限（入れ子のインスタンスで際限なく増やさない）。</summary>
        private const int MaxInstances = 500_000;

        private readonly BlendFile _file;
        private readonly CancellationToken _ct;
        private readonly BlendMaterials _materials;
        private readonly BlendModifiers _modifiers;
        private readonly Dictionary<BlendBlock, Matrix4x4> _worlds = [];
        private readonly Dictionary<BlendBlock, BlendMesh> _data = [];
        private readonly Dictionary<BlendBlock, Template> _templates = [];
        private readonly List<ModelPart> _parts = [];
        private readonly SortedDictionary<string, HashSet<BlendBlock>> _others = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _notes = new(StringComparer.Ordinal);
        private float _scale = 1000;
        private long _triangles;
        private int _instances;

        public SceneReader(BlendFile file, string? path, CancellationToken ct)
        {
            _file = file;
            _ct = ct;
            _materials = new BlendMaterials(path);
            _modifiers = new BlendModifiers(World, CurveLength, ct);
        }

        public RawModel Read()
        {
            var global = _file.Ids("GLOB").FirstOrDefault();
            var scene = global?.Follow("curscene") ?? _file.Ids("SC").FirstOrDefault();
            if (scene?.Sub("unit") is { } unit && unit.Int("system") != 0 && unit.Float("scale_length") is > 0 and var length) _scale = 1000 * length;

            var any = false;
            if (scene is not null)
            {
                foreach (var ob in VisibleObjects(scene, global, () => any = true)) AddObject(ob, Matrix4x4.Identity, 0);
            }
            if (!any)
            {
                // 素材だけのファイル（シーンに何も置いていない）
                foreach (var ob in _file.Ids("OB").Where(o => IsShape(o) && o.Int("type") == Mesh)) AddObject(ob, Matrix4x4.Identity, 0);
                if (_parts.Count == 0)
                {
                    foreach (var me in _file.Ids("ME")) AddPart(me.IdName, BuildTemplate(Data(me, Mesh), null, me), Matrix4x4.Identity);
                }
            }

            var notes = Notes();
            if (_parts.Count == 0)
            {
                throw new ModelLoadException(_others.Count > 0 ? $"表示できる形がありません（{string.Join("・", _others.Select(o => $"{o.Key} {o.Value.Count} 個"))}は表示できません）"
                    : "Blender のファイルに、表示できるメッシュがありません");
            }
            return new RawModel(_parts, ModelFormat.Blend, UpAxis.Z, unitsAssumed: false) { Notes = notes };
        }

        private List<string> Notes()
        {
            var notes = new List<string>();
            if (_modifiers.Skipped.Count > 0) notes.Add($"反映していないモディファイアがあります（{string.Join("・", _modifiers.Skipped)}）");
            if (_others.Count > 0) notes.Add($"表示していない物体があります（{string.Join("・", _others.Select(o => $"{o.Key} {o.Value.Count} 個"))}）");
            notes.AddRange(_notes);
            // ほかのファイルのものは、名前だけのブロックになっている（ブラシなど、形に関係の無いものは数えない）
            if (_file.Ids("ID").Any(r => r.Text("name") is { Length: > 2 } n && n[..2] is "OB" or "ME" or "GR" or "CU" or "MA" or "SC"))
                notes.Add("ほかの .blend を参照している部分は出していません");
            return notes;
        }

        // ── 見えている物体 ──

        private static bool IsShape(BlendRecord ob) => ob.Int("type") is Mesh or Curve || OtherKinds.ContainsKey(ob.Int("type"));

        /// <param name="onAny">シーンに何かの形が置いてある（見えていなくても）と分かった時に呼ぶ。</param>
        private List<BlendRecord> VisibleObjects(BlendRecord scene, BlendRecord? global, Action onAny)
        {
            var result = new List<BlendRecord>();
            void Seen(BlendRecord ob)
            {
                if (IsShape(ob) || (ob.Int("transflag") & InstanceCollection) != 0) onAny();
            }

            var layers = scene.List("view_layers").ToList();
            if (layers.Count == 0)
            {
                // 2.7x まで: 物体とシーンのレイヤー（ビットの並び）が重なるもの
                var mask = scene.Int("lay", -1);
                foreach (var b in scene.List("base"))
                {
                    if (b.Follow("object") is not { } ob) continue;
                    Seen(ob);
                    if ((b.Int("lay", ob.Int("lay", -1)) & mask) != 0 && IsShown(ob)) result.Add(ob);
                }
                return result;
            }

            var current = global?.Pointer("cur_view_layer") ?? 0;
            var layer = layers.FirstOrDefault(l => l.Block.Address == current) ?? layers[0];
            var hidden = new HashSet<BlendBlock>();
            foreach (var b in layer.List("object_bases"))
            {
                if (b.Follow("object") is not { } ob) continue;
                Seen(ob);
                if ((b.Int("flag") & BaseHidden) != 0) hidden.Add(ob.Block);
            }
            var added = new HashSet<BlendBlock>();
            var visited = 0;
            void Walk(IEnumerable<BlendRecord> collections, int depth)
            {
                if (depth > 64) return;
                foreach (var item in collections)
                {
                    if (++visited > MaxInstances) return;
                    if (item.Follow("collection") is not { } collection) continue;
                    var flag = item.Int("flag");
                    // 目のマークと「ビューポートで隠す」は子にも及ぶ。除外は、子ごとに書かれている
                    if ((flag & LayerHidden) != 0 || (collection.Int("flag") & HideViewport) != 0) continue;
                    if ((flag & LayerExclude) == 0)
                    {
                        foreach (var entry in collection.List("gobject"))
                        {
                            if (entry.Follow("ob") is { } ob && IsShown(ob) && !hidden.Contains(ob.Block) && added.Add(ob.Block)) result.Add(ob);
                        }
                    }
                    Walk(item.List("layer_collections"), depth + 1);
                }
            }
            Walk(layer.List("layer_collections"), 0);
            return result;
        }

        private static bool IsShown(BlendRecord ob) => ((ob.Has("visibility_flag") ? ob.Int("visibility_flag") : ob.Int("restrictflag")) & HideViewport) == 0;

        private void AddObject(BlendRecord ob, Matrix4x4 parent, int depth)
        {
            _ct.ThrowIfCancellationRequested();
            if (++_instances > MaxInstances) throw new ModelLoadException("物体が多すぎるため表示しません");
            var transform = World(ob) * parent;
            var flags = ob.Int("transflag");
            if ((flags & InstanceCollection) != 0 && depth < MaxInstanceDepth && ob.Follow("dup_group") is { } collection)
                AddCollection(collection, Matrix4x4.CreateTranslation(-collection.Vector("dupli_ofs")) * transform, depth + 1);
            if ((flags & (InstanceVertices | InstanceFaces)) != 0) _notes.Add("頂点・面ごとの複製は出していません");

            var type = ob.Int("type");
            if (!IsShape(ob) || ob.Int("dt", DisplaySolid) is > 0 and < DisplaySolid) return;
            if (OtherKinds.TryGetValue(type, out var kind))
            {
                if (!_others.TryGetValue(kind, out var set)) _others[kind] = set = [];
                set.Add(ob.Block);
                return;
            }
            if (!_templates.TryGetValue(ob.Block, out var template))
            {
                template = Template.Empty;
                if (ob.Follow("data") is { } data && (type == Mesh ? data.Type.Name == "Mesh" : data.Type.Name == "Curve"))
                    template = BuildTemplate(_modifiers.Apply(ob, Data(data, type), MaterialCount(ob, data)), ob, data);
                _templates[ob.Block] = template;
            }
            AddPart(ob.IdName, template, transform);
        }

        private void AddCollection(BlendRecord collection, Matrix4x4 transform, int depth)
        {
            var pending = new Stack<(BlendRecord Collection, int Depth)>();
            pending.Push((collection, 0));
            var added = new HashSet<BlendBlock>();
            var visited = new HashSet<BlendBlock>();
            while (pending.TryPop(out var item))
            {
                if (item.Depth > 64 || !visited.Add(item.Collection.Block) || (item.Depth > 0 && (item.Collection.Int("flag") & HideViewport) != 0)) continue;
                foreach (var entry in item.Collection.List("gobject"))
                {
                    if (entry.Follow("ob") is { } ob && IsShown(ob) && added.Add(ob.Block)) AddObject(ob, transform, depth);
                }
                foreach (var child in item.Collection.List("children"))
                {
                    if (child.Follow("collection") is { } c) pending.Push((c, item.Depth + 1));
                }
            }
        }

        // ── 配置 ──

        /// <summary>物体の配置（親をたどって計算する。新しい版は計算した結果を保存しないため）。行ベクトルに右から掛ける形。</summary>
        private Matrix4x4 World(BlendRecord ob)
        {
            if (_worlds.TryGetValue(ob.Block, out var known)) return known;
            var chain = new List<BlendRecord>();
            var seen = new HashSet<BlendBlock>();
            var top = Matrix4x4.Identity;
            for (var o = ob; o is not null && seen.Add(o.Block); o = o.Follow("parent"))
            {
                if (_worlds.TryGetValue(o.Block, out top)) break;
                top = Matrix4x4.Identity;
                chain.Add(o);
            }
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                var o = chain[i];
                var world = Local(o);
                if (o.Pointer("parent") != 0) world = world * Matrix(o, "parentinv") * top;
                _worlds[o.Block] = top = world;
            }
            return top;
        }

        private static Matrix4x4 Matrix(BlendRecord o, string name)
        {
            float V(int i) => o.Float(name, i % 5 == 0 ? 1 : 0, i);
            // Blender は列ごとに並べるので、そのまま行ベクトルの形になる
            return new Matrix4x4(V(0), V(1), V(2), V(3), V(4), V(5), V(6), V(7), V(8), V(9), V(10), V(11), V(12), V(13), V(14), V(15));
        }

        private static Matrix4x4 Local(BlendRecord o)
        {
            var scale = o.Vector("size", Vector3.One) * o.Vector("dscale", Vector3.One);
            var mode = o.Int("rotmode", 1);
            var rotation = mode switch
            {
                0 => Matrix4x4.CreateFromQuaternion(Quat(o, "quat")) * Matrix4x4.CreateFromQuaternion(Quat(o, "dquat")),
                -1 => AxisAngle(o.Vector("rotAxis"), o.Float("rotAngle")) * AxisAngle(o.Vector("drotAxis"), o.Float("drotAngle")),
                _ => Euler(o.Vector("rot"), mode) * Euler(o.Vector("drot"), mode),
            };
            return Matrix4x4.CreateScale(scale) * rotation * Matrix4x4.CreateTranslation(o.Vector("loc") + o.Vector("dloc"));
        }

        private static Quaternion Quat(BlendRecord o, string name)
        {
            var q = new Quaternion(o.Float(name, 0, 1), o.Float(name, 0, 2), o.Float(name, 0, 3), o.Float(name, 1));
            return q.LengthSquared() > 1e-20f ? Quaternion.Normalize(q) : Quaternion.Identity;
        }

        private static Matrix4x4 AxisAngle(Vector3 axis, float angle)
        {
            axis = BlendMesh.Normalize(axis);
            return axis == Vector3.Zero ? Matrix4x4.Identity : Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromAxisAngle(axis, angle));
        }

        private static Matrix4x4 Euler(Vector3 r, int order)
        {
            Matrix4x4 x = Matrix4x4.CreateRotationX(r.X), y = Matrix4x4.CreateRotationY(r.Y), z = Matrix4x4.CreateRotationZ(r.Z);
            return order switch
            {
                2 => x * z * y,
                3 => y * x * z,
                4 => y * z * x,
                5 => z * x * y,
                6 => z * y * x,
                _ => x * y * z,
            };
        }

        private float? CurveLength(BlendRecord ob)
        {
            if (ob.Int("type") != Curve || ob.Follow("data") is not { } data || data.Type.Name != "Curve") return null;
            var scale = Vector3.TransformNormal(Vector3.One / MathF.Sqrt(3), World(ob)).Length();
            return BlendCurveBuilder.Length(data, _ct) * scale;
        }

        // ── 部品 ──

        private BlendMesh Data(BlendRecord data, int type)
        {
            if (_data.TryGetValue(data.Block, out var mesh)) return mesh;
            mesh = type == Mesh ? BlendMeshReader.Read(data, _ct) : BlendCurveBuilder.Build(data, _modifiers.Skipped, _ct);
            _data[data.Block] = mesh;
            return mesh;
        }

        private static int MaterialCount(BlendRecord? ob, BlendRecord data) => Math.Clamp(Math.Max(ob?.Int("totcol") ?? 0, data.Int("totcol")), 0, short.MaxValue);

        /// <summary>配置を当てる前の部品（同じ物体のインスタンスの間で使い回す）。</summary>
        private sealed record Template(Vector3[] Positions, int[] Indices, Vector3[] Normals, float[]? Uv, int[]? TriangleMaterials, IReadOnlyList<ModelMaterial>? Materials)
        {
            public static readonly Template Empty = new([], [], [], null, null, null);
        }

        private Template BuildTemplate(BlendMesh mesh, BlendRecord? ob, BlendRecord data)
        {
            if (mesh.FaceCount == 0) return Template.Empty;
            ModelLimits.Check(_triangles + mesh.TriangleCount);
            var cornerNormals = mesh.CornerNormals(_ct);
            var triangles = mesh.Triangulate(_ct);
            var remap = new int[mesh.Positions.Length];
            var positions = new List<Vector3>(remap.Length);
            var indices = new int[triangles.Length];
            var normals = new Vector3[triangles.Length];
            var uv = mesh.Uv is null ? null : new float[triangles.Length * 2];
            for (var i = 0; i < triangles.Length; i++)
            {
                var corner = triangles[i];
                ref var v = ref remap[mesh.Corners[corner]];
                if (v == 0)
                {
                    positions.Add(mesh.Positions[mesh.Corners[corner]]);
                    v = positions.Count;
                }
                indices[i] = v - 1;
                normals[i] = cornerNormals[corner];
                if (uv is null) continue;
                var t = mesh.Uv![corner];
                uv[i * 2] = float.IsFinite(t.X) ? t.X : 0;
                uv[i * 2 + 1] = float.IsFinite(t.Y) ? t.Y : 0;
            }

            var count = MaterialCount(ob, data);
            int[]? triangleMaterials = null;
            List<ModelMaterial>? materials = null;
            if (count > 0)
            {
                // 空の枠は -1（材質なし）
                materials = [];
                var slots = new int[count];
                var numbers = new Dictionary<BlendBlock, int>();
                for (var i = 0; i < count; i++)
                {
                    slots[i] = -1;
                    if (Material(ob, data, i) is not { } ma || ma.Type.Name != "Material") continue;
                    if (!numbers.TryGetValue(ma.Block, out slots[i]))
                    {
                        slots[i] = numbers[ma.Block] = materials.Count;
                        materials.Add(_materials.Get(ma));
                    }
                }
                if (materials.Count > 0)
                {
                    triangleMaterials = new int[triangles.Length / 3];
                    var t = 0;
                    for (var f = 0; f < mesh.FaceCount; f++)
                    {
                        var slot = slots[mesh.Materials is null ? 0 : Math.Clamp(mesh.Materials[f], 0, count - 1)];
                        for (var n = mesh.FaceStarts[f + 1] - mesh.FaceStarts[f] - 2; n > 0; n--) triangleMaterials[t++] = slot;
                    }
                }
            }
            return new Template([.. positions], indices, normals, uv, triangleMaterials, triangleMaterials is null ? null : materials);
        }

        /// <summary>材質の枠 1 つ。物体が持つか、メッシュが持つかは枠ごとに決まっている。</summary>
        private static BlendRecord? Material(BlendRecord? ob, BlendRecord data, int slot)
        {
            if (ob is not null && slot < ob.Int("totcol"))
            {
                var own = ob.Pointer("matbits") != 0
                    ? ob.ReadArray<byte>("matbits", ob.Int("totcol")) is { } bits && bits[slot] != 0
                    : slot < 16 && (ob.Int("colbits") >> slot & 1) != 0;
                if (own) return ob.FollowIndirect("mat", slot);
            }
            return data.FollowIndirect("mat", slot);
        }

        private void AddPart(string name, Template template, Matrix4x4 transform)
        {
            if (template.Indices.Length == 0) return;
            _triangles += template.Indices.Length / 3;
            ModelLimits.Check(_triangles);
            var matrix = transform * Matrix4x4.CreateScale(_scale);
            var positions = new float[template.Positions.Length * 3];
            for (var i = 0; i < template.Positions.Length; i++)
            {
                var p = Vector3.Transform(template.Positions[i], matrix);
                positions[i * 3] = p.X;
                positions[i * 3 + 1] = p.Y;
                positions[i * 3 + 2] = p.Z;
            }
            // 法線は逆行列の転置で動かす（潰れた配置では、面の向きで補ってもらう）
            var linear = transform;
            linear.Translation = Vector3.Zero;
            var normalMatrix = Matrix4x4.Invert(linear, out var inverse) ? Matrix4x4.Transpose(inverse) : default;
            var normals = new float[template.Normals.Length * 3];
            for (var i = 0; i < template.Normals.Length; i++)
            {
                var n = BlendMesh.Normalize(Vector3.TransformNormal(template.Normals[i], normalMatrix));
                normals[i * 3] = n.X;
                normals[i * 3 + 1] = n.Y;
                normals[i * 3 + 2] = n.Z;
            }
            int[] indices = template.Indices;
            var uv = template.Uv;
            if (linear.GetDeterminant() < 0)
            {
                // 鏡像では表裏が入れ替わるので、三角形の向きを戻す
                indices = (int[])indices.Clone();
                uv = (float[]?)uv?.Clone();
                for (var t = 0; t < indices.Length; t += 3)
                {
                    (indices[t + 1], indices[t + 2]) = (indices[t + 2], indices[t + 1]);
                    Swap(normals, t, 3);
                    if (uv is not null) Swap(uv, t, 2);
                }
            }
            _parts.Add(new ModelPart(name, positions, indices, null)
            {
                CornerNormals = normals, CornerTexCoords = uv, TriangleMaterials = template.TriangleMaterials, Materials = template.Materials,
            });
        }

        /// <summary>三角形の 2 つ目と 3 つ目の角の値を入れ替える。</summary>
        private static void Swap(float[] values, int triangle, int size)
        {
            for (var k = 0; k < size; k++)
                (values[(triangle + 1) * size + k], values[(triangle + 2) * size + k]) = (values[(triangle + 2) * size + k], values[(triangle + 1) * size + k]);
        }
    }
}
