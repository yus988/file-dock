using System.IO.Compression;
using System.Text;
using FileDock.Model3D.Geometry;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Tests;

public class StlReaderTests
{
    [Fact]
    public void Binary_reads_all_triangles()
    {
        var model = StlReader.Read(TestModels.BinaryStl(TestModels.Cube()), "cube");
        Assert.Equal(ModelFormat.Stl, model.Format);
        Assert.Equal(UpAxis.Z, model.DefaultUp);
        Assert.True(model.UnitsAssumed);
        Assert.Equal(12, model.TriangleCount);
    }

    [Fact]
    public void Binary_starting_with_solid_is_read_as_binary()
    {
        // ヘッダーが "solid" で始まるバイナリ（実在する書き出しソフトがある）。大きさが 84 + 50n ならバイナリ
        var data = TestModels.BinaryStl(TestModels.Cube(), "solid exported by some tool");
        Assert.True(StlReader.IsBinary(data, out var count));
        Assert.Equal(12, count);
        Assert.Equal(12, StlReader.Read(data, "x").TriangleCount);
    }

    [Fact]
    public void Ascii_reads_triangles_and_coordinates()
    {
        var data = Encoding.ASCII.GetBytes(TestModels.AsciiStl(TestModels.Cube(4)));
        Assert.False(StlReader.IsBinary(data, out _));
        var model = StlReader.Read(data, "cube");
        Assert.Equal(12, model.TriangleCount);
        var p = model.Parts.SelectMany(part => part.Positions).ToArray();
        Assert.Equal(2f, p.Max());
        Assert.Equal(-2f, p.Min());
    }

    [Fact]
    public void Truncated_binary_reads_the_complete_triangles()
    {
        // 数が合わないバイナリ（書き出しの誤り・途中で切れたファイル）は、入っている分だけ読む
        var data = TestModels.BinaryStl(TestModels.Cube());
        Assert.Equal(11, StlReader.Read(data.AsSpan(0, data.Length - 20).ToArray(), "x").TriangleCount);
    }
}

public class ObjReaderTests
{
    [Fact]
    public void Quads_are_fan_triangulated_and_negative_indices_work()
    {
        const string obj = """
            # 四角 1 つ（負の番号）と五角形 1 つ
            v 0 0 0
            v 1 0 0
            v 1 1 0
            v 0 1 0
            f -4 -3 -2 -1
            v 2 0 0
            f 2 5 3
            f 1/1/1 2/2/2 3/3/3 4/4/4 1/1/1
            """;
        var model = ObjReader.Read(Encoding.UTF8.GetBytes(obj), "t", null);
        Assert.Equal(ModelFormat.Obj, model.Format);
        Assert.Equal(UpAxis.Y, model.DefaultUp);
        Assert.Equal(2 + 1 + 3, model.TriangleCount);
    }

    [Fact]
    public void Material_colors_split_parts()
    {
        const string obj = """
            mtllib colors.mtl
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 0 0 1
            usemtl red
            f 1 2 3
            usemtl blue
            f 1 2 4
            """;
        const string mtl = """
            newmtl red
            Kd 1 0 0
            newmtl blue
            Kd 0 0 1
            """;
        var model = ObjReader.Read(Encoding.UTF8.GetBytes(obj), "t", name => name == "colors.mtl" ? Encoding.UTF8.GetBytes(mtl) : null);
        Assert.Equal(2, model.Parts.Count);
        var red = model.Parts.Single(p => p.Color is { R: 1, B: 0 });
        var blue = model.Parts.Single(p => p.Color is { R: 0, B: 1 });
        Assert.Equal(1, red.TriangleCount);
        Assert.Equal(1, blue.TriangleCount);
    }

    [Fact]
    public void Textured_material_uses_default_color()
    {
        const string obj = "mtllib m.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl tex\nf 1 2 3\n";
        const string mtl = "newmtl tex\nKd 0 0 0\nmap_Kd base.png\n";
        var model = ObjReader.Read(Encoding.UTF8.GetBytes(obj), "t", _ => Encoding.UTF8.GetBytes(mtl));
        Assert.Null(model.Parts.Single().Color);
    }

    [Fact]
    public void Binary_object_file_is_rejected()
    {
        // C / C++ のオブジェクト ファイル（.obj）を 3D モデルとして読まない
        var data = new byte[] { 0x4C, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x20 };
        Assert.Throws<ModelLoadException>(() => ObjReader.Read(data, "x", null));
    }
}

public class ThreeMfReaderTests
{
    private static MemoryStream Zip(string model, string? rels = null)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (rels is not null) Write(zip, "_rels/.rels", rels);
            Write(zip, "3D/3dmodel.model", model);
        }
        ms.Position = 0;
        return ms;
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
        w.Write(text);
    }

    private const string Tetra = """
        <mesh>
          <vertices>
            <vertex x="0" y="0" z="0" /><vertex x="1" y="0" z="0" /><vertex x="0" y="1" z="0" /><vertex x="0" y="0" z="1" />
          </vertices>
          <triangles>
            <triangle v1="0" v2="2" v3="1" /><triangle v1="0" v2="1" v3="3" /><triangle v1="0" v2="3" v3="2" /><triangle v1="1" v2="2" v3="3" />
          </triangles>
        </mesh>
        """;

    [Fact]
    public void Build_items_components_transforms_and_colors()
    {
        var model = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <model unit="centimeter" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">
              <resources>
                <basematerials id="10"><base name="red" displaycolor="#FF0000" /><base name="green" displaycolor="#00FF00FF" /></basematerials>
                <object id="1" type="model" pid="10" pindex="1">{Tetra}</object>
                <object id="2" type="model">
                  <components>
                    <component objectid="1" />
                    <component objectid="1" transform="1 0 0 0 1 0 0 0 1 5 0 0" />
                  </components>
                </object>
              </resources>
              <build>
                <item objectid="2" transform="1 0 0 0 1 0 0 0 1 0 0 10" />
              </build>
            </model>
            """;
        using var stream = Zip(model);
        var raw = ThreeMfReader.Read(stream, "t");
        Assert.Equal(ModelFormat.ThreeMf, raw.Format);
        Assert.False(raw.UnitsAssumed);
        Assert.Equal(8, raw.TriangleCount);
        Assert.All(raw.Parts, p => Assert.Equal(0f, p.Color!.Value.R));
        Assert.All(raw.Parts, p => Assert.Equal(1f, p.Color!.Value.G));
        var xs = raw.Parts.SelectMany(p => p.Positions.Where((_, i) => i % 3 == 0)).ToArray();
        var zs = raw.Parts.SelectMany(p => p.Positions.Where((_, i) => i % 3 == 2)).ToArray();
        // cm → mm（10 倍）。2 つ目の部品は x に 5 cm、全体は z に 10 cm ずれる
        Assert.Equal(60f, xs.Max(), 3);
        Assert.Equal(0f, xs.Min(), 3);
        Assert.Equal(100f, zs.Min(), 3);
        Assert.Equal(110f, zs.Max(), 3);
    }

    [Fact]
    public void Model_path_comes_from_relationships()
    {
        const string rels = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel" />
            </Relationships>
            """;
        var model = $"""
            <model unit="millimeter" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">
              <resources><object id="1" type="model">{Tetra}</object></resources>
              <build><item objectid="1" /></build>
            </model>
            """;
        using var stream = Zip(model, rels);
        var raw = ThreeMfReader.Read(stream, "t");
        Assert.Equal(4, raw.TriangleCount);
        Assert.Null(raw.Parts[0].Color);
    }

    [Fact]
    public void Not_a_zip_throws()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("not a zip"));
        Assert.ThrowsAny<ModelLoadException>(() => ThreeMfReader.Read(stream, "t"));
    }
}

public class FdMeshReaderTests
{
    [Fact]
    public void Reads_parts_names_and_colors()
    {
        var data = TestModels.FdMesh(TestModels.Tetra("ボディ", [0.2f, 0.4f, 0.6f, 1f]), TestModels.Tetra("ねじ", [0, 0, 0, -1f], 3));
        using var stream = new MemoryStream(data);
        var raw = FdMeshReader.Read(stream, ModelFormat.Step);
        Assert.Equal(ModelFormat.Step, raw.Format);
        Assert.Equal(UpAxis.Z, raw.DefaultUp);
        Assert.False(raw.UnitsAssumed);
        Assert.Equal(2, raw.Parts.Count);
        Assert.Equal("ボディ", raw.Parts[0].Name);
        Assert.Equal(0.4f, raw.Parts[0].Color!.Value.G, 5);
        Assert.Null(raw.Parts[1].Color);
        Assert.Equal(8, raw.TriangleCount);
    }

    [Fact]
    public void Bad_magic_throws()
    {
        var data = TestModels.FdMesh(TestModels.Tetra("a", [0, 0, 0, -1f]));
        data[0] = (byte)'X';
        using var stream = new MemoryStream(data);
        Assert.Throws<ModelLoadException>(() => FdMeshReader.Read(stream));
    }

    [Fact]
    public void Truncated_throws()
    {
        var data = TestModels.FdMesh(TestModels.Tetra("a", [0, 0, 0, -1f]));
        using var stream = new MemoryStream(data, 0, data.Length - 8);
        Assert.ThrowsAny<ModelLoadException>(() => FdMeshReader.Read(stream));
    }

    [Fact]
    public void Index_out_of_range_throws()
    {
        var data = TestModels.FdMesh(("a", [0, 0, 0, -1f], [0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, 7]));
        using var stream = new MemoryStream(data);
        Assert.Throws<ModelLoadException>(() => FdMeshReader.Read(stream));
    }
}
