using System.Numerics;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// .blend の材質を、色と画像 1 枚にする。ノードを使う材質は、出力から逆にたどって最初の Principled BSDF（無ければほかの BSDF）の色を使う。
/// 色につながる画像は、途中で色を混ぜていても、最初に見つかったものをそのまま貼る。Blender の色は線形なので sRGB に直す。
/// </summary>
internal sealed class BlendMaterials(string? modelPath)
{
    /// <summary>1 つの材質でたどるノードの上限（入れ子のグループで際限なく増やさない）。</summary>
    private const int MaxVisits = 4096;

    private const int MaxGroupDepth = 16;
    private const int ActiveOutput = 1 << 6;
    private const int GeneratedImage = 4;

    private readonly Dictionary<BlendBlock, ModelMaterial> _materials = [];
    private readonly Dictionary<BlendBlock, ModelTexture?> _textures = [];
    private readonly Dictionary<BlendBlock, NodeTree> _trees = [];

    public ModelMaterial Get(BlendRecord material)
    {
        if (_materials.TryGetValue(material.Block, out var known)) return known;
        var result = Create(material);
        _materials[material.Block] = result;
        return result;
    }

    private ModelMaterial Create(BlendRecord ma)
    {
        var name = ma.IdName;
        // 5.0 からは、いつもノードを使う
        if ((ma.File.Version >= 500 || ma.Int("use_nodes") != 0) && ma.Follow("nodetree") is { } tree && FromNodes(name, tree) is { } fromNodes) return fromNodes;
        var color = Srgb(new Vector4(ma.Float("r", 0.8f), ma.Float("g", 0.8f), ma.Float("b", 0.8f), 1));
        // 2.7x までの材質: 色に使う画像
        for (var i = 0; i < 18; i++)
        {
            if (ma.FollowIndirectArray("mtex", i) is not { } slot || (slot.Int("mapto") & 1) == 0) continue;
            if (slot.Follow("tex") is { } tex && tex.Int("type") == 8 && tex.Follow("ima") is { } image && Texture(image) is { } texture)
                return new ModelMaterial(name, White(1), texture);
        }
        return new ModelMaterial(name, color);
    }

    private static ModelColor White(float alpha) => new(1, 1, 1, alpha);

    public static ModelColor Srgb(Vector4 linear)
    {
        static float Encode(float c)
        {
            c = Math.Clamp(c, 0, 1);
            return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
        }
        return new ModelColor(Encode(linear.X), Encode(linear.Y), Encode(linear.Z), Math.Clamp(linear.W, 0, 1));
    }

    // ── ノード ──

    private sealed class NodeTree
    {
        public List<BlendRecord> Nodes { get; }

        private readonly Dictionary<ulong, BlendRecord> _byAddress = [];
        private readonly Dictionary<ulong, BlendRecord> _linkTo = [];

        public NodeTree(BlendRecord tree)
        {
            Nodes = [.. tree.List("nodes")];
            foreach (var node in Nodes) _byAddress.TryAdd(node.Block.Address, node);
            foreach (var link in tree.List("links")) _linkTo.TryAdd(link.Pointer("tosock"), link);
        }

        /// <summary>入力につながる相手（ノードと、その出力）。</summary>
        public (BlendRecord Node, BlendRecord? Socket)? Source(BlendRecord input)
            => _linkTo.TryGetValue(input.Block.Address, out var link) && _byAddress.TryGetValue(link.Pointer("fromnode"), out var node)
                ? (node, link.Follow("fromsock")) : null;
    }

    /// <summary>たどっている場所: ノードの集まりと、それを呼び出したグループのノード。</summary>
    private sealed record Scope(NodeTree Tree, BlendRecord? GroupNode, Scope? Parent)
    {
        public int Depth => Parent is null ? 0 : Parent.Depth + 1;
    }

    private NodeTree TreeOf(BlendRecord record)
    {
        if (!_trees.TryGetValue(record.Block, out var tree)) _trees[record.Block] = tree = new NodeTree(record);
        return tree;
    }

    private static BlendRecord? Input(BlendRecord node, string name)
        => node.List("inputs").FirstOrDefault(s => s.Text("identifier") == name) ?? node.List("inputs").FirstOrDefault(s => s.Text("name") == name);

    /// <summary>入力から上流のノードを、近い順に返す。グループの中へも入り、グループの入力からは呼び出し元へ戻る。</summary>
    private IEnumerable<(Scope Scope, BlendRecord Node, BlendRecord? Output)> Upstream(Scope scope, BlendRecord input)
    {
        var queue = new Queue<(Scope, BlendRecord)>();
        queue.Enqueue((scope, input));
        var seen = new HashSet<(Scope, BlendBlock)>(ScopeComparer.Instance);
        for (var visits = 0; queue.Count > 0 && visits < MaxVisits; visits++)
        {
            var (s, socket) = queue.Dequeue();
            if (!seen.Add((s, socket.Block)) || s.Tree.Source(socket) is not { } source) continue;
            var (node, output) = source;
            var kind = node.Text("idname");
            var id = output?.Text("identifier") ?? string.Empty;
            if (kind is "ShaderNodeGroup" or "NodeGroup")
            {
                if (s.Depth >= MaxGroupDepth || node.Follow("id") is not { } inner) continue;
                var child = new Scope(TreeOf(inner), node, s);
                if (child.Tree.Nodes.FirstOrDefault(n => n.Text("idname") == "NodeGroupOutput") is { } end && Input(end, id) is { } next) queue.Enqueue((child, next));
                continue;
            }
            if (kind == "NodeGroupInput")
            {
                if (s is { GroupNode: { } caller, Parent: { } parent } && Input(caller, id) is { } outer) queue.Enqueue((parent, outer));
                continue;
            }
            yield return (s, node, output);
            foreach (var next in node.List("inputs")) queue.Enqueue((s, next));
        }
    }

    /// <summary>呼び出しごとに別の場所とみなす（中身の比べ合いを避ける）。</summary>
    private sealed class ScopeComparer : IEqualityComparer<(Scope, BlendBlock)>
    {
        public static readonly ScopeComparer Instance = new();
        public bool Equals((Scope, BlendBlock) a, (Scope, BlendBlock) b) => ReferenceEquals(a.Item1, b.Item1) && ReferenceEquals(a.Item2, b.Item2);
        public int GetHashCode((Scope, BlendBlock) x)
            => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Item1), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Item2));
    }

    private ModelMaterial? FromNodes(string name, BlendRecord treeRecord)
    {
        var root = new Scope(TreeOf(treeRecord), null, null);
        var outputs = root.Tree.Nodes.Where(n => n.Text("idname") == "ShaderNodeOutputMaterial").ToList();
        if ((outputs.FirstOrDefault(n => (n.Int("flag") & ActiveOutput) != 0) ?? outputs.FirstOrDefault()) is not { } output) return null;
        if (Input(output, "Surface") is not { } surface) return null;

        (Scope Scope, BlendRecord Node, BlendRecord Color)? other = null;
        foreach (var (scope, node, _) in Upstream(root, surface))
        {
            var kind = node.Text("idname");
            if (kind == "ShaderNodeBsdfPrincipled" && Input(node, "Base Color") is { } baseColor) return FromShader(name, scope, node, baseColor);
            if (other is null && kind != "ShaderNodeBsdfTransparent"
                && (kind.StartsWith("ShaderNodeBsdf", StringComparison.Ordinal) || kind is "ShaderNodeEmission" or "ShaderNodeSubsurfaceScattering" or "ShaderNodeEeveeSpecular")
                && (Input(node, "Color") ?? Input(node, "Base Color")) is { } color)
                other = (scope, node, color);
        }
        return other is { } o ? FromShader(name, o.Scope, o.Node, o.Color) : null;
    }

    private ModelMaterial FromShader(string name, Scope scope, BlendRecord node, BlendRecord colorInput)
    {
        var alpha = Input(node, "Alpha") is { } a && scope.Tree.Source(a) is null ? a.Follow("default_value")?.Float("value", 1) ?? 1 : 1;
        Vector4? constant = null;
        foreach (var (_, source, output) in Upstream(scope, colorInput))
        {
            var kind = source.Text("idname");
            if (kind == "ShaderNodeTexImage" && source.Follow("id") is { } image)
            {
                if (Texture(image) is { } texture) return new ModelMaterial(name, White(alpha), texture);
                if (image.Int("source") == GeneratedImage) constant ??= Value(image, "gen_color");
            }
            else if (kind == "ShaderNodeRGB" && output?.Follow("default_value") is { } value)
            {
                constant ??= Value(value, "value");
            }
        }
        var color = constant ?? Constant(scope, colorInput) ?? new Vector4(0.8f, 0.8f, 0.8f, 1);
        color.W = alpha;
        return new ModelMaterial(name, Srgb(color));
    }

    /// <summary>入力に書かれた色。グループの入力につながっていれば、呼び出し元の色。</summary>
    private static Vector4? Constant(Scope scope, BlendRecord input)
    {
        while (scope.Tree.Source(input) is { } source && source.Node.Text("idname") == "NodeGroupInput"
            && scope is { GroupNode: { } caller, Parent: { } parent } && Input(caller, source.Socket?.Text("identifier") ?? string.Empty) is { } outer)
        {
            input = outer;
            scope = parent;
        }
        return input.Follow("default_value") is { } value ? Value(value, "value") : null;
    }

    private static Vector4? Value(BlendRecord record, string field)
        => record.Has(field) ? new Vector4(record.Float(field), record.Float(field, 0, 1), record.Float(field, 0, 2), 1) : null;

    // ── 画像 ──

    private ModelTexture? Texture(BlendRecord image)
    {
        if (_textures.TryGetValue(image.Block, out var known)) return known;
        var result = CreateTexture(image);
        _textures[image.Block] = result;
        return result;
    }

    private ModelTexture? CreateTexture(BlendRecord image)
    {
        var path = image.Has("filepath") ? image.Text("filepath") : image.Text("name");
        foreach (var packed in image.List("packedfiles").Select(p => p.Follow("packedfile")).Append(image.Follow("packedfile")))
        {
            if (packed is not null && packed.Int("size") is > 0 and var size && packed.ReadArray<byte>("data", size) is { } data) return new ModelTexture(image.IdName, data, null);
        }
        if (modelPath is null || path.Length == 0) return null;
        // 「//」は .blend のフォルダからの相対。<UDIM> は並べた画像の 1 枚目
        if (path.StartsWith("//", StringComparison.Ordinal)) path = path[2..];
        path = path.Replace("<UDIM>", "1001", StringComparison.Ordinal);
        return TextureLocator.Find(modelPath, path) is { } found ? new ModelTexture(image.IdName, null, found) : null;
    }
}
