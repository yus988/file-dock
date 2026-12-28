using System.IO.Compression;
using System.Numerics;
using FileDock.Model3D.Geometry;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Tests;

public class BlendReaderTests
{
    private const string ObjectFields = "ID id; short type; short partype; Object *parent; void *data; ListBase modifiers; Material **mat; char *matbits; int totcol; int lay; "
        + "float loc[3]; float dloc[3]; float size[3]; float dscale[3]; float rot[3]; float drot[3]; float quat[4]; float dquat[4]; float parentinv[4][4]; short rotmode; "
        + "short transflag; char dt; char restrictflag; char pad[2]; Collection *dup_group";

    private static readonly float[] Identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

    // 1 辺 2 の立方体（四角形 6 つ、外向き）
    private static readonly float[][] CubePositions = [[-1, -1, -1], [1, -1, -1], [1, 1, -1], [-1, 1, -1], [-1, -1, 1], [1, -1, 1], [1, 1, 1], [-1, 1, 1]];
    private static readonly int[] CubeCorners = [0, 3, 2, 1, 4, 5, 6, 7, 0, 1, 5, 4, 1, 2, 6, 5, 2, 3, 7, 6, 3, 0, 4, 7];

    private static BlendBuilder Common(BlendBuilder b) => b
        .Struct("ListBase", "void *first; void *last")
        .Struct("ID", "void *next; void *prev; char name[66]; short pad")
        .Struct("Material", "ID id; float r; float g; float b; char use_nodes; char pad[3]")
        .Struct("Object", ObjectFields)
        .Struct("Base", "Base *next; Base *prev; int lay; int flag; Object *object")
        .Struct("UnitSettings", "float scale_length; char system; char pad[3]");

    private static (string, object)[] ObjectRow(string name, ulong data, params (string, object)[] more) =>
    [
        ("id.name", "OB" + name), ("type", 1), ("data", data), ("size", new[] { 1f, 1, 1 }), ("dscale", new[] { 1f, 1, 1 }), ("parentinv", Identity), ("rotmode", 1),
        ("dt", 5), ("lay", 1), .. more,
    ];

    private static BoundingBox Bounds(ModelPart part)
    {
        var box = BoundingBox.Empty;
        foreach (var i in part.Indices) box = box.Include(new Vector3(part.Positions[i * 3], part.Positions[i * 3 + 1], part.Positions[i * 3 + 2]));
        return box;
    }

    private static double Volume(ModelPart part)
    {
        Vector3 P(int i) => new(part.Positions[i * 3], part.Positions[i * 3 + 1], part.Positions[i * 3 + 2]);
        var sum = 0.0;
        for (var t = 0; t < part.Indices.Length; t += 3) sum += Vector3.Dot(P(part.Indices[t]), Vector3.Cross(P(part.Indices[t + 1]), P(part.Indices[t + 2]))) / 6;
        return sum;
    }

    private static void AssertBox(ModelPart part, Vector3 min, Vector3 max)
    {
        var box = Bounds(part);
        Assert.True(Vector3.Distance(box.Min, min) < 0.05f && Vector3.Distance(box.Max, max) < 0.05f, $"{box.Min} {box.Max}");
    }

    private static RawModel Read(byte[] data) => BlendReader.Read(new MemoryStream(data));

    // ── 2.6x〜3.x の持ち方 ──

    private static byte[] OldFile(int pointerSize, bool bigEndian, params (string, object)[] secondObject)
    {
        var b = Common(new BlendBuilder(279, pointerSize, bigEndian))
            .Struct("MVert", "float co[3]; short no[3]; char flag; char bweight")
            .Struct("MPoly", "int loopstart; int totloop; short mat_nr; char flag; char pad")
            .Struct("MLoop", "int v; int e")
            .Struct("MLoopUV", "float uv[2]; int flag")
            .Struct("Mesh", "ID id; Material **mat; MVert *mvert; MPoly *mpoly; MLoop *mloop; MLoopUV *mloopuv; int totvert; int totedge; int totpoly; int totloop; int totface; int flag; float smoothresh; short totcol; short pad")
            .Struct("Scene", "ID id; ListBase base; int lay; UnitSettings unit");
        ulong baseA = b.NewAddress(), baseB = b.NewAddress(), baseC = b.NewAddress(), a = b.NewAddress(), c = b.NewAddress(), d = b.NewAddress(), me = b.NewAddress(), ma = b.NewAddress();
        b.Add("SC", "Scene", b.NewAddress(), [("id.name", "SCScene"), ("base.first", baseA), ("lay", 1), ("unit.scale_length", 0.001f), ("unit.system", 1)]);
        b.Add("DATA", "Base", baseA, [("next", baseB), ("object", a), ("lay", 1)]);
        b.Add("DATA", "Base", baseB, [("next", baseC), ("object", c), ("lay", 1)]);
        // 別のレイヤーにあるので出さない
        b.Add("DATA", "Base", baseC, [("object", d), ("lay", 2)]);
        b.Add("OB", "Object", a, ObjectRow("立方体", me, ("loc", new[] { 10f, 0, 0 }), ("size", new[] { 1f, 2, 3 })));
        b.Add("OB", "Object", c, ObjectRow("子", me, [("parent", a), ("loc", new[] { 5f, 0, 0 }), .. secondObject]));
        b.Add("OB", "Object", d, ObjectRow("隠れた", me, ("lay", 2)));
        b.Add("MA", "Material", ma, [("id.name", "MA赤"), ("r", 1f), ("g", 0.5f), ("b", 0f)]);
        ulong vertices = b.NewAddress(), polys = b.NewAddress(), loops = b.NewAddress(), uvs = b.NewAddress(), mats = b.NewAddress();
        b.Add("ME", "Mesh", me, [("id.name", "MEcube"), ("mat", mats), ("mvert", vertices), ("mpoly", polys), ("mloop", loops), ("mloopuv", uvs), ("totvert", 8),
            ("totpoly", 6), ("totloop", 24), ("totcol", 1)]);
        b.Add("DATA", "MVert", vertices, [.. CubePositions.Select(p => new (string, object)[] { ("co", p) })]);
        b.Add("DATA", "MPoly", polys, [.. Enumerable.Range(0, 6).Select(i => new (string, object)[] { ("loopstart", i * 4), ("totloop", 4), ("flag", i == 0 ? 0 : 1) })]);
        b.Add("DATA", "MLoop", loops, [.. CubeCorners.Select(v => new (string, object)[] { ("v", v) })]);
        b.Add("DATA", "MLoopUV", uvs, [.. CubeCorners.Select((_, i) => new (string, object)[] { ("uv", new[] { i / 24f, 0.5f }) })]);
        b.Add("DATA", "ListBase", mats, [("first", ma)]);
        return b.Build();
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void Old_mesh_layout_is_read(int pointerSize, bool bigEndian)
    {
        var model = Read(OldFile(pointerSize, bigEndian));
        Assert.Equal(ModelFormat.Blend, model.Format);
        Assert.Equal(UpAxis.Z, model.DefaultUp);
        Assert.False(model.UnitsAssumed);
        Assert.Empty(model.Notes);
        Assert.Equal(["立方体", "子"], model.Parts.Select(p => p.Name));
        Assert.All(model.Parts, p => Assert.Equal(12, p.TriangleCount));
        // 1 = 1 mm。子は親の拡大も受ける
        AssertBox(model.Parts[0], new(9, -2, -3), new(11, 2, 3));
        AssertBox(model.Parts[1], new(14, -2, -3), new(16, 2, 3));
        Assert.Equal(48, Volume(model.Parts[0]), 0.01);

        var part = model.Parts[0];
        var material = Assert.Single(part.Materials!);
        Assert.Equal("赤", material.Name);
        // 線形の 0.5 は sRGB で 0.735
        Assert.Equal(0.7354f, material.Color.G, 0.001f);
        Assert.All(part.TriangleMaterials!, m => Assert.Equal(0, m));
        Assert.Equal(part.Indices.Length * 2, part.CornerTexCoords!.Length);
        Assert.Equal(0.5f, part.CornerTexCoords[1]);
        // 1 つ目の面だけ平ら
        Assert.Equal(new Vector3(0, 0, -1), new Vector3(part.CornerNormals![0], part.CornerNormals[1], part.CornerNormals[2]));
        Assert.True(Math.Abs(part.CornerNormals[6 * 3 + 2]) < 0.99f);
    }

    [Fact]
    public void Gzip_is_read()
    {
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(OldFile(8, false));
        Assert.Equal(24, Read(packed.ToArray()).TriangleCount);
    }

    [Fact]
    public void Mirrored_object_keeps_the_front_side()
    {
        var part = Read(OldFile(8, false, ("size", new[] { -1f, 1, 1 }))).Parts[1];
        Assert.Equal(48, Volume(part), 0.01);
        // 最初の面（下向き）の法線は、鏡像でも下向き
        Assert.Equal(-1f, part.CornerNormals![2], 0.001f);
    }

    [Fact]
    public void Parent_loops_end()
    {
        var b = Common(new BlendBuilder(279)).Struct("Mesh", "ID id; int totvert").Struct("Scene", "ID id; ListBase base; int lay");
        ulong a = b.NewAddress(), c = b.NewAddress(), entry = b.NewAddress();
        b.Add("SC", "Scene", b.NewAddress(), [("base.first", entry), ("lay", 1)]);
        // 自分へ戻るリスト
        b.Add("DATA", "Base", entry, [("next", entry), ("object", a), ("lay", 1)]);
        b.Add("OB", "Object", a, ObjectRow("a", 0, ("parent", c)));
        b.Add("OB", "Object", c, ObjectRow("c", 0, ("parent", a)));
        Assert.Throws<ModelLoadException>(() => Read(b.Build()));
    }

    // ── 2.4x の持ち方 ──

    [Fact]
    public void Oldest_faces_are_read_when_the_scene_is_empty()
    {
        var b = Common(new BlendBuilder(249, 4))
            .Struct("MVert", "float co[3]; short no[3]; char flag; char mat_nr")
            .Struct("MFace", "int v1; int v2; int v3; int v4; short mat_nr; char edcode; char flag")
            .Struct("MTFace", "float uv[4][2]; void *tpage; char flag; char transp; short mode; short tile; short unwrap")
            .Struct("Mesh", "ID id; MVert *mvert; MFace *mface; MTFace *mtface; int totvert; int totface; int flag; short smoothresh; short totcol")
            .Struct("Scene", "ID id; ListBase base; int lay");
        ulong vertices = b.NewAddress(), faces = b.NewAddress(), uvs = b.NewAddress();
        b.Add("SC", "Scene", b.NewAddress(), [("lay", 1)]);
        b.Add("ME", "Mesh", b.NewAddress(), [("id.name", "ME素材"), ("mvert", vertices), ("mface", faces), ("mtface", uvs), ("totvert", 5), ("totface", 2), ("flag", 1 << 5), ("smoothresh", 30)]);
        b.Add("DATA", "MVert", vertices, [.. new float[][] { [0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0], [2, 0, 0] }.Select(p => new (string, object)[] { ("co", p) })]);
        b.Add("DATA", "MFace", faces, [("v1", 0), ("v2", 1), ("v3", 2), ("v4", 3)], [("v1", 1), ("v2", 4), ("v3", 2)]);
        b.Add("DATA", "MTFace", uvs, [("uv", new[] { 0f, 0, 1, 0, 1, 1, 0, 1 })], [("uv", new[] { 0.25f, 0, 1, 0, 1, 1, 0, 0 })]);
        var part = Assert.Single(Read(b.Build()).Parts);
        Assert.Equal("素材", part.Name);
        Assert.Equal(3, part.TriangleCount);
        AssertBox(part, Vector3.Zero, new(2000, 1000, 0));
        Assert.Equal(0.25f, part.CornerTexCoords![12]);
    }

    // ── 2.8 からのシーン（ビュー レイヤー・コレクション）と、新しいメッシュの持ち方 ──

    private const string LayerFields = "int type; int active_rnd; char name[68]; void *data";

    private enum Layout
    {
        /// <summary>3.5〜4.x: 名前の付いた CustomData の層。</summary>
        Layers,

        /// <summary>5.0 から: AttributeStorage。</summary>
        Attributes,
    }

    private sealed class Modern
    {
        public readonly BlendBuilder B;
        private readonly Layout _layout;
        public readonly ulong Collection, Layer;
        public ulong CollectionFlag, LayerFlag, BaseFlag;

        public Modern(Layout layout)
        {
            _layout = layout;
            B = Common(layout == Layout.Attributes ? new BlendBuilder(500, large: true) : new BlendBuilder(401))
                .Struct("CustomDataLayer", LayerFields)
                .Struct("CustomData", "CustomDataLayer *layers; int totlayer; int pad")
                .Struct("AttributeArray", "void *data; void *sharing_info; int64_t size; int8_t is_single; char pad[7]")
                .Struct("Attribute", "char *name; short data_type; int8_t domain; int8_t storage_type; char pad[4]; void *data")
                .Struct("AttributeStorage", "Attribute *dna_attributes; int dna_attributes_num; char pad[4]")
                .Struct("Mesh", "ID id; Material **mat; int *poly_offset_indices; AttributeStorage attribute_storage; CustomData vdata; CustomData edata; CustomData pdata; CustomData ldata; "
                    + "int totvert; int totedge; int totpoly; int totloop; short totcol; short pad; char *default_uv_map_attribute")
                .Struct("CollectionObject", "CollectionObject *next; CollectionObject *prev; Object *ob")
                .Struct("CollectionChild", "CollectionChild *next; CollectionChild *prev; Collection *collection")
                .Struct("Collection", "ID id; ListBase gobject; ListBase children; float dupli_ofs[3]; int flag")
                .Struct("LayerCollection", "LayerCollection *next; LayerCollection *prev; Collection *collection; short flag; short runtime_flag; int pad; ListBase layer_collections")
                .Struct("ViewLayer", "ViewLayer *next; ViewLayer *prev; ListBase object_bases; ListBase layer_collections")
                .Struct("Scene", "ID id; ListBase view_layers; Collection *master_collection")
                .Struct("FileGlobal", "Scene *curscene; ViewLayer *cur_view_layer")
                .Struct("ModifierData", "ModifierData *next; ModifierData *prev; int type; int mode; char name[64]")
                .Struct("BevelModifierData", "ModifierData modifier; float value")
                .Struct("MirrorModifierData", "ModifierData modifier; short axis; short flag; float tolerance; Object *mirror_ob")
                .Struct("ArrayModifierData", "ModifierData modifier; Object *start_cap; Object *end_cap; Object *curve_ob; Object *offset_ob; float offset[3]; float scale[3]; float length; "
                    + "float merge_dist; int fit_type; int offset_type; int flags; int count")
                .Struct("SubsurfModifierData", "ModifierData modifier; short subdivType; short levels; short renderLevels; short flags; short quality; short boundary_smooth")
                .Struct("SolidifyModifierData", "ModifierData modifier; float offset; float offset_fac; int flag; short mat_ofs; short mat_ofs_rim");
            Collection = B.NewAddress();
            Layer = B.NewAddress();
        }

        public void Scene(params ulong[] objects)
        {
            ulong scene = B.NewAddress(), layerCollection = B.NewAddress();
            B.Add("GLOB", "FileGlobal", B.NewAddress(), [("curscene", scene), ("cur_view_layer", Layer)]);
            B.Add("SC", "Scene", scene, [("id.name", "SCScene"), ("view_layers.first", Layer)]);
            var bases = objects.Select(_ => B.NewAddress()).ToArray();
            B.Add("DATA", "ViewLayer", Layer, [("object_bases.first", bases.FirstOrDefault()), ("layer_collections.first", layerCollection)]);
            for (var i = 0; i < bases.Length; i++) B.Add("DATA", "Base", bases[i], [("next", i + 1 < bases.Length ? bases[i + 1] : 0), ("object", objects[i]), ("flag", i == 0 ? BaseFlag : 0)]);
            B.Add("DATA", "LayerCollection", layerCollection, [("collection", Collection), ("flag", LayerFlag)]);
            AddCollection(Collection, CollectionFlag, objects);
        }

        public void AddCollection(ulong address, ulong flag, params ulong[] objects)
        {
            var links = objects.Select(_ => B.NewAddress()).ToArray();
            B.Add("GR", "Collection", address, [("id.name", "GRcollection"), ("gobject.first", links.FirstOrDefault()), ("flag", flag), ("dupli_ofs", new[] { 1f, 0, 0 })]);
            for (var i = 0; i < links.Length; i++) B.Add("DATA", "CollectionObject", links[i], [("next", i + 1 < links.Length ? links[i + 1] : 0), ("ob", objects[i])]);
        }

        public ulong Object(string name, ulong data, params (string, object)[] more)
        {
            var address = B.NewAddress();
            B.Add("OB", "Object", address, ObjectRow(name, data, more));
            return address;
        }

        public ulong Mesh(float[][] positions, int[] offsets, int[] corners, int[]? materials = null, byte[]? sharpFaces = null, float[]? uv = null)
        {
            var me = B.NewAddress();
            var flat = positions.SelectMany(p => p).ToArray();
            ulong layers = B.NewAddress(), offsetData = B.NewAddress();
            // 1 つの ID のデータは、その ID のすぐ後ろに並べる
            var list = new List<(int Domain, string Name, int LayerType, int StorageType, int Size, Func<ulong> Data)>
            {
                (0, "position", 48, 7, positions.Length, () => B.Numbers(flat)),
                (3, ".corner_vert", 11, 3, corners.Length, () => B.Numbers(corners)),
            };
            if (materials is not null) list.Add((2, "material_index", 11, 3, materials.Length, () => B.Numbers(materials)));
            if (sharpFaces is not null) list.Add((2, "sharp_face", 50, 0, sharpFaces.Length, () => B.Bytes(sharpFaces)));
            if (uv is not null) list.Add((3, "UVMap", 49, 6, uv.Length / 2, () => B.Numbers(uv)));
            string[] fields = ["vdata", "edata", "pdata", "ldata"];
            var row = new List<(string, object)>
            {
                ("id.name", "MEmesh"), ("totvert", positions.Length), ("totpoly", offsets.Length - 1), ("totloop", corners.Length), ("poly_offset_indices", offsetData),
            };
            var layerBlocks = fields.Select(_ => B.NewAddress()).ToArray();
            if (_layout == Layout.Attributes) row.AddRange([("attribute_storage.dna_attributes", layers), ("attribute_storage.dna_attributes_num", list.Count)]);
            else row.AddRange(fields.SelectMany((f, d) => new (string, object)[] { (f + ".layers", layerBlocks[d]), (f + ".totlayer", list.Count(x => x.Domain == d)) }));
            B.Add("ME", "Mesh", me, [.. row]);
            B.Add("DATA", "ListBase", offsetData, OffsetRows(offsets));
            var data = list.Select(x => x.Data()).ToArray();
            if (_layout == Layout.Attributes)
            {
                var names = list.Select(x => B.Text(x.Name)).ToArray();
                var arrays = list.Select((x, i) => B.Add("DATA", "AttributeArray", B.NewAddress(), [("data", data[i]), ("size", x.Size)])).ToArray();
                B.Add("DATA", "Attribute", layers, [.. list.Select((x, i) => new (string, object)[] { ("name", names[i]), ("data_type", x.StorageType), ("domain", x.Domain), ("data", arrays[i]) })]);
            }
            else
            {
                for (var d = 0; d < 4; d++)
                {
                    var rows = list.Select((x, i) => (x, i)).Where(p => p.x.Domain == d)
                        .Select(p => new (string, object)[] { ("type", p.x.LayerType), ("name", p.x.Name), ("data", data[p.i]) }).ToArray();
                    if (rows.Length > 0) B.Add("DATA", "CustomDataLayer", layerBlocks[d], rows);
                }
            }
            return me;
        }

        /// <summary>番号の並びを、決まった番地のブロックに入れる（ListBase 1 つ = 16 バイト = 番号 4 つ）。</summary>
        private static (string, object)[][] OffsetRows(int[] offsets)
        {
            ulong Pair(int i) => (uint)(i < offsets.Length ? offsets[i] : 0) | (ulong)(uint)(i + 1 < offsets.Length ? offsets[i + 1] : 0) << 32;
            return [.. Enumerable.Range(0, (offsets.Length + 3) / 4).Select(i => new (string, object)[] { ("first", Pair(i * 4)), ("last", Pair(i * 4 + 2)) })];
        }

        public ulong Cube(int[]? materials = null, byte[]? sharp = null)
            => Mesh(CubePositions, [0, 4, 8, 12, 16, 20, 24], CubeCorners, materials, sharp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void New_mesh_layouts_are_read(bool attributes)
    {
        var m = new Modern(attributes ? Layout.Attributes : Layout.Layers);
        // 凹んだ矢じりの形（扇では外へはみ出す）
        var me = m.Mesh([[0, 0, 0], [2, -1, 0], [0.5f, 0, 0], [2, 1, 0]], [0, 4], [0, 1, 2, 3], uv: [0, 0, 1, 0, 0.5f, 0.5f, 1, 1]);
        var cube = m.Cube(sharp: [1, 1, 1, 1, 1, 1]);
        m.Scene(m.Object("矢じり", me), m.Object("平ら", cube));
        var model = Read(m.B.Build());
        Assert.Equal(2, model.Parts.Count);
        var part = model.Parts[0];
        Assert.Equal(2, part.TriangleCount);
        var area = 0f;
        for (var t = 0; t < part.Indices.Length; t += 3)
        {
            Vector3 P(int k) => new(part.Positions[part.Indices[t + k] * 3], part.Positions[part.Indices[t + k] * 3 + 1], 0);
            area += Vector3.Cross(P(1) - P(0), P(2) - P(0)).Z / 2;
        }
        Assert.Equal(0.5f * 1e6f, area, 10f);
        Assert.Contains(0.5f, part.CornerTexCoords!);
        // 平らな立方体の法線は軸の向き
        Assert.All(model.Parts[1].CornerNormals!, n => Assert.True(Math.Abs(n) is < 0.001f or > 0.999f));
    }

    [Fact]
    public void Hidden_objects_and_collections_are_left_out()
    {
        static int Count(Action<Modern> hide, params (string, object)[] first)
        {
            var m = new Modern(Layout.Layers);
            hide(m);
            var cube = m.Cube();
            m.Scene(m.Object("a", cube, first), m.Object("b", cube));
            try
            {
                return Read(m.B.Build()).Parts.Count;
            }
            catch (ModelLoadException)
            {
                return 0;
            }
        }
        Assert.Equal(2, Count(_ => { }));
        Assert.Equal(1, Count(_ => { }, ("restrictflag", 1)));
        Assert.Equal(1, Count(_ => { }, ("dt", 2)));
        Assert.Equal(1, Count(m => m.BaseFlag = 1 << 8));
        Assert.Equal(0, Count(m => m.CollectionFlag = 1));
        Assert.Equal(0, Count(m => m.LayerFlag = 1 << 4));
        Assert.Equal(0, Count(m => m.LayerFlag = 1 << 7));
    }

    [Fact]
    public void Collection_instances_are_placed_and_loops_end()
    {
        var m = new Modern(Layout.Layers);
        var cube = m.Cube();
        var library = m.B.NewAddress();
        var inner = m.Object("中", cube, ("loc", new[] { 1f, 0, 0 }));
        m.Scene(m.Object("e", 0, ("type", 0), ("transflag", 1 << 8), ("dup_group", library), ("loc", new[] { 0f, 0, 10 })));
        m.AddCollection(library, 0, inner);
        var part = Assert.Single(Read(m.B.Build()).Parts);
        AssertBox(part, new(-1000, -1000, 9000), new(1000, 1000, 11000));

        m = new Modern(Layout.Layers);
        cube = m.Cube();
        library = m.B.NewAddress();
        // 自分の入っているコレクションを出す物体（際限なく入れ子になる）
        var loop = m.Object("輪", cube, ("transflag", 1 << 8), ("dup_group", library));
        m.Scene(loop);
        m.AddCollection(library, 0, loop);
        Assert.InRange(Read(m.B.Build()).Parts.Count, 1, 100);
    }

    // ── モディファイア ──

    private static ModelPart Modified(Action<Modern, ulong> add, out RawModel model, float[][]? positions = null, int[]? offsets = null, int[]? corners = null)
    {
        var m = new Modern(Layout.Layers);
        var me = positions is null ? m.Cube() : m.Mesh(positions, offsets!, corners!);
        var first = m.B.NewAddress();
        var ob = m.Object("o", me, ("modifiers.first", first));
        add(m, first);
        m.Scene(ob);
        model = Read(m.B.Build());
        return Assert.Single(model.Parts);
    }

    [Fact]
    public void Mirror_joins_the_middle()
    {
        // x = 0 に開いた口がある、半分の箱
        float[][] half = [[0, -1, 0], [1, -1, 0], [1, 1, 0], [0, 1, 0], [0, -1, 1], [1, -1, 1], [1, 1, 1], [0, 1, 1]];
        var part = Modified((m, at) => m.B.Add("DATA", "MirrorModifierData", at, [("modifier.type", 5), ("modifier.mode", 1), ("flag", 1 << 3), ("tolerance", 0.001f)]), out _,
            half, [0, 4, 8, 12, 16, 20], [0, 3, 2, 1, 4, 5, 6, 7, 0, 1, 5, 4, 1, 2, 6, 5, 2, 3, 7, 6]);
        Assert.Equal(20, part.TriangleCount);
        Assert.Equal(12, part.VertexCount);
        Assert.Equal(4e9, Volume(part), 1e6);
    }

    [Fact]
    public void Array_repeats_by_relative_offset()
    {
        var part = Modified((m, at) => m.B.Add("DATA", "ArrayModifierData", at,
            [("modifier.type", 12), ("modifier.mode", 1), ("offset_type", 2), ("scale", new[] { 1.5f, 0, 0 }), ("count", 3)]), out _);
        Assert.Equal(36, part.TriangleCount);
        AssertBox(part, new(-1000, -1000, -1000), new(7000, 1000, 1000));
    }

    [Fact]
    public void Subdivision_moves_vertices_onto_the_limit_surface()
    {
        var part = Modified((m, at) => m.B.Add("DATA", "SubsurfModifierData", at,
            [("modifier.type", 1), ("modifier.mode", 1), ("levels", 2), ("flags", 16), ("quality", 3)]), out _);
        Assert.Equal(6 * 16 * 2, part.TriangleCount);
        // 1 段分けた形から手で計算した極限: 面の中心は (16·1 + 4·4·3/4 + 4·5/9) / 36、角は (9·5/9 + 4·3/2 + 1) / 24
        AssertBox(part, new(-839.506f), new(839.506f));
        Assert.Contains(Enumerable.Range(0, part.VertexCount),
            i => Vector3.Distance(new(500), new(part.Positions[i * 3], part.Positions[i * 3 + 1], part.Positions[i * 3 + 2])) < 0.01f);
    }

    [Fact]
    public void Solidify_closes_an_open_face()
    {
        var part = Modified((m, at) => m.B.Add("DATA", "SolidifyModifierData", at,
            [("modifier.type", 33), ("modifier.mode", 1), ("offset", 0.1f), ("offset_fac", -1f), ("flag", 1)]), out _,
            [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 4], [0, 1, 2, 3]);
        Assert.Equal(12, part.TriangleCount);
        AssertBox(part, new(0, 0, -100), new(1000, 1000, 0));
        Assert.Equal(1e8, Volume(part), 1e5);
    }

    [Fact]
    public void Unsupported_modifiers_are_noted_and_disabled_ones_are_not()
    {
        var part = Modified((m, at) =>
        {
            ulong second = m.B.NewAddress(), third = m.B.NewAddress();
            m.B.Add("DATA", "BevelModifierData", at, [("modifier.next", second), ("modifier.type", 24), ("modifier.mode", 1)]);
            m.B.Add("DATA", "BevelModifierData", second, [("modifier.next", third), ("modifier.type", 11), ("modifier.mode", 2)]);
            m.B.Add("DATA", "BevelModifierData", third, [("modifier.type", 8), ("modifier.mode", 1)]);
        }, out var model);
        Assert.Equal(12, part.TriangleCount);
        Assert.Equal("反映していないモディファイアがあります（ベベル）", Assert.Single(model.Notes));
    }

    // ── 壊れたファイル ──

    [Fact]
    public void Other_files_are_rejected()
    {
        Assert.Throws<ModelLoadException>(() => Read("BLENDER"u8.ToArray()));
        Assert.Throws<ModelLoadException>(() => Read(new byte[100]));
        Assert.Throws<ModelLoadException>(() => Read("BLENDER17-02v0600"u8.ToArray()));
    }

    [Fact]
    public void Truncated_files_are_rejected()
    {
        var data = OldFile(8, false);
        for (var n = 0; n < data.Length - 30; n += 97) Assert.Throws<ModelLoadException>(() => Read(data[..n]));
    }

    [Fact]
    public void Broken_values_never_throw_anything_else()
    {
        var m = new Modern(Layout.Attributes);
        var mirror = m.B.NewAddress();
        var subsurf = m.B.NewAddress();
        var ob = m.Object("o", m.Cube([0, 1, 2, 3, 4, 5]), ("modifiers.first", mirror));
        m.B.Add("DATA", "MirrorModifierData", mirror, [("modifier.next", subsurf), ("modifier.type", 5), ("modifier.mode", 1), ("flag", 1 << 3)]);
        m.B.Add("DATA", "SubsurfModifierData", subsurf, [("modifier.type", 1), ("modifier.mode", 1), ("levels", 1), ("quality", 3)]);
        m.Scene(ob);
        foreach (var source in new[] { m.B.Build(), OldFile(4, true) })
        {
            Assert.NotEmpty(Read(source).Parts);
            var random = new Random(7);
            for (var i = 0; i < 1500; i++)
            {
                var data = (byte[])source.Clone();
                for (var k = random.Next(1, 12); k > 0; k--) data[random.Next(17, data.Length)] = random.Next(3) == 0 ? (byte)255 : (byte)random.Next(256);
                try
                {
                    Read(data);
                }
                catch (ModelLoadException)
                {
                    // 読めない理由を伝えられればよい
                }
            }
        }
    }

    [Fact]
    public void Cancellation_stops_reading()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => BlendReader.Read(new MemoryStream(OldFile(8, false)), null, cancel.Token));
    }
}
