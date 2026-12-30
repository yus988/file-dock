using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using MiruDock.Model3D.Geometry;
using MiruDock.Model3D.IO;

namespace MiruDock.Model3D.Tests;

public class FbxReaderTests
{
    private static RawModel Read(params Fbx[] nodes) => FbxReader.Read(Fbx.Binary(7400, nodes), "x");

    /// <summary>三角形 1 つを、properties の配置の Model に置く。</summary>
    private static RawModel Placed(params Fbx[] properties)
        => Read(Fbx.File([Fbx.Model(1, "Tri", "Mesh", properties), Fbx.Triangle(2)], [Fbx.C(1, 0), Fbx.C(2, 1)]));

    private static Vector3 Corner(ModelPart part, int corner)
    {
        var v = part.Indices[corner] * 3;
        return new Vector3(part.Positions[v], part.Positions[v + 1], part.Positions[v + 2]);
    }

    private static Vector3 Normal(ModelPart part, int corner) => new(part.CornerNormals!.AsSpan(corner * 3, 3));

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"{expected} のはずが {actual}");

    private static void Near(float x, float y, float z, Vector3 actual) => Near(new Vector3(x, y, z), actual);

    // ───────── 書き方の違い ─────────

    [Theory]
    [InlineData(7400, true)]
    [InlineData(7400, false)]
    [InlineData(7500, true)]
    [InlineData(7100, true)]
    [InlineData(0, false)]
    public void Binary_and_ascii_give_the_same_model(int version, bool compress)
    {
        var nodes = Fbx.File(
            [
                Fbx.Model(1, "箱", "Mesh", Fbx.P("Lcl Translation", 10.0, 0.0, 0.0)),
                Fbx.Geometry(2, [0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0], [0, 1, 2, ~3],
                    Fbx.Layer("LayerElementNormal", "ByPolygonVertex", "Direct", new Fbx("Normals", new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 })),
                    Fbx.Layer("LayerElementUV", "ByPolygonVertex", "IndexToDirect", new Fbx("UV", new double[] { 0, 0, 1, 1 }), new Fbx("UVIndex", new[] { 0, 1, 1, 0 }))),
                new Fbx("Material", 3L, "Material::Red", "").With(Fbx.Properties(Fbx.P("DiffuseColor", 1.0, 0.0, 0.0))),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 1)]);
        var model = FbxReader.Read(version == 0 ? Fbx.Ascii(nodes) : Fbx.Binary(version, nodes, compress), "x");

        Assert.Equal(ModelFormat.Fbx, model.Format);
        Assert.Equal(UpAxis.Y, model.DefaultUp);
        Assert.False(model.UnitsAssumed);
        Assert.Empty(model.Notes);
        var part = Assert.Single(model.Parts);
        Assert.Equal("箱", part.Name);
        Assert.Equal(2, part.TriangleCount);
        Near(10, 0, 0, Corner(part, 0));
        Near(11, 1, 0, Corner(part, 2));
        Near(0, 0, 1, Normal(part, 5));
        Assert.Equal([0f, 0, 1, 1, 1, 1], part.CornerTexCoords![..6]);
        Assert.Equal([0, 0], part.TriangleMaterials!);
        Assert.Equal(new ModelMaterial("Red", new ModelColor(1, 0, 0)), Assert.Single(part.Materials!));
    }

    [Fact]
    public void Big_endian_binary_is_read()
    {
        // 三角形 1 つだけの、大きい桁から並ぶバイナリを直に書く
        using var ms = new MemoryStream();
        void Int(uint v) => ms.Write([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        void Node(string name, uint count, Action values, params Action[] children)
        {
            var start = ms.Position;
            Int(0);
            Int(count);
            Int(0);
            ms.WriteByte((byte)name.Length);
            ms.Write(Encoding.ASCII.GetBytes(name));
            var first = ms.Position;
            values();
            var length = ms.Position - first;
            foreach (var c in children) c();
            if (children.Length > 0) ms.Write(new byte[13]);
            var end = ms.Position;
            ms.Position = start;
            Int((uint)end);
            ms.Position = start + 8;
            Int((uint)length);
            ms.Position = end;
        }
        void Text(string s)
        {
            ms.WriteByte((byte)'S');
            Int((uint)s.Length);
            ms.Write(Encoding.ASCII.GetBytes(s));
        }
        void Double(double v)
        {
            var b = BitConverter.GetBytes(v);
            Array.Reverse(b);
            ms.WriteByte((byte)'D');
            ms.Write(b);
        }
        ms.Write("Kaydara FBX Binary  \0"u8);
        ms.Write([0x1A, 1]);
        Int(6000);
        Node("Objects", 0, () => { }, () => Node("Model", 2, () => { Text("a\0\u0001Model"); Text("Mesh"); },
            () => Node("Vertices", 9, () => { foreach (var v in new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) Double(v); }),
            () => Node("PolygonVertexIndex", 3, () => { foreach (var v in new[] { 0, 1, ~2 }) { ms.WriteByte((byte)'I'); Int((uint)v); } })));
        ms.Write(new byte[13]);
        var model = FbxReader.Read(ms.ToArray(), "x");
        Assert.Empty(model.Notes);
        Near(10, 0, 0, Corner(Assert.Single(model.Parts), 1));
    }

    [Fact]
    public void Ascii_values_may_start_on_the_next_line()
    {
        var text = Encoding.UTF8.GetString(Fbx.Ascii(Simple(), old: true)).Replace("Vertices: ", "Vertices: \r\r\n\t\t\t");
        var model = FbxReader.Read(Encoding.UTF8.GetBytes("; FBX 6.1.0 project file\nTakes: {\n\tKey: \n\t\t0,1.5,L\n\t\t,-2,3,L\n}\n" + text), "x");
        Assert.Empty(model.Notes);
        Assert.Equal(1, model.TriangleCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Version_6_1_has_the_mesh_inside_the_model_and_connects_by_name(bool binary)
    {
        // 6.1 の設定は Property: 名前, 型, 印, 値…（7.x より 1 つ少ない）
        static Fbx Old(params Fbx[] p) => new Fbx("Properties60").With(p);
        static Fbx P(string key, params object[] v) => new("Property", [key, "", "A+", .. v]);
        Fbx[] nodes =
        [
            new Fbx("Objects").With(
                new Fbx("Model", "Model::Parent", "Null").With(Old(P("Lcl Translation", 0.0, 5.0, 0.0))),
                new Fbx("Model", "Model::Quad", "Mesh").With(
                    Old(P("Lcl Translation", 1.0, 0.0, 0.0)),
                    new Fbx("Vertices", new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }),
                    new Fbx("PolygonVertexIndex", new[] { 0, 1, 2, ~3 }),
                    Fbx.Layer("LayerElementMaterial", "AllSame", "Direct", new Fbx("Materials", 0)),
                    Fbx.Layer("LayerElementTexture", "AllSame", "Direct", new Fbx("TextureId", 0))),
                new Fbx("Material", "Material::Blue", "").With(Old(P("DiffuseColor", 0.0, 0.0, 1.0))),
                new Fbx("Texture", "Texture::Pic", "").With(new Fbx("RelativeFilename", "pic.png")),
                new Fbx("Video", "Video::Pic", "Clip").With(new Fbx("Filename", "pic.png"), new Fbx("Content", new byte[] { 1, 2, 3 })),
                new Fbx("GlobalSettings").With(Old(P("UpAxis", 2), P("UpAxisSign", 1), P("FrontAxis", 1), P("FrontAxisSign", -1), P("CoordAxis", 0), P("CoordAxisSign", 1), P("UnitScaleFactor", 1.0)))),
            new Fbx("Connections").With(
                new Fbx("Connect", "OO", "Model::Parent", "Model::Scene"),
                new Fbx("Connect", "OO", "Model::Quad", "Model::Parent"),
                new Fbx("Connect", "OO", "Material::Blue", "Model::Quad"),
                new Fbx("Connect", "OO", "Texture::Pic", "Model::Quad"),
                new Fbx("Connect", "OO", "Video::Pic", "Texture::Pic")),
        ];
        var model = FbxReader.Read(binary ? Fbx.Binary(6100, nodes) : Fbx.Ascii(nodes, old: true), "x");
        Assert.Equal(UpAxis.Z, model.DefaultUp);
        var part = Assert.Single(model.Parts);
        Assert.Equal("Quad", part.Name);
        Assert.Equal(2, part.TriangleCount);
        Near(20, 60, 0, Corner(part, 2)); // cm → mm
        // 画像が Model に直につながっていても、材質に貼られる
        var used = part.Materials![part.TriangleMaterials![0]];
        Assert.Equal("Blue", used.Name);
        Assert.Equal(new ModelColor(1, 1, 1), used.Color);
        Assert.Equal([1, 2, 3], used.Texture!.Data!);
    }

    // ───────── 法線・UV・材質の対応付け ─────────

    /// <summary>三角形 2 つ（角は 0,1,2 と 0,2,3）に、角・頂点・面・全体ごとの番号を付けて読む。</summary>
    [Theory]
    [InlineData("ByPolygonVertex", new[] { 0, 1, 2, 3, 4, 5 })]
    [InlineData("ByVertex", new[] { 0, 1, 2, 0, 2, 3 })]
    [InlineData("ByVertice", new[] { 0, 1, 2, 0, 2, 3 })]
    [InlineData("ByPolygon", new[] { 0, 0, 0, 1, 1, 1 })]
    [InlineData("AllSame", new[] { 0, 0, 0, 0, 0, 0 })]
    public void Every_mapping_works_with_direct_and_index(string mapping, int[] expected)
    {
        foreach (var reference in new[] { "Direct", "IndexToDirect", "Index" })
        {
            // UV の u に番号を入れる。IndexToDirect は並びを逆にして、番号で元に戻す
            var direct = reference == "Direct";
            var uv = Enumerable.Range(0, 6).SelectMany(i => new double[] { direct ? i : 5 - i, 0 }).ToArray();
            var normals = Enumerable.Range(0, 6).SelectMany(i => new double[] { 1, direct ? i : 5 - i, 0 }).ToArray();
            int[] index = [5, 4, 3, 2, 1, 0];
            var part = Read(Fbx.File(
                [
                    Fbx.Model(1, "a", "Mesh"),
                    Fbx.Geometry(2, [0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0], [0, 1, ~2, 0, 2, ~3],
                        Fbx.Layer("LayerElementUV", mapping, reference, new Fbx("UV", uv), new Fbx("UVIndex", index)),
                        Fbx.Layer("LayerElementNormal", mapping, reference, new Fbx("Normals", normals), new Fbx("NormalsIndex", index))),
                ],
                [Fbx.C(1, 0), Fbx.C(2, 1)])).Parts[0];
            Assert.Equal(expected, Enumerable.Range(0, 6).Select(c => (int)part.CornerTexCoords![c * 2]));
            Assert.Equal(expected, Enumerable.Range(0, 6).Select(c => (int)MathF.Round(Normal(part, c).Y / Normal(part, c).X)));
        }
    }

    [Fact]
    public void Unknown_mapping_and_missing_normals_give_null_and_missing_indices_give_zero()
    {
        ModelPart Part(params Fbx[] layers)
            => Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2, layers)], [Fbx.C(1, 0), Fbx.C(2, 1)])).Parts[0];
        Assert.Null(Part().CornerNormals);
        Assert.Null(Part().CornerTexCoords);
        Assert.Null(Part().Materials);
        Assert.Null(Part(Fbx.Layer("LayerElementNormal", "ByEdge", "Direct", new Fbx("Normals", new double[9]))).CornerNormals);
        var part = Part(Fbx.Layer("LayerElementNormal", "ByPolygonVertex", "IndexToDirect", new Fbx("Normals", new double[] { 0, 0, 2 }), new Fbx("NormalsIndex", new[] { 0, -1, 99 })));
        Near(0, 0, 1, Normal(part, 0));
        Near(Vector3.Zero, Normal(part, 1));
        Near(Vector3.Zero, Normal(part, 2));
    }

    [Fact]
    public void Materials_are_assigned_by_polygon_in_connection_order()
    {
        Fbx Material(long id, string name) => new Fbx("Material", id, "Material::" + name, "").With(Fbx.Properties());
        var part = Read(Fbx.File(
            [
                Fbx.Model(1, "a", "Mesh"),
                // 4 角形・3 角形・3 角形。3 つ目は無い材質を指す
                Fbx.Geometry(2, [0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0], [0, 1, 2, ~3, 0, 1, ~2, 0, 2, ~3],
                    Fbx.Layer("LayerElementMaterial", "ByPolygon", "IndexToDirect", new Fbx("Materials", new[] { 1, 0, 7 }))),
                Material(3, "A"), Material(4, "B"),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(4, 1), Fbx.C(3, 1)])).Parts[0];
        Assert.Equal(["B", "A"], part.Materials!.Select(m => m.Name));
        Assert.Equal([1, 1, 0, -1], part.TriangleMaterials!);
    }

    // ───────── 多角形 ─────────

    [Fact]
    public void Concave_polygons_are_cut_without_covering_the_notch()
    {
        // コの字（面積 7）。扇で分けると切り欠きまで埋まる
        double[] v = [0, 0, 0, 3, 0, 0, 3, 3, 0, 2, 3, 0, 2, 1, 0, 1, 1, 0, 1, 3, 0, 0, 3, 0];
        for (var start = 0; start < 8; start++)
        {
            var polygon = Enumerable.Range(0, 8).Select(i => (start + i) % 8).ToArray();
            foreach (var reverse in new[] { false, true })
            {
                var p = reverse ? polygon.Reverse().ToArray() : polygon;
                p = [.. p[..7], ~p[7]];
                var part = Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Geometry(2, v, p)], [Fbx.C(1, 0), Fbx.C(2, 1)])).Parts[0];
                Assert.Equal(6, part.TriangleCount);
                var sign = reverse ? -1 : 1;
                var areas = Enumerable.Range(0, 6).Select(t => Vector3.Cross(Corner(part, t * 3 + 1) - Corner(part, t * 3), Corner(part, t * 3 + 2) - Corner(part, t * 3)).Z / 2 * sign).ToArray();
                Assert.All(areas, a => Assert.True(a > 0));
                Assert.Equal(7f, areas.Sum(), 3);
            }
        }
    }

    [Fact]
    public void Self_crossing_and_flat_polygons_still_give_n_minus_2_triangles()
    {
        var v = new List<double>();
        for (var i = 0; i < 5; i++) v.AddRange([Math.Cos(i * 4 * Math.PI / 5), 0, Math.Sin(i * 4 * Math.PI / 5)]); // 一筆書きの星
        for (var i = 0; i < 5; i++) v.AddRange([i, 0, 0]); // 一直線
        var part = Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Geometry(2, [.. v], [0, 1, 2, 3, ~4, 5, 6, 7, 8, ~9])], [Fbx.C(1, 0), Fbx.C(2, 1)])).Parts[0];
        Assert.Equal(6, part.TriangleCount);
    }

    // ───────── 配置 ─────────

    [Fact]
    public void Local_transform_follows_the_sdk_formula()
    {
        (double, double, double) t = (1, 2, 3), roff = (4, 5, 6), rp = (7, 8, 9), pre = (10, 20, 30), r = (40, 50, 60), post = (70, 80, 15), soff = (1.5, 2.5, 3.5), sp = (-1, -2, -3), s = (2, 3, 4);
        static Fbx P(string key, (double X, double Y, double Z) v) => Fbx.P(key, v.X, v.Y, v.Z);
        static Matrix4x4 T((double X, double Y, double Z) v, float sign = 1) => Matrix4x4.CreateTranslation(sign * (float)v.X, sign * (float)v.Y, sign * (float)v.Z);
        static Matrix4x4 X(double d) => Matrix4x4.CreateRotationX((float)(d * Math.PI / 180));
        static Matrix4x4 Y(double d) => Matrix4x4.CreateRotationY((float)(d * Math.PI / 180));
        static Matrix4x4 Z(double d) => Matrix4x4.CreateRotationZ((float)(d * Math.PI / 180));
        static Matrix4x4 Xyz((double X, double Y, double Z) v) => X(v.X) * Y(v.Y) * Z(v.Z);
        var orders = new Func<Matrix4x4>[]
        {
            () => X(40) * Y(50) * Z(60), () => X(40) * Z(60) * Y(50), () => Y(50) * Z(60) * X(40),
            () => Y(50) * X(40) * Z(60), () => Z(60) * X(40) * Y(50), () => Z(60) * Y(50) * X(40),
        };
        for (var order = 0; order < orders.Length; order++)
        {
            foreach (var active in new[] { 1, 0 })
            {
                Matrix4x4.Invert(Xyz(post), out var postInverse);
                // System.Numerics は行ベクトルなので、FBX の式と逆の順に掛ける
                var rotation = active == 1 ? postInverse * orders[order]() * Xyz(pre) : Xyz(r);
                var expected = T(sp, -1) * Matrix4x4.CreateScale(2, 3, 4) * T(sp) * T(soff) * T(rp, -1) * rotation * T(rp) * T(roff) * T(t);
                var part = Placed(P("Lcl Translation", t), P("RotationOffset", roff), P("RotationPivot", rp), P("PreRotation", pre), P("Lcl Rotation", r), P("PostRotation", post),
                    P("ScalingOffset", soff), P("ScalingPivot", sp), P("Lcl Scaling", s), Fbx.P("RotationOrder", order), Fbx.P("RotationActive", active)).Parts[0];
                Near(Vector3.Transform(Vector3.Zero, expected), Corner(part, 0));
                Near(Vector3.Transform(Vector3.UnitX, expected), Corner(part, 1));
                Near(Vector3.Transform(Vector3.UnitY, expected), Corner(part, 2));
            }
        }
    }

    [Theory]
    // 親: 拡大 (2,1,1)・Z に 90 度。子: 拡大 3・Z に 90 度・移動 (1,0,0)。子の点 (1,0,0) がどこへ行くか
    [InlineData(1, -3, 2)] // 親の拡大縮小の中で回る: 子の座標 (1,3,0) → 親で (2,3,0) → 90 度
    [InlineData(0, -6, 2)] // 回ってから親の拡大縮小: 向きは 180 度、大きさは 2 × 3
    [InlineData(2, -3, 2)] // すぐ上の親の拡大縮小は受け継がない: 大きさは 3
    public void Inherit_type_decides_how_the_parent_scale_reaches_the_child(int inherit, float x, float y)
    {
        var part = Read(Fbx.File(
            [
                Fbx.Model(1, "p", "Null", Fbx.P("Lcl Scaling", 2.0, 1.0, 1.0), Fbx.P("Lcl Rotation", 0.0, 0.0, 90.0)),
                Fbx.Model(2, "c", "Mesh", Fbx.P("Lcl Scaling", 3.0, 3.0, 3.0), Fbx.P("Lcl Rotation", 0.0, 0.0, 90.0), Fbx.P("Lcl Translation", 1.0, 0.0, 0.0), Fbx.P("InheritType", inherit)),
                Fbx.Triangle(3),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 2)])).Parts[0];
        Near(0, 2, 0, Corner(part, 0));
        Near(x, y, 0, Corner(part, 1));
    }

    [Fact]
    public void Geometric_transform_moves_only_the_shape_of_that_model()
    {
        var model = Read(Fbx.File(
            [
                Fbx.Model(1, "p", "Mesh", Fbx.P("GeometricTranslation", 0.0, 0.0, 5.0), Fbx.P("GeometricRotation", 0.0, 0.0, 90.0), Fbx.P("GeometricScaling", 2.0, 2.0, 2.0)),
                Fbx.Model(2, "c", "Mesh"),
                Fbx.Triangle(3),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 1), Fbx.C(3, 2)]));
        // 同じ形を 2 つの Model が使う
        Assert.Equal(["p", "c"], model.Parts.Select(p => p.Name));
        Near(0, 2, 5, Corner(model.Parts[0], 1));
        Near(1, 0, 0, Corner(model.Parts[1], 1));
    }

    [Fact]
    public void Mirrored_models_keep_faces_and_normals_outward()
    {
        var layers = new[]
        {
            Fbx.Layer("LayerElementNormal", "AllSame", "Direct", new Fbx("Normals", new double[] { 0, 0, 1 })),
            Fbx.Layer("LayerElementUV", "ByVertex", "Direct", new Fbx("UV", new double[] { 0, 0, 0.25, 0, 0, 0.5 })),
        };
        foreach (var (x, y, z) in new[] { (-1.0, 1.0, 1.0), (1.0, 1.0, -2.0), (-1.0, -1.0, -1.0), (1.0, 3.0, 2.0) })
        {
            var model = Read(Fbx.File([Fbx.Model(1, "a", "Mesh", Fbx.P("Lcl Scaling", x, y, z)), Fbx.Model(3, "b", "Mesh"), Fbx.Triangle(2, layers)], [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 0), Fbx.C(2, 3)]));
            var part = model.Parts[0];
            var face = Vector3.Normalize(Vector3.Cross(Corner(part, 1) - Corner(part, 0), Corner(part, 2) - Corner(part, 0)));
            Near(0, 0, Math.Sign(z), face);
            Near(face, Normal(part, 2));
            for (var c = 0; c < 3; c++)
            {
                Assert.Equal(Corner(part, c).X / (float)x * 0.25f, part.CornerTexCoords![c * 2], 5);
                Assert.Equal(Corner(part, c).Y / (float)y * 0.5f, part.CornerTexCoords![c * 2 + 1], 5);
            }
            // 裏返しは、形を共有するほかの Model に影響しない
            Near(1, 0, 0, Corner(model.Parts[1], 1));
            Assert.Equal(0.25f, model.Parts[1].CornerTexCoords![2]);
        }
    }

    [Fact]
    public void Template_values_are_used_when_the_model_does_not_have_them()
    {
        var nodes = Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2)], [Fbx.C(1, 0), Fbx.C(2, 1)]);
        var definitions = new Fbx("Definitions").With(new Fbx("ObjectType", "Model").With(new Fbx("PropertyTemplate", "FbxNode").With(Fbx.Properties(Fbx.P("Lcl Translation", 7.0, 0.0, 0.0)))));
        Near(7, 0, 0, Corner(Read([definitions, .. nodes]).Parts[0], 0));
    }

    [Theory]
    [InlineData(false, 100, 0)] // 骨は結び付けた時のまま: Model の配置（5,0,0）でなく、結び付けた時の配置
    [InlineData(true, 130, 0)] // 骨が動いていれば、その分も動く
    public void Skinned_mesh_is_placed_by_its_bones_when_the_node_disagrees(bool moved, float x, float y)
    {
        double[] At(double tx) => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, tx, 0, 0, 1];
        var part = Read(Fbx.File(
            [
                Fbx.Model(1, "a", "Mesh", Fbx.P("Lcl Translation", 5.0, 0.0, 0.0)), Fbx.Triangle(2),
                Fbx.Model(3, "bone", "LimbNode", Fbx.P("Lcl Translation", moved ? 50.0 : 20.0, 0.0, 0.0)),
                new Fbx("Deformer", 4L, "Deformer::", "Skin"),
                new Fbx("Deformer", 5L, "SubDeformer::", "Cluster").With(new Fbx("Indexes", new[] { 0, 1, 2 }), new Fbx("Weights", new double[] { 1, 1, 1 }),
                    new Fbx("Transform", At(80)), new Fbx("TransformLink", At(20))),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 0), Fbx.C(4, 2), Fbx.C(5, 4), Fbx.C(3, 5)])).Parts[0];
        Near(x, y, 0, Corner(part, 0));
    }

    [Fact]
    public void Skinned_mesh_is_not_moved_by_a_pose()
    {
        double[] at = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
        var part = Read(Fbx.File(
            [
                Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2),
                Fbx.Model(3, "bone", "LimbNode", Fbx.P("Lcl Translation", 50.0, 0.0, 0.0)),
                new Fbx("Deformer", 4L, "Deformer::", "Skin"),
                new Fbx("Deformer", 5L, "SubDeformer::", "Cluster").With(new Fbx("Indexes", new[] { 0 }), new Fbx("Transform", at), new Fbx("TransformLink", at)),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 0), Fbx.C(4, 2), Fbx.C(5, 4), Fbx.C(3, 5)])).Parts[0];
        Near(0, 0, 0, Corner(part, 0));
    }

    // ───────── 単位と軸 ─────────

    [Fact]
    public void Axes_are_turned_so_that_y_or_z_is_up()
    {
        // ファイルの座標で「右に 1、上に 2、手前に 3」の点が、いつも Y が上なら (1,2,3)、Z が上なら (1,-3,2) になる
        for (var up = 0; up < 3; up++)
        {
            for (var coord = 0; coord < 3; coord++)
            {
                if (coord == up) continue;
                var front = 3 - up - coord;
                for (var signs = 0; signs < 4; signs++)
                {
                    int us = (signs & 1) == 0 ? 1 : -1, cs = (signs & 2) == 0 ? 1 : -1;
                    // 手前 = 右 × 上（右手系）
                    var fs = (up - coord + 3) % 3 == 1 ? us * cs : -us * cs;
                    var p = new double[9];
                    p[coord] = cs * 1;
                    p[up] = us * 2;
                    p[front] = fs * 3;
                    p[3 + coord] = p[6 + up] = 1;
                    var model = Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Geometry(2, p, [0, 1, ~2])], [Fbx.C(1, 0), Fbx.C(2, 1)], Fbx.Axes(up, us, front, fs, coord, cs)));
                    Assert.Equal(up == 2 ? UpAxis.Z : UpAxis.Y, model.DefaultUp);
                    Near(up == 2 ? new Vector3(1, -3, 2) : new Vector3(1, 2, 3), Corner(model.Parts[0], 0));
                }
            }
        }
    }

    [Theory]
    [InlineData(1.0, 10)] // cm
    [InlineData(100.0, 1000)] // m
    [InlineData(2.54, 25.4)]
    [InlineData(0.0, 10)] // おかしな値は cm とみなす
    [InlineData(double.NaN, 10)]
    public void Unit_scale_is_converted_to_millimeters(double unit, float expected)
    {
        var model = Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2)], [Fbx.C(1, 0), Fbx.C(2, 1)], Fbx.Axes(unit: unit)));
        Near(expected, 0, 0, Corner(model.Parts[0], 1));
    }

    // ───────── 見えるもの ─────────

    [Fact]
    public void Hidden_models_are_not_shown_and_visibility_is_inherited()
    {
        var model = Read(Fbx.File(
            [
                Fbx.Model(1, "見える", "Mesh"), Fbx.Model(2, "Visibility", "Mesh", Fbx.P("Visibility", 0.0)), Fbx.Model(3, "Show", "Mesh", Fbx.P("Show", 0)),
                Fbx.Model(4, "Visibility の子", "Mesh"), Fbx.Model(5, "Show の子", "Mesh"), Fbx.Model(6, "受け継がない子", "Mesh", Fbx.P("VisibilityInheritance", 0)),
                Fbx.Triangle(9),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 0), Fbx.C(3, 0), Fbx.C(4, 2), Fbx.C(5, 3), Fbx.C(6, 2), .. Enumerable.Range(1, 6).Select(i => Fbx.C(9, i))]));
        Assert.Equal(["見える", "Show の子", "受け継がない子"], model.Parts.Select(p => p.Name));
        Assert.Contains("非表示", Assert.Throws<ModelLoadException>(() => Placed(Fbx.P("Visibility", 0.0))).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_the_finest_level_of_a_lod_group_is_shown(bool byAttribute)
    {
        var model = Read(Fbx.File(
            [
                Fbx.Model(1, "group", byAttribute ? "Null" : "LodGroup"), new Fbx("NodeAttribute", 8L, "NodeAttribute::", byAttribute ? "LodGroup" : "Null"),
                Fbx.Model(2, "空の段", "Null"), Fbx.Model(3, "細かい段", "Null"), Fbx.Model(4, "細かい形", "Mesh"), Fbx.Model(5, "粗い形", "Mesh"), Fbx.Model(6, "粗い形の子", "Mesh"),
                Fbx.Triangle(9),
            ],
            [Fbx.C(1, 0), Fbx.C(8, 1), Fbx.C(2, 1), Fbx.C(3, 1), Fbx.C(5, 1), Fbx.C(4, 3), Fbx.C(6, 5), Fbx.C(9, 4), Fbx.C(9, 5), Fbx.C(9, 6)]));
        Assert.Equal(["細かい形"], model.Parts.Select(p => p.Name));
        Assert.Contains("LOD", Assert.Single(model.Notes));
    }

    [Fact]
    public void Nurbs_are_noted()
    {
        var model = Read(Fbx.File(
            [Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2), Fbx.Model(3, "n", "NurbsSurface"), new Fbx("Geometry", 4L, "Geometry::", "NurbsSurface")],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 0), Fbx.C(4, 3)]));
        Assert.Contains("NURBS・パッチの曲面 1 個", Assert.Single(model.Notes));
    }

    // ───────── 材質と画像 ─────────

    private static (ModelPart Part, RawModel Model) WithMaterial(Fbx material, Fbx[] extra, Fbx[] connections, string? path = null)
    {
        var nodes = Fbx.File(
            [
                Fbx.Model(1, "a", "Mesh"),
                Fbx.Triangle(2, Fbx.Layer("LayerElementUV", "ByVertex", "Direct", new Fbx("UV", new double[] { 0, 0, 0.5, 0, 0, 1 }))),
                material, .. extra,
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 1), .. connections]);
        var model = FbxReader.Read(Fbx.Binary(7400, nodes), "x", path);
        return (model.Parts[0], model);
    }

    private static Fbx Material(params Fbx[] properties) => new Fbx("Material", 3L, "Material::M", "").With(Fbx.Properties(properties));

    [Fact]
    public void Material_colors_and_opacity()
    {
        static ModelColor Color(params Fbx[] p) => WithMaterial(Material(p), [], []).Part.Materials![0].Color;
        Assert.Equal(new ModelColor(0.8f, 0.8f, 0.8f), Color());
        Assert.Equal(new ModelColor(0.5f, 0.25f, 0), Color(Fbx.P("DiffuseColor", 1.0, 0.5, 0.0), Fbx.P("DiffuseFactor", 0.5)));
        Assert.Equal(new ModelColor(1, 0, 0), Color(Fbx.P("DiffuseColor", 5.0, -1.0, 0.0)));
        Assert.Equal(0.25f, Color(Fbx.P("Opacity", 0.25), Fbx.P("TransparencyFactor", 1.0)).A);
        Assert.Equal(0.6f, Color(Fbx.P("TransparencyFactor", 0.4)).A, 5);
        // 透ける色が黒なら、割合が 1 でも透けない（Maya の書き方）
        Assert.Equal(1f, Color(Fbx.P("TransparentColor", 0.0, 0.0, 0.0), Fbx.P("TransparencyFactor", 1.0)).A);
        Assert.Equal(0f, Color(Fbx.P("TransparentColor", 1.0, 1.0, 1.0), Fbx.P("TransparencyFactor", 1.0)).A);
        Assert.Equal(new ModelColor(0, 1, 0), Color(Fbx.P("DiffuseColor", 0.8, 0.8, 0.8), Fbx.P("3dsMax|Parameters|base_color", 0.0, 1.0, 0.0, 1.0)));
        Assert.Equal(new ModelColor(0, 0, 1), Color(Fbx.P("Maya|baseColor", 0.0, 0.0, 1.0)));
    }

    [Theory]
    [InlineData("DiffuseColor")]
    [InlineData("Maya|baseColor")]
    [InlineData("3dsMax|Parameters|base_color_map")]
    public void Embedded_texture_is_used_with_white_color(string property)
    {
        byte[] png = [1, 2, 3, 4, 5];
        Fbx[] extra =
        [
            new Fbx("Texture", 4L, "Texture::T", "").With(new Fbx("FileName", @"C:\work\絵.png"), new Fbx("RelativeFilename", "絵.png")),
            new Fbx("Video", 5L, "Video::V", "Clip").With(new Fbx("RelativeFilename", "絵.png"), new Fbx("Content", png)),
        ];
        var (part, model) = WithMaterial(Material(Fbx.P("DiffuseColor", 0.1, 0.1, 0.1), Fbx.P("Opacity", 0.5)), extra, [Fbx.C(4, 3, property), Fbx.C(5, 4)]);
        var material = part.Materials![0];
        Assert.Equal(new ModelColor(1, 1, 1, 0.5f), material.Color);
        Assert.Equal(png, material.Texture!.Data!);
        Assert.Equal("絵.png", material.Texture.Name);
        Assert.Equal([0f, 0, 0.5f, 0, 0, 1], part.CornerTexCoords!);
        Assert.Empty(model.Notes);

        // ASCII の埋め込みは base64
        var ascii = Fbx.Ascii(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2), Material(), .. extra], [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 1), Fbx.C(4, 3, property), Fbx.C(5, 4)]));
        Assert.Equal(png, FbxReader.Read(ascii, "x").Parts[0].Materials![0].Texture!.Data!);
    }

    [Fact]
    public void Texture_files_are_located_next_to_the_model_and_missing_ones_are_noted()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Combine("textures"));
        File.WriteAllBytes(dir.Combine("textures", "a.png"), [1]);
        Fbx Texture(string file) => new Fbx("Texture", 4L, "Texture::T", "").With(new Fbx("FileName", @"Z:\old\" + file), new Fbx("RelativeFilename", @"..\old\" + file));
        var path = dir.Combine("m.fbx");
        var found = WithMaterial(Material(), [Texture("a.png")], [Fbx.C(4, 3, "DiffuseColor")], path);
        Assert.Equal(dir.Combine("textures", "a.png"), found.Part.Materials![0].Texture!.FilePath);
        Assert.Empty(found.Model.Notes);
        var missing = WithMaterial(Material(Fbx.P("DiffuseColor", 1.0, 0.0, 0.0)), [Texture("b.png")], [Fbx.C(4, 3, "DiffuseColor")], path);
        Assert.Equal(new ModelMaterial("M", new ModelColor(1, 0, 0)), missing.Part.Materials![0]);
        Assert.Contains("画像 1 個", Assert.Single(missing.Model.Notes));
        // 色でない画像（凹凸など）が無くても、見え方は変わらないので知らせない
        Assert.Empty(WithMaterial(Material(), [Texture("b.png")], [Fbx.C(4, 3, "NormalMap")], path).Model.Notes);
    }

    [Fact]
    public void Texture_swap_scale_and_offset_are_applied_to_the_coordinates()
    {
        Fbx[] extra =
        [
            new Fbx("Texture", 4L, "Texture::T", "").With(new Fbx("RelativeFilename", "a.png"),
                Fbx.Properties(Fbx.P("UVSwap", 1), Fbx.P("Scaling", 2.0, 4.0, 1.0), Fbx.P("Translation", 0.25, 0.5, 0.0))),
            new Fbx("Video", 5L, "Video::V", "Clip").With(new Fbx("Content", new byte[] { 1 })),
        ];
        var part = WithMaterial(Material(), extra, [Fbx.C(4, 3, "DiffuseColor"), Fbx.C(5, 4)]).Part;
        Assert.Equal([0.25f, 0.5f, 0.25f, 2.5f, 2.25f, 0.5f], part.CornerTexCoords!);
    }

    // ───────── 壊れたファイル ─────────

    private static Fbx[] Simple() => Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2)], [Fbx.C(1, 0), Fbx.C(2, 1)]);

    [Fact]
    public void Not_an_fbx_is_rejected()
    {
        Assert.Throws<ModelLoadException>(() => FbxReader.Read([], "x"));
        Assert.Throws<ModelLoadException>(() => FbxReader.Read("solid x\nendsolid"u8.ToArray(), "x"));
        Assert.Throws<ModelLoadException>(() => FbxReader.Read(new byte[1000], "x"));
        Assert.Throws<ModelLoadException>(() => FbxReader.Read(Fbx.Binary(7400, []), "x"));
        Assert.Contains("6.0 より前", Assert.Throws<ModelLoadException>(() => FbxReader.Read(Fbx.Binary(5800, []), "x")).Message);
    }

    [Theory]
    [InlineData(7400)]
    [InlineData(7500)]
    [InlineData(6100)]
    [InlineData(0)]
    public void Cut_or_corrupt_files_never_fail_in_an_unexpected_way(int version)
    {
        var nodes = Fbx.File(
            [
                Fbx.Model(1, "a", "Mesh"),
                Fbx.Triangle(2, Fbx.Layer("LayerElementUV", "ByVertex", "IndexToDirect", new Fbx("UV", new double[] { 0, 0, 0.5, 0, 0, 1 }), new Fbx("UVIndex", new[] { 0, 1, 2 })),
                    Fbx.Layer("LayerElementMaterial", "ByPolygon", "IndexToDirect", new Fbx("Materials", new[] { 0 }))),
                Material(),
            ],
            [Fbx.C(1, 0), Fbx.C(2, 1), Fbx.C(3, 1)]);
        var good = version == 0 ? Fbx.Ascii(nodes) : Fbx.Binary(version, nodes);
        void Try(byte[] data)
        {
            try
            {
                foreach (var p in FbxReader.Read(data, "x").Parts)
                {
                    Assert.All(p.Indices, i => Assert.InRange(i, 0, p.VertexCount - 1));
                    Assert.All(p.Positions, v => Assert.True(float.IsFinite(v)));
                    if (p.TriangleMaterials is not null) Assert.All(p.TriangleMaterials, m => Assert.InRange(m, -1, p.Materials!.Count - 1));
                }
            }
            catch (ModelLoadException)
            {
            }
        }
        for (var length = 0; length < good.Length; length++) Try(good[..length]);
        var random = new Random(1);
        for (var i = 0; i < 4000; i++)
        {
            var bad = (byte[])good.Clone();
            for (var k = random.Next(1, 4); k > 0; k--) bad[random.Next(27, bad.Length)] = (byte)random.Next(256);
            Try(bad);
        }
    }

    [Fact]
    public void A_file_cut_after_the_mesh_shows_what_was_read()
    {
        // つながりの後ろが切れている
        var data = Fbx.Binary(7400, [.. Simple(), new Fbx("Extra", "あとの節").With(new Fbx("Inner", 1))]);
        var model = FbxReader.Read(data[..^190], "x");
        Assert.Equal(1, model.TriangleCount);
        Assert.Contains("壊れている", Assert.Single(model.Notes));
    }

    [Fact]
    public void Polygons_pointing_outside_are_dropped()
    {
        var model = Read(Fbx.File(
            [Fbx.Model(1, "a", "Mesh"), Fbx.Geometry(2, [0, 0, 0, 1, 0, 0, 0, 1, 0, double.NaN, 0, 0], [0, 1, ~2, 0, 1, ~9, 0, 1, ~3, 0, ~1, 0, 1])],
            [Fbx.C(1, 0), Fbx.C(2, 1)]));
        Assert.Equal(1, model.TriangleCount);
        Assert.Contains("壊れている", Assert.Single(model.Notes));
    }

    [Fact]
    public void Parent_loops_end()
    {
        var model = Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Model(3, "b", "Null"), Fbx.Triangle(2)], [Fbx.C(1, 3), Fbx.C(3, 1), Fbx.C(1, 1), Fbx.C(2, 1)]));
        Assert.Equal(1, model.TriangleCount);
    }

    [Fact]
    public void Deep_parents_and_deep_nodes_do_not_overflow_the_stack()
    {
        const int depth = 20_000;
        var models = Enumerable.Range(10, depth).Select(i => Fbx.Model(i, "m", "Null", Fbx.P("Lcl Translation", 1.0, 0.0, 0.0)));
        var links = Enumerable.Range(10, depth).Select(i => Fbx.C(i, i + 1));
        var model = Read(Fbx.File([Fbx.Model(1, "a", "Mesh"), Fbx.Triangle(2), .. models], [Fbx.C(1, 10), Fbx.C(2, 1), .. links]));
        Near(depth, 0, 0, Corner(model.Parts[0], 0));

        var text = Encoding.ASCII.GetBytes("; FBX 7.4.0 project file\n" + string.Concat(Enumerable.Repeat("A: {\n", 200_000)));
        Assert.Throws<ModelLoadException>(() => FbxReader.Read(text, "x"));
    }

    [Fact]
    public void Lying_array_sizes_do_not_allocate()
    {
        // 頂点の配列の「個数」を 20 億にする（中身は数バイト）
        var data = Fbx.Binary(7400, Simple());
        var at = data.AsSpan().IndexOf("Vertices"u8) + 8;
        Assert.Equal((byte)'d', data[at]);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at + 1), 2_000_000_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var model = FbxReader.Read(data, "x");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);
        Assert.Equal(1, model.TriangleCount);
        Assert.NotEmpty(model.Notes);
    }

    [Fact]
    public void Too_many_triangles_by_instancing_is_refused()
    {
        // 小さな形を何度も置いて、上限を超える
        const int side = 30_000;
        var index = Enumerable.Range(0, side * 3).Select(i => i % 3 == 2 ? ~2 : i % 3).ToArray();
        var models = Enumerable.Range(10, 700).Select(i => Fbx.Model(i, "m", "Mesh")).ToArray();
        var links = Enumerable.Range(10, 700).SelectMany(i => new[] { Fbx.C(i, 0), Fbx.C(2, i) });
        var ex = Assert.Throws<ModelLoadException>(() => Read(Fbx.File([Fbx.Geometry(2, [0, 0, 0, 1, 0, 0, 0, 1, 0], index), .. models], [.. links])));
        Assert.Contains("三角形が多すぎる", ex.Message);
    }

    [Fact]
    public void Cancellation_stops_reading()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FbxReader.Read(Fbx.Binary(7400, Simple()), "x", null, cts.Token));
    }
}
