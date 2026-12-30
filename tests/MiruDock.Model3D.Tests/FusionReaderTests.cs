using System.Text;
using System.Text.RegularExpressions;
using MiruDock.Model3D.Acis;
using MiruDock.Model3D.Fusion;
using MiruDock.Model3D.Geometry;
using MiruDock.Model3D.IO;

namespace MiruDock.Model3D.Tests;

/// <summary>Fusion（.f3d）と、その中の形（ASM のバイナリ）。見本は FusionBuilder で組み立てる（本物の設計は同梱しない）。</summary>
public class FusionReaderTests
{
    private static int Count(string step, string entity) => Regex.Matches(step, $"=\\(?{entity}\\(").Count;

    private static string Step(AcisFile file, out AcisStepResult result)
    {
        using var ms = new MemoryStream();
        result = AcisStepDocument.Write(ms, AcisStepWriter.Bodies(file).Select(b => new AcisStepBody(file, b, $"b{b}")).ToList());
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string WriteStep(FusionReader reader)
    {
        using var ms = new MemoryStream();
        reader.WriteStep(ms, CancellationToken.None);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>変換プログラムの代わり: STEP に書いた製品ごとに、同じ名前の四面体を返す。</summary>
    private static RawModel Shapes(string step) => new(
        Regex.Matches(step, @"=PRODUCT\('([^']+)'").Select(m => new ModelPart(m.Groups[1].Value, [0, 0, 0, 10, 0, 0, 0, 10, 0, 0, 0, 10], [0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3], null)).ToList(),
        ModelFormat.Fusion, UpAxis.Z, unitsAssumed: false);

    [Fact]
    public void Box_becomes_a_closed_step_solid_in_millimeters()
    {
        var asm = new AsmBuilder();
        asm.Unknown();
        asm.Box(5, 2, 3, 4);
        var file = AcisFile.Parse(asm.Build(), millimeters: 10);
        var body = Assert.Single(AcisStepWriter.Bodies(file));
        Assert.Equal(1, body);
        Assert.Equal(5, AcisStepWriter.KeyOf(file, body));
        var step = Step(file, out var result);
        Assert.Equal(new AcisStepResult(1, 6, 0), result);
        Assert.Equal(1, Count(step, "MANIFOLD_SOLID_BREP"));
        Assert.Equal(6, Count(step, "ADVANCED_FACE"));
        Assert.Equal(12, Count(step, "EDGE_CURVE"));
        Assert.Equal(24, Count(step, "ORIENTED_EDGE"));
        Assert.Equal(8, Count(step, "VERTEX_POINT"));
        // 2 × 3 × 4 cm → mm。遠い角
        Assert.Contains("CARTESIAN_POINT('',(20.,30.,40.))", step);
        // どの辺も、向きの違う 2 つの面から 1 回ずつ使う（閉じた立体の条件）
        var uses = Regex.Matches(step, @"ORIENTED_EDGE\('',\*,\*,#(\d+),\.([TF])\.\)").GroupBy(m => m.Groups[1].Value).ToList();
        Assert.Equal(12, uses.Count);
        Assert.All(uses, u => Assert.Equal(["F", "T"], u.Select(m => m.Groups[2].Value).Order()));
    }

    [Fact]
    public void Cylinder_keeps_its_exact_surface()
    {
        var asm = new AsmBuilder();
        asm.Cylinder(1, 0.5, 2);
        var step = Step(AcisFile.Parse(asm.Build(), millimeters: 10), out var result);
        Assert.Equal(new AcisStepResult(1, 3, 0), result);
        Assert.Matches(@"CYLINDRICAL_SURFACE\('',#\d+,5\.\)", step);
        Assert.Equal(2, Count(step, "CIRCLE"));
        Assert.Equal(2, Count(step, "PLANE"));
    }

    [Fact]
    public void Unit_comes_from_the_header_unless_given_and_history_is_ignored()
    {
        var asm = new AsmBuilder();
        asm.Box(1, 1, 1, 1);
        var file = AcisFile.Parse(asm.Build(unit: 25.4, history: true));
        Assert.Equal(25.4, file.MillimetersPerUnit);
        // 後ろに残っている前の形（履歴）は出さない
        Assert.Single(AcisStepWriter.Bodies(file));
        Assert.Equal(asm.Next, file.ActiveCount);
        Assert.True(file.Count > file.ActiveCount);
    }

    [Fact]
    public void Broken_shape_data_is_reported_as_a_load_error()
    {
        var asm = new AsmBuilder();
        asm.Box(1, 1, 1, 1);
        var data = asm.Build();
        Assert.Throws<ModelLoadException>(() => AcisFile.Parse("not a model"u8.ToArray()));
        Assert.Throws<ModelLoadException>(() => AcisFile.Parse(data[..30]));
        // 途中で切れたもの・1 バイト化けたものは、読めた所まで出すか、読めないと伝える（それ以外の例外で落ちない・止まらない）
        for (var n = 60; n < data.Length; n += 37)
        {
            var cut = data[..n];
            var flipped = (byte[])data.Clone();
            flipped[n] ^= 0x5A;
            foreach (var bad in new[] { cut, flipped })
            {
                try
                {
                    Step(AcisFile.Parse(bad, millimeters: 10), out _);
                }
                catch (ModelLoadException)
                {
                }
            }
        }
    }

    /// <summary>「台座」（箱、色付き）の中に「回転軸」（円筒）を 2 回置いた設計。</summary>
    private static FusionBuilder Assembly(byte[]? brokenMeta = null)
    {
        var f3d = new FusionBuilder { BrokenMeta = brokenMeta };
        var baseAsm = new AsmBuilder();
        baseAsm.Box(11, 2, 3, 4, offset: [1, 0, 0]);
        var shaftAsm = new AsmBuilder();
        shaftAsm.Cylinder(21, 0.5, 2);
        var root = f3d.AddComponent("台座");
        var shaft = f3d.AddComponent("回転軸");
        f3d.AddShape(root, "BREP.base.smbh", baseAsm.Build(unit: 1), (11, "Prism-Teal"));
        f3d.AddShape(shaft, "BREP.shaft.smbh", shaftAsm.Build(unit: 1), (21, null));
        f3d.AddChildren(root, shaft, shaft);
        f3d.SetRoot(root);
        f3d.AddAppearance("Prism-Teal", 0.125, 0.5, 0.75);
        return f3d;
    }

    [Fact]
    public void Components_names_and_colors_are_assembled()
    {
        using var dir = new TempDir();
        var reader = FusionReader.Open(Assembly().Save(dir.Combine("part.f3d")));
        var step = WriteStep(reader);
        // 同じ部品を 2 回置いても、形は 1 回だけ書く。単位は、ファイルの先頭の値によらず cm
        Assert.Equal(2, Count(step, "PRODUCT"));
        Assert.Contains("CARTESIAN_POINT('',(20.,30.,40.))", step);
        var model = reader.Assemble(Shapes(step), CancellationToken.None);
        Assert.Equal(ModelFormat.Fusion, model.Format);
        Assert.Equal(UpAxis.Z, model.DefaultUp);
        Assert.False(model.UnitsAssumed);
        Assert.Empty(model.Notes);
        Assert.Equal(["台座", "回転軸", "回転軸"], model.Parts.Select(p => p.Name));
        Assert.Equal(new ModelColor(0.125f, 0.5f, 0.75f), model.Parts[0].Color);
        Assert.Null(model.Parts[1].Color);
        // ボディの置き場所（x に 1 cm）
        Assert.Equal([10f, 0f, 0f], model.Parts[0].Positions[..3]);
        Assert.Equal([0f, 0f, 0f], model.Parts[1].Positions[..3]);
    }

    [Fact]
    public void Unknown_design_data_still_shows_the_shapes_with_a_note()
    {
        using var dir = new TempDir();
        var reader = FusionReader.Open(Assembly(brokenMeta: [1, 2, 3]).Save(dir.Combine("part.f3d")));
        var model = reader.Assemble(Shapes(WriteStep(reader)), CancellationToken.None);
        Assert.Equal(2, model.Parts.Count);
        Assert.Contains("設計データを読めない", Assert.Single(model.Notes));
    }

    [Fact]
    public void Files_without_a_solid_are_reported()
    {
        using var dir = new TempDir();
        var text = dir.Combine("text.f3d");
        File.WriteAllText(text, "zip ではない");
        Assert.Throws<ModelLoadException>(() => FusionReader.Open(text));
        var empty = new FusionBuilder();
        empty.SetRoot(empty.AddComponent("空"));
        Assert.Throws<ModelLoadException>(() => FusionReader.Open(empty.Save(dir.Combine("empty.f3d"))));
    }

    /// <summary>本物の変換プログラムを通し、寸法と体積が合うか（MIRUDOCK_STEP2MESH に exe のパスを入れたときだけ）。</summary>
    [Fact]
    public async Task Real_converter_gives_the_right_size_and_volume()
    {
        if (Environment.GetEnvironmentVariable("MIRUDOCK_STEP2MESH") is not { Length: > 0 } exe) return;
        using var dir = new TempDir();
        var path = Assembly().Save(dir.Combine("part.f3d"));
        var fusion = FusionReader.Open(path);
        var step = dir.Combine("part.step");
        using (var s = File.Create(step)) fusion.WriteStep(s, CancellationToken.None);
        var (mesh, _) = await new StepConverter(exe, new ModelCache(dir.Combine("cache"))).ConvertAsync(step, null, CancellationToken.None);
        var model = fusion.Assemble(FdMeshReader.Read(mesh, ModelFormat.Fusion), CancellationToken.None);
        Assert.Equal(["台座", "回転軸"], model.Parts.Select(p => p.Name).Distinct());
        Assert.Equal(20.0 * 30 * 40, Volume(model.Parts.Where(p => p.Name == "台座")), 0.01);
        // 円は多角形になるので、少し小さい（外へは出ない）
        var shaft = Volume(model.Parts.Where(p => p.Name == "回転軸")) / 2;
        Assert.InRange(shaft, Math.PI * 25 * 20 * 0.97, Math.PI * 25 * 20);
        var loaded = await ModelLoader.LoadAsync(path, new StepConverter(exe, new ModelCache(dir.Combine("cache"))), null, CancellationToken.None);
        // 箱は x 10〜30・y 0〜30・z 0〜40、軸は x・y −5〜5
        Assert.Equal(35, loaded.Mesh.Bounds.Size.X, 0.01);
        Assert.Equal(35, loaded.Mesh.Bounds.Size.Y, 0.2);
        Assert.Equal(40, loaded.Mesh.Bounds.Size.Z, 0.01);
    }

    /// <summary>外向きの閉じた面なら正の体積になる（面の向きが違えば合わない）。</summary>
    private static double Volume(IEnumerable<ModelPart> parts)
    {
        var sum = 0.0;
        foreach (var p in parts)
        {
            Vec3 At(int i) => new(p.Positions[i * 3], p.Positions[i * 3 + 1], p.Positions[i * 3 + 2]);
            for (var i = 0; i < p.Indices.Length; i += 3) sum += At(p.Indices[i]).Dot(At(p.Indices[i + 1]).Cross(At(p.Indices[i + 2]))) / 6;
        }
        return sum;
    }
}
