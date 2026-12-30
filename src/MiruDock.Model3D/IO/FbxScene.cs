using System.Runtime.InteropServices;
using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.IO;

/// <summary>節の木から、物（Model・形・材質・画像）とそのつながり（Connections）を取り出し、置いた形にする。</summary>
internal sealed class FbxScene
{
    /// <summary>名前か番号で指される物。7.x は番号、6.1 は「種類::名前」で互いを指す。</summary>
    private sealed class Item(FbxNode node, string type)
    {
        public FbxNode Node { get; } = node;

        /// <summary>Mesh・LimbNode・LodGroup・Skin など。</summary>
        public string Type { get; } = type;

        /// <summary>つながる先（子）。順番に意味がある（材質の番号・LOD の段）。</summary>
        public List<(Item Item, string? Property)> Children { get; } = [];

        public Item? ParentModel { get; set; }

        public Placement? Placement { get; set; }

        public FbxProperties? Properties { get; set; }
    }

    /// <summary>Model の全体の配置。大きさの受け継ぎ方（InheritType）のために、回転と、親から受け継ぐ拡大縮小を分けて持つ。</summary>
    private sealed record Placement(FbxMatrix Global, FbxMatrix GlobalRotation, (double X, double Y, double Z) LocalScale, bool Visible, bool Show, bool Drawn);

    private sealed record Image(ModelTexture? Texture, bool Swap, double ScaleU, double ScaleV, double OffsetU, double OffsetV)
    {
        public bool ChangesTexCoords => Swap || ScaleU != 1 || ScaleV != 1 || OffsetU != 0 || OffsetV != 0;
    }

    private readonly FbxDocument _document;
    private readonly string _name;
    private readonly string? _path;
    private readonly CancellationToken _ct;
    private readonly List<Item> _items = [];
    private readonly Dictionary<string, FbxProperties> _templates = new(StringComparer.Ordinal);
    private readonly Dictionary<Item, FbxMesh?> _meshes = [];
    private readonly Dictionary<Item, (ModelMaterial Material, Image? Image)> _materials = [];
    private readonly Dictionary<Item, Image?> _images = [];
    private readonly Dictionary<Item, ModelTexture?> _embeddedTextures = [];
    private readonly Dictionary<string, Item> _embedded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModelTexture> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missingImages = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>LOD のグループの、出す段（グループでなければ null）。</summary>
    private readonly Dictionary<Item, Item?> _finestLevels = [];
    private int _curvedSurfaces;
    private int _coarseLevels;

    public FbxScene(FbxDocument document, string name, string? path, CancellationToken ct)
    {
        _document = document;
        _name = name;
        _path = path;
        _ct = ct;
        ReadTemplates();
        ReadObjects();
    }

    public RawModel Build()
    {
        var (toModel, up) = ReadAxesAndUnit();
        var parts = new List<ModelPart>();
        long triangles = 0;
        var hidden = false;
        foreach (var item in _items)
        {
            if (item.Node.Name != "Model") continue;
            _ct.ThrowIfCancellationRequested();
            var geometry = GeometryOf(item);
            if (geometry is null) continue;
            var placement = Place(item);
            if (!placement.Visible || !placement.Show)
            {
                hidden = true;
                continue;
            }
            if (!placement.Drawn) continue;
            if (Mesh(geometry) is not { } mesh) continue;
            triangles += mesh.TriangleCount;
            ModelLimits.Check(triangles);
            if (BuildPart(item, mesh, toModel * SkinPlacement(geometry, mesh, placement.Global)) is { } part) parts.Add(part);
            else _document.Damaged = true;
        }
        if (parts.Count == 0) throw Nothing(hidden);

        var notes = new List<string>();
        if (_document.Damaged) notes.Add("ファイルの一部が壊れているため、読めた分だけを表示しています");
        if (_curvedSurfaces > 0) notes.Add($"NURBS・パッチの曲面 {_curvedSurfaces:N0} 個は表示していません");
        if (_coarseLevels > 0) notes.Add($"遠くから見る時用の粗い形（LOD）{_coarseLevels:N0} 個は表示していません");
        if (_missingImages.Count > 0) notes.Add($"画像 {_missingImages.Count:N0} 個が見つからないため、材質の色で表示しています");
        return new RawModel(parts, ModelFormat.Fbx, up, unitsAssumed: false) { Notes = notes };
    }

    private ModelLoadException Nothing(bool hidden)
    {
        if (hidden) return new ModelLoadException("FBX の中のメッシュがすべて非表示に設定されています");
        if (_curvedSurfaces > 0) return new ModelLoadException("NURBS・パッチの曲面だけの FBX は表示できません");
        if (_document.Damaged) return new ModelLoadException("FBX のファイルが壊れているため表示できません");
        if (_document.Version is > 0 and < 6000) return new ModelLoadException("古い版の FBX（6.0 より前）は表示できません");
        return new ModelLoadException("FBX に面がありません（骨・動き・カメラだけのファイルなど）");
    }

    // ───────── 物とつながり ─────────

    private void ReadTemplates()
    {
        if (_document.Root.Child("Definitions") is not { } definitions) return;
        foreach (var type in definitions.Children)
        {
            if (type.Name == "ObjectType" && type.Text(0) is { } name && type.Child("PropertyTemplate") is { } template)
                _templates[name] = new FbxProperties(template, null);
        }
    }

    private void ReadObjects()
    {
        if (_document.Root.Child("Objects") is not { } objects) return;
        var byNumber = new Dictionary<long, Item>();
        var byName = new Dictionary<string, Item>(StringComparer.Ordinal);
        foreach (var node in objects.Children)
        {
            if (node.Name is not ("Model" or "Geometry" or "Material" or "Texture" or "LayeredTexture" or "Video" or "NodeAttribute" or "Deformer")) continue;
            var values = node.Values;
            if (values.Length == 0) continue;
            var item = new Item(node, node.Text(values.Length - 1) ?? string.Empty);
            _items.Add(item);
            if (values[0].Kind == FbxValueKind.Integer) byNumber[values[0].Integer] = item;
            else if (node.Text(0) is { } key) byName[key] = item;
            if (node.Name == "Video" && node.Child("Content") is not null)
            {
                foreach (var file in new[] { node.Child("RelativeFilename")?.Text(0), node.Child("FileName")?.Text(0), node.Child("Filename")?.Text(0) })
                {
                    if (!string.IsNullOrEmpty(file)) _embedded.TryAdd(FileNameOf(file), item);
                }
            }
        }

        if (_document.Root.Child("Connections") is not { } connections) return;
        foreach (var c in connections.Children)
        {
            // C: "OO", 子, 親 ／ C: "OP", 子, 親, "設定の名前"（6.1 は Connect:）
            var v = c.Values;
            if (v.Length < 3 || Find(c, v, 1) is not { } child || Find(c, v, 2) is not { } parent) continue;
            parent.Children.Add((child, c.Text(0) == "OP" ? c.Text(3) : null));
            if (child.Node.Name == "Model" && parent.Node.Name == "Model") child.ParentModel ??= parent;
        }

        Item? Find(FbxNode c, FbxValue[] v, int index)
            => v[index].Kind == FbxValueKind.Integer ? byNumber.GetValueOrDefault(v[index].Integer)
                : c.Text(index) is { } key ? byName.GetValueOrDefault(key) : null;
    }

    private FbxProperties Properties(Item item)
        => item.Properties ??= new FbxProperties(item.Node, _templates.GetValueOrDefault(item.Node.Name));

    private static string NameOf(FbxNode node)
    {
        // バイナリは「名前\0\x01種類」、ASCII は「種類::名前」。7.x は先頭に番号が付く
        var raw = node.Values is [{ Kind: FbxValueKind.Integer }, ..] ? node.Text(1) : node.Text(0);
        if (raw is null) return string.Empty;
        var zero = raw.IndexOf('\0');
        if (zero >= 0) return raw[..zero];
        var colons = raw.IndexOf("::", StringComparison.Ordinal);
        return colons >= 0 ? raw[(colons + 2)..] : raw;
    }

    private static string FileNameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>Model の形。6.1 は Model の節の中に直に書いてある。メッシュでない曲面は数だけ数える。</summary>
    private Item? GeometryOf(Item model)
    {
        if (HasMesh(model.Node)) return model;
        foreach (var (child, _) in model.Children)
        {
            if (child.Node.Name == "Geometry" && HasMesh(child.Node)) return child;
        }
        if (IsSurface(model.Type) || model.Children.Any(c => c.Item.Node.Name == "Geometry" && IsSurface(c.Item.Type))) _curvedSurfaces++;
        return null;

        static bool HasMesh(FbxNode node) => node.Child("PolygonVertexIndex") is not null && node.Child("Vertices") is not null;

        static bool IsSurface(string type) => type is "Nurb" or "Nurbs" or "NurbsSurface" or "TrimNurbsSurface" or "Patch" or "Boundary";
    }

    private FbxMesh? Mesh(Item geometry)
    {
        if (_meshes.TryGetValue(geometry, out var mesh)) return mesh;
        mesh = FbxMesh.Read(geometry.Node, _ct, out var damaged);
        if (damaged) _document.Damaged = true;
        _meshes[geometry] = mesh;
        return mesh;
    }

    // ───────── 単位と軸 ─────────

    /// <summary>ファイルの座標（向きと単位はファイルが決める）を、mm の Y が上か Z が上の座標にする行列。</summary>
    private (FbxMatrix ToModel, UpAxis Up) ReadAxesAndUnit()
    {
        // 6.1 は Objects の中にある
        var node = _document.Root.Child("GlobalSettings") ?? _document.Root.Child("Objects")?.Child("GlobalSettings");
        var settings = node is null ? FbxProperties.Empty : new FbxProperties(node, null);
        // UnitScaleFactor は「1 単位が何 cm か」
        var unit = settings.Number("UnitScaleFactor") is { } u and > 0 ? u * 10 : 10;

        var up = settings.Int("UpAxis", 1);
        var coord = settings.Int("CoordAxis", 0);
        var front = settings.Int("FrontAxis", 2);
        if (up is < 0 or > 2)
        {
            up = 1;
            coord = 0;
        }
        var coordSign = settings.Int("CoordAxisSign", 1);
        if (coord is < 0 or > 2 || coord == up)
        {
            // 右の軸が決まらない時は、上でも手前でもない残りの軸
            coord = front is >= 0 and <= 2 && front != up ? 3 - up - front : (up + 2) % 3;
            coordSign = 1;
        }
        // 右（CoordAxis）を X、上（UpAxis）を Y か Z に回す。手前の向きは残りの 2 つから決め、FrontAxis とは突き合わせない:
        // 左手系と書いてあるファイルも裏返さない（FBX SDK の軸の変換も Blender も回すだけ。向きを間違えて書くソフトがあるため）
        var right = Axis(coord, coordSign);
        var top = Axis(up, settings.Int("UpAxisSign", 1));
        var toward = (X: right.Y * top.Z - right.Z * top.Y, Y: right.Z * top.X - right.X * top.Z, Z: right.X * top.Y - right.Y * top.X);
        var turn = up == 2
            ? new FbxMatrix(right.X, right.Y, right.Z, 0, -toward.X, -toward.Y, -toward.Z, 0, top.X, top.Y, top.Z, 0)
            : new FbxMatrix(right.X, right.Y, right.Z, 0, top.X, top.Y, top.Z, 0, toward.X, toward.Y, toward.Z, 0);
        return (FbxMatrix.Scale(unit, unit, unit) * turn, up == 2 ? UpAxis.Z : UpAxis.Y);

        static (double X, double Y, double Z) Axis(int axis, int sign)
        {
            var s = sign < 0 ? -1.0 : 1.0;
            return (axis == 0 ? s : 0, axis == 1 ? s : 0, axis == 2 ? s : 0);
        }
    }

    // ───────── 配置 ─────────

    private Placement Place(Item model)
    {
        if (model.Placement is { } done) return done;
        // 親を根までたどってから、根の側から決めていく（深い親子で再帰しない）。輪になっていたら、そこを根とみなす
        var chain = new List<Item>();
        var seen = new HashSet<Item>();
        Item? at = model;
        while (at is not null && at.Placement is null && seen.Add(at))
        {
            chain.Add(at);
            at = at.ParentModel;
        }
        var parent = at?.Placement;
        if (at is not null && parent is null) _document.Damaged = true;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var item = chain[i];
            parent = Place(item, item.ParentModel, parent);
            item.Placement = parent;
        }
        return parent!;
    }

    private Placement Place(Item model, Item? parentModel, Placement? parent)
    {
        var p = Properties(model);
        var translation = p.Vector("Lcl Translation");
        var rotation = p.Vector("Lcl Rotation");
        var scale = p.Vector("Lcl Scaling", 1);
        // RotationActive が無効なら、前後の回転と回転の順は使わない（FBX SDK の決まり）
        var active = p.Int("RotationActive", 0) != 0;
        var localRotation = active
            ? FbxMatrix.Rotation(p.Vector("PreRotation")) * FbxMatrix.Rotation(rotation, p.Int("RotationOrder", 0)) * FbxMatrix.Rotation(p.Vector("PostRotation")).RotationInverse
            : FbxMatrix.Rotation(rotation);
        var rotationPivot = p.Vector("RotationPivot");
        var scalingPivot = p.Vector("ScalingPivot");
        var local = FbxMatrix.Translation(translation)
            * FbxMatrix.Translation(p.Vector("RotationOffset")) * FbxMatrix.Translation(rotationPivot)
            * localRotation
            * FbxMatrix.Translation(-rotationPivot.X, -rotationPivot.Y, -rotationPivot.Z)
            * FbxMatrix.Translation(p.Vector("ScalingOffset")) * FbxMatrix.Translation(scalingPivot)
            * FbxMatrix.Scale(scale)
            * FbxMatrix.Translation(-scalingPivot.X, -scalingPivot.Y, -scalingPivot.Z);

        var ownVisible = (p.Number("Visibility") ?? 1) > 0;
        var show = (p.Number("Show") ?? 1) != 0;
        if (parent is null) return new Placement(local, localRotation, scale, ownVisible, show, true);

        // 大きさの受け継ぎ方: 1 = 親の拡大縮小の中で回る（普通の親子）、0 = 回ってから親の拡大縮小、2 = すぐ上の親の拡大縮小を受け継がない
        var global = parent.Global * local;
        var inherit = p.Int("InheritType", 0);
        if (inherit is 0 or 2)
        {
            var parentScale = parent.GlobalRotation.RotationInverse * parent.Global.Linear;
            if (inherit == 2)
            {
                var s = parent.LocalScale;
                parentScale *= FbxMatrix.Scale(s.X == 0 ? 1 : 1 / s.X, s.Y == 0 ? 1 : 1 / s.Y, s.Z == 0 ? 1 : 1 / s.Z);
            }
            global = (parent.GlobalRotation * localRotation * parentScale * FbxMatrix.Scale(scale)) with { X = global.X, Y = global.Y, Z = global.Z };
        }
        // 親を隠すと子も隠れる（Visibility の受け継ぎ。Show はその Model だけ）
        var visible = ownVisible && (parent.Visible || (p.Number("VisibilityInheritance") ?? 1) == 0);
        return new Placement(global, parent.GlobalRotation * localRotation, scale, visible, show, parent.Drawn && IsFinestLevel(parentModel!, model));
    }

    /// <summary>LOD のグループの子は、形のある最初の段（一番細かい）だけを出す。</summary>
    private bool IsFinestLevel(Item parent, Item model)
    {
        if (!_finestLevels.TryGetValue(parent, out var finest))
        {
            if (parent.Type == "LodGroup" || parent.Children.Exists(c => c.Item.Node.Name == "NodeAttribute" && c.Item.Type == "LodGroup"))
            {
                var levels = parent.Children.Where(c => c.Item.Node.Name == "Model" && HasGeometryBelow(c.Item)).Select(c => c.Item).ToList();
                finest = levels.FirstOrDefault();
                _coarseLevels += Math.Max(0, levels.Count - 1);
            }
            _finestLevels[parent] = finest;
        }
        return finest is null || finest == model;
    }

    private bool HasGeometryBelow(Item model)
    {
        var stack = new Stack<Item>([model]);
        var seen = new HashSet<Item>();
        while (stack.TryPop(out var item))
        {
            if (!seen.Add(item)) continue;
            if (item.Node.Child("PolygonVertexIndex") is not null) return true;
            foreach (var (child, _) in item.Children)
            {
                if (child.Node.Name is "Model" or "Geometry") stack.Push(child);
            }
        }
        return false;
    }

    /// <summary>
    /// 骨の付いたメッシュの配置。骨の付いたメッシュは、Model の配置でなく、骨に結び付けた時の配置（Cluster）と今の骨の位置で決まる（FBX SDK も Blender も同じ）。
    /// 曲げることはしないので、結び付けた時の配置が Model の配置と違う時だけ、そちらに置く。骨がそろって動いているなら、その動きも加える。
    /// </summary>
    private FbxMatrix SkinPlacement(Item geometry, FbxMesh mesh, FbxMatrix node)
    {
        FbxMatrix? bound = null;
        FbxMatrix? moved = null;
        var together = true;
        foreach (var (skin, _) in geometry.Children)
        {
            if (skin.Node.Name != "Deformer" || skin.Type != "Skin") continue;
            foreach (var (cluster, _) in skin.Children)
            {
                if (cluster.Node.Name != "Deformer" || cluster.Node.Child("Indexes") is null) continue;
                // Transform は骨から見たメッシュの配置、TransformLink は骨の全体の配置（どちらも結び付けた時）
                if (Matrix(cluster.Node.Child("Transform")) is not { } inBone || Matrix(cluster.Node.Child("TransformLink")) is not { } bone) continue;
                bound ??= bone * inBone;
                if (IsNear(bound.Value, node, mesh.Radius)) return node;
                var limb = cluster.Children.Find(c => c.Item.Node.Name == "Model").Item;
                if (limb is null) continue;
                var now = Place(limb).Global * inBone;
                moved ??= now;
                together &= IsNear(moved.Value, now, mesh.Radius);
            }
        }
        return together ? moved ?? bound ?? node : bound ?? node;

        FbxMatrix? Matrix(FbxNode? n)
        {
            if (n is null) return null;
            var m = n.ReadArray<double>(_ct);
            if (m.Length != 16) return null;
            var matrix = new FbxMatrix(m[0], m[4], m[8], m[12], m[1], m[5], m[9], m[13], m[2], m[6], m[10], m[14]);
            return matrix.IsFinite && matrix.Determinant != 0 ? matrix : null;
        }
    }

    /// <summary>半径 radius の形を置いた時に、同じ所に見えるか。</summary>
    private static bool IsNear(in FbxMatrix a, in FbxMatrix b, double radius)
    {
        var size = radius * Math.Max(Largest(a), Largest(b));
        var turn = radius * Largest(new FbxMatrix(a.M00 - b.M00, a.M01 - b.M01, a.M02 - b.M02, 0, a.M10 - b.M10, a.M11 - b.M11, a.M12 - b.M12, 0,
            a.M20 - b.M20, a.M21 - b.M21, a.M22 - b.M22, 0));
        var shift = Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z);
        return turn + shift <= size * 1e-3;

        static double Largest(in FbxMatrix m) => Math.Max(Math.Max(Row(m.M00, m.M01, m.M02), Row(m.M10, m.M11, m.M12)), Row(m.M20, m.M21, m.M22));

        static double Row(double x, double y, double z) => Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
    }

    // ───────── 部品 ─────────

    private ModelPart? BuildPart(Item model, FbxMesh mesh, FbxMatrix global)
    {
        var p = Properties(model);
        var matrix = global * FbxMatrix.Translation(p.Vector("GeometricTranslation")) * FbxMatrix.Rotation(p.Vector("GeometricRotation"))
            * FbxMatrix.Scale(p.Vector("GeometricScaling", 1));
        if (!matrix.IsFinite) return null;

        var source = mesh.Vertices;
        var positions = new float[source.Length];
        for (var i = 0; i < source.Length; i += 3)
        {
            var (x, y, z) = matrix.Apply(source[i], source[i + 1], source[i + 2]);
            positions[i] = (float)x;
            positions[i + 1] = (float)y;
            positions[i + 2] = (float)z;
            if (!float.IsFinite(positions[i]) || !float.IsFinite(positions[i + 1]) || !float.IsFinite(positions[i + 2])) return null;
        }
        _ct.ThrowIfCancellationRequested();

        var normals = mesh.Normals is null ? null : TransformNormals(mesh.Normals, matrix.NormalMatrix);
        var (materials, triangleMaterials, images) = AssignMaterials(model, mesh);
        var texCoords = mesh.TexCoords;
        if (texCoords is not null && triangleMaterials is not null && images.Any(i => i is { ChangesTexCoords: true }))
            texCoords = TransformTexCoords(texCoords, triangleMaterials, images);

        var indices = mesh.Indices;
        if (matrix.Determinant < 0)
        {
            // 鏡像では表と裏が入れ替わるので、角の順を逆にする（法線は NormalMatrix が外向きのまま写す）
            indices = (int[])indices.Clone();
            SwapCorners<int>(indices, 1);
            if (normals is not null) SwapCorners<float>(normals, 3);
            if (texCoords is not null)
            {
                if (texCoords == mesh.TexCoords) texCoords = (float[])texCoords.Clone();
                SwapCorners<float>(texCoords, 2);
            }
        }
        var name = NameOf(model.Node);
        return new ModelPart(name.Length == 0 ? _name : name, positions, indices, null)
        {
            CornerNormals = normals,
            CornerTexCoords = texCoords,
            TriangleMaterials = triangleMaterials,
            Materials = materials,
        };
    }

    private static float[] TransformNormals(float[] source, in FbxMatrix matrix)
    {
        var result = new float[source.Length];
        for (var i = 0; i < source.Length; i += 3)
        {
            var (x, y, z) = matrix.Apply(source[i], source[i + 1], source[i + 2]);
            var length = Math.Sqrt(x * x + y * y + z * z);
            if (!(length > 0) || !double.IsFinite(length)) continue;
            result[i] = (float)(x / length);
            result[i + 1] = (float)(y / length);
            result[i + 2] = (float)(z / length);
        }
        return result;
    }

    /// <summary>三角形ごとに、2 つ目と 3 つ目の角を入れ替える。</summary>
    private static void SwapCorners<T>(T[] values, int size)
    {
        for (var t = 0; t < values.Length; t += size * 3)
        {
            for (var k = 0; k < size; k++) (values[t + size + k], values[t + size * 2 + k]) = (values[t + size * 2 + k], values[t + size + k]);
        }
    }

    private static float[] TransformTexCoords(float[] source, int[] triangleMaterials, Image?[] images)
    {
        var result = (float[])source.Clone();
        for (var t = 0; t < triangleMaterials.Length; t++)
        {
            if (triangleMaterials[t] < 0 || images[triangleMaterials[t]] is not { ChangesTexCoords: true } image) continue;
            for (var c = t * 6; c < t * 6 + 6; c += 2)
            {
                var (u, v) = image.Swap ? (source[c + 1], source[c]) : (source[c], source[c + 1]);
                result[c] = (float)(u * image.ScaleU + image.OffsetU);
                result[c + 1] = (float)(v * image.ScaleV + image.OffsetV);
            }
        }
        return result;
    }

    // ───────── 材質と画像 ─────────

    private (List<ModelMaterial>? Materials, int[]? TriangleMaterials, Image?[] Images) AssignMaterials(Item model, FbxMesh mesh)
    {
        var materials = new List<ModelMaterial>();
        var images = new List<Image?>();
        var direct = new List<Image?>();
        foreach (var (child, _) in model.Children)
        {
            if (child.Node.Name == "Material")
            {
                var (material, image) = Material(child);
                materials.Add(material);
                images.Add(image);
            }
            else if (child.Node.Name is "Texture" or "LayeredTexture")
            {
                direct.Add(ImageOf(child));
            }
        }
        var own = materials.Count;
        var assigned = new int[mesh.TriangleCount];
        for (var t = 0; t < assigned.Length; t++)
        {
            // 材質の割り当てが無い形は、最初の材質
            var m = mesh.Materials is null ? 0 : mesh.Materials[t];
            assigned[t] = m < own ? m : -1;
        }

        // 6.1 までは、画像が材質でなく Model に直につながり、面ごとの番号（LayerElementTexture）で貼られることがある
        if (direct.Exists(i => i?.Texture is not null))
        {
            var combined = new Dictionary<(int Material, int Texture), int>();
            for (var t = 0; t < assigned.Length; t++)
            {
                var texture = mesh.Textures is null ? 0 : mesh.Textures[t];
                var m = assigned[t];
                if (texture < 0 || texture >= direct.Count || direct[texture]?.Texture is not { } picture || (m >= 0 && materials[m].Texture is not null)) continue;
                if (!combined.TryGetValue((m, texture), out var slot))
                {
                    slot = materials.Count;
                    combined[(m, texture)] = slot;
                    materials.Add(new ModelMaterial(m >= 0 ? materials[m].Name : picture.Name, new ModelColor(1, 1, 1, m >= 0 ? materials[m].Color.A : 1), picture));
                    images.Add(direct[texture]);
                }
                assigned[t] = slot;
            }
        }
        return materials.Count == 0 ? (null, null, []) : (materials, assigned, [.. images]);
    }

    private (ModelMaterial Material, Image? Image) Material(Item item)
    {
        if (_materials.TryGetValue(item, out var done)) return done;
        var p = Properties(item);
        Image? image = null;
        var opacityMapped = false;
        foreach (var (child, property) in item.Children)
        {
            if (property is null || child.Node.Name is not ("Texture" or "LayeredTexture")) continue;
            if (property is "TransparentColor" or "TransparencyFactor" or "Opacity") opacityMapped = true;
            else if (property == "DiffuseColor") image = ImageOf(child) ?? image;
        }
        if (image is null)
        {
            foreach (var (child, property) in item.Children)
            {
                if (property is null || child.Node.Name is not ("Texture" or "LayeredTexture") || !IsBaseColorMap(property)) continue;
                image = ImageOf(child);
                if (image is not null) break;
            }
        }

        // PBR の材質は、DiffuseColor に意味の無い既定値を書くソフトがあるので、自分の色の設定を先に見る
        var pbr = p.OwnNames.FirstOrDefault(n => n.Contains('|') && Bare(n) == "basecolor" && p.Number(n, 2) is not null);
        var color = (pbr is null ? null : p.Color(pbr))
            ?? p.Color("DiffuseColor", p.Number("DiffuseFactor") ?? 1)
            ?? p.Color("Diffuse")
            ?? new ModelColor(0.8f, 0.8f, 0.8f);
        var alpha = opacityMapped ? 1 : Opacity(p);
        color = image?.Texture is null ? color with { A = alpha } : new ModelColor(1, 1, 1, alpha);
        done = (new ModelMaterial(NameOf(item.Node), color, image?.Texture), image);
        _materials[item] = done;
        return done;

        static bool IsBaseColorMap(string property) => property.Contains('|') && Bare(property) is "basecolor" or "basecolormap" or "texcolormap" or "diffusemap";

        // 「3dsMax|Parameters|base_color_map」→「basecolormap」
        static string Bare(string property) => property[(property.LastIndexOf('|') + 1)..].Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
    }

    /// <summary>不透明度。Opacity を書かないソフトは、透ける色（TransparentColor）× 透ける割合（TransparencyFactor）で表す。</summary>
    private static float Opacity(FbxProperties p)
    {
        if (p.HasOwn("Opacity") && p.Number("Opacity") is { } opacity) return FbxProperties.Unit(opacity);
        var factor = p.Number("TransparencyFactor") ?? (p.HasOwn("TransparentColor") ? 1 : 0);
        var amount = p.Color("TransparentColor") is { } c ? (c.R + c.G + c.B) / 3 : 1;
        return FbxProperties.Unit(1 - factor * amount);
    }

    private Image? ImageOf(Item item)
    {
        if (_images.TryGetValue(item, out var done)) return done;
        _images[item] = null;
        if (item.Node.Name == "LayeredTexture")
        {
            // 重ねた画像は一番下の 1 枚だけ（重ね方までは描けない）
            var first = item.Children.FirstOrDefault(c => c.Item.Node.Name == "Texture").Item;
            return _images[item] = first is null ? null : ImageOf(first);
        }
        var p = Properties(item);
        var (offsetU, offsetV) = Pair("Translation", "ModelUVTranslation", 0);
        var (scaleU, scaleV) = Pair("Scaling", "ModelUVScaling", 1);
        done = new Image(TextureOf(item), p.Int("UVSwap", 0) != 0, scaleU, scaleV, offsetU, offsetV);
        return _images[item] = done;

        (double U, double V) Pair(string property, string child, double fallback)
        {
            if (p.HasOwn(property)) return (p.Number(property, 0) ?? fallback, p.Number(property, 1) ?? fallback);
            if (item.Node.Child(child)?.Values is [var u, var v, ..] && double.IsFinite(u.Number) && double.IsFinite(v.Number)) return (u.Number, v.Number);
            return (fallback, fallback);
        }
    }

    private ModelTexture? TextureOf(Item item)
    {
        _ct.ThrowIfCancellationRequested();
        var video = item.Children.FirstOrDefault(c => c.Item.Node.Name == "Video").Item;
        string?[] files =
        [
            item.Node.Child("RelativeFilename")?.Text(0), video?.Node.Child("RelativeFilename")?.Text(0),
            item.Node.Child("FileName")?.Text(0), video?.Node.Child("FileName")?.Text(0), video?.Node.Child("Filename")?.Text(0),
        ];
        var file = files.FirstOrDefault(f => !string.IsNullOrEmpty(f));
        var name = file is null ? NameOf(item.Node) : FileNameOf(file);
        if (video is not null && Embedded(video, name) is { } own) return own;
        // 同じ画像を何度も使うファイルは、中身を 1 か所にしか埋め込まないことがある
        if (file is not null && _embedded.TryGetValue(FileNameOf(file), out var shared) && Embedded(shared, name) is { } other) return other;
        if (file is null) return null;
        if (_path is not null && TextureLocator.Find(_path, files) is { } found)
            return CollectionsMarshal.GetValueRefOrAddDefault(_textures, found, out _) ??= new ModelTexture(name, null, found);
        _missingImages.Add(file);
        return null;
    }

    private ModelTexture? Embedded(Item video, string name)
    {
        if (_embeddedTextures.TryGetValue(video, out var texture)) return texture;
        var content = video.Node.Child("Content")?.Bytes();
        return _embeddedTextures[video] = content is null ? null : new ModelTexture(name, content, null);
    }
}
