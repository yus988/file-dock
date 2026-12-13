using System.Numerics;
using FileDock.Model3D.Geometry;
using FileDock.Model3D.Rendering;

namespace FileDock.Model3D.Tests;

public class RenderMeshBuilderTests
{
    private static RenderMesh Cube() =>
        RenderMeshBuilder.Build([new ModelPart("cube", TestModels.Flatten(TestModels.Cube()), TestModels.Sequence(36), null)]);

    [Fact]
    public void Weld_merges_identical_positions()
    {
        var (x, _, _, map) = RenderMeshBuilder.Weld(TestModels.Flatten(TestModels.Cube()));
        Assert.Equal(8, x.Length);
        Assert.Equal(36, map.Length);
        Assert.All(map, m => Assert.InRange(m, 0, 7));
    }

    [Fact]
    public void Weld_treats_negative_zero_as_zero()
    {
        var (x, _, _, _) = RenderMeshBuilder.Weld([0f, 1f, 2f, -0f, 1f, 2f]);
        Assert.Single(x);
    }

    [Fact]
    public void Cube_faces_are_flat_and_edges_are_the_twelve_creases()
    {
        var mesh = Cube();
        Assert.Equal(12, mesh.TriangleCount);
        // 角ごとに 3 つの面の法線（8 × 3）
        Assert.Equal(24, mesh.VertexCount);
        Assert.Equal(12, mesh.EdgeCount);
        for (var i = 0; i < mesh.VertexCount; i++)
        {
            var n = new Vector3(mesh.NX[i], mesh.NY[i], mesh.NZ[i]);
            Assert.Equal(1f, n.Length(), 3);
            // 軸に沿った単位ベクトル（平らな面）
            Assert.Equal(1f, MathF.Max(MathF.Abs(n.X), MathF.Max(MathF.Abs(n.Y), MathF.Abs(n.Z))), 3);
        }
        Assert.Equal(new Vector3(-1), mesh.Bounds.Min);
        Assert.Equal(new Vector3(1), mesh.Bounds.Max);
    }

    [Fact]
    public void Smooth_surface_shares_normals_and_has_no_edges()
    {
        // 細かい円柱の側面（隣の面の角度 7.5°）は滑らか。両端の縁は境界の辺
        const int seg = 48;
        var positions = new List<float>();
        var indices = new List<int>();
        for (var i = 0; i < seg; i++)
        {
            var a = 2 * MathF.PI * i / seg;
            positions.AddRange([MathF.Cos(a), MathF.Sin(a), 0, MathF.Cos(a), MathF.Sin(a), 1]);
        }
        for (var i = 0; i < seg; i++)
        {
            var j = (i + 1) % seg;
            indices.AddRange([2 * i, 2 * j, 2 * j + 1, 2 * i, 2 * j + 1, 2 * i + 1]);
        }
        var mesh = RenderMeshBuilder.Build([new ModelPart("c", positions.ToArray(), indices.ToArray(), null)]);
        Assert.Equal(seg * 2, mesh.VertexCount);
        Assert.Equal(seg * 2, mesh.EdgeCount);
    }

    [Fact]
    public void Triangles_collapsed_by_welding_are_dropped()
    {
        // 4 つ目の頂点は 2 つ目と同じ位置（溶接すると 2 つ目の三角形は線になる）
        float[] positions = [0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 0, 0];
        var mesh = RenderMeshBuilder.Build([new ModelPart("d", positions, [0, 1, 2, 0, 1, 3], null)]);
        Assert.Equal(1, mesh.TriangleCount);
    }

    [Fact]
    public void Part_colors_are_kept_per_vertex()
    {
        var red = new ModelColor(1, 0, 0);
        var mesh = RenderMeshBuilder.Build([
            new ModelPart("a", TestModels.Flatten(TestModels.Cube()), TestModels.Sequence(36), red),
            new ModelPart("b", TestModels.Flatten(TestModels.Cube()).Select(v => v + 5).ToArray(), TestModels.Sequence(36), null),
        ]);
        Assert.Equal(2, mesh.PartCount);
        Assert.Contains(mesh.R.Select((r, i) => (r, g: mesh.G[i])), c => c is { r: 1, g: 0 });
        Assert.Contains(mesh.R, r => Math.Abs(r - ModelColor.Default.R) < 1e-6);
    }
}

public class CameraTests
{
    [Theory]
    [InlineData(ViewPreset.Front, 0, -1, 0)]
    [InlineData(ViewPreset.Right, 1, 0, 0)]
    [InlineData(ViewPreset.Top, 0, 0, 1)]
    public void Presets_look_from_the_expected_side_with_z_up(ViewPreset preset, float x, float y, float z)
    {
        var camera = CameraState.Default(UpAxis.Z).WithPreset(preset);
        var back = camera.Basis.Back;
        Assert.Equal(x, back.X, 4);
        Assert.Equal(y, back.Y, 4);
        Assert.Equal(z, back.Z, 4);
    }

    [Fact]
    public void Y_up_front_looks_from_positive_z()
    {
        var back = CameraState.Default(UpAxis.Y).WithPreset(ViewPreset.Front).Basis.Back;
        Assert.Equal(1f, back.Z, 4);
        var up = CameraState.Default(UpAxis.Y).WithPreset(ViewPreset.Front).Basis.Up;
        Assert.Equal(1f, up.Y, 4);
    }

    [Fact]
    public void Orbit_keeps_elevation_within_poles()
    {
        var camera = CameraState.Default(UpAxis.Z).Orbit(0, 10_000);
        Assert.Equal(90f, camera.Elevation);
        camera = camera.Orbit(0, -100_000);
        Assert.Equal(-90f, camera.Elevation);
    }

    [Fact]
    public void Zoom_at_cursor_keeps_the_point_under_cursor()
    {
        var camera = CameraState.Default(UpAxis.Z) with { Target = Vector3.Zero, Distance = 10 };
        var before = camera.PointOnTargetPlane(600, 200, 800, 600);
        var zoomed = camera.ZoomAt(0.5, 600, 200, 800, 600, 0.01f);
        var after = zoomed.PointOnTargetPlane(600, 200, 800, 600);
        Assert.Equal(5f, zoomed.Distance, 3);
        Assert.True(Vector3.Distance(before, after) < 1e-3f);
    }

    [Fact]
    public void Fit_contains_all_vertices()
    {
        var mesh = RenderMeshBuilder.Build([new ModelPart("cube", TestModels.Flatten(TestModels.Cube(10)), TestModels.Sequence(36), null)]);
        foreach (var perspective in new[] { true, false })
        {
            var camera = (CameraState.Default(UpAxis.Z) with { Perspective = perspective }).Fit(mesh, 1.5);
            var (right, up, back) = camera.Basis;
            var tan = MathF.Tan(camera.FieldOfViewDegrees * MathF.PI / 360f);
            for (var i = 0; i < mesh.VertexCount; i++)
            {
                var p = new Vector3(mesh.X[i], mesh.Y[i], mesh.Z[i]) - camera.Target;
                var depth = perspective ? camera.Distance - Vector3.Dot(p, back) : camera.Distance;
                Assert.True(depth > 0);
                Assert.InRange(MathF.Abs(Vector3.Dot(p, up)) / depth, 0, tan);
                Assert.InRange(MathF.Abs(Vector3.Dot(p, right)) / depth, 0, tan * 1.5f);
            }
        }
    }
}

public class RasterizerTests
{
    private static uint[] Render(RenderMesh? mesh, CameraState camera, int w, int h, RenderStyle style)
    {
        var buffer = new uint[w * h];
        new SoftwareRasterizer().Render(mesh, camera, w, h, 1, style, buffer);
        return buffer;
    }

    [Fact]
    public void Empty_scene_draws_the_background_gradient()
    {
        var style = RenderStyle.Light;
        var buffer = Render(null, CameraState.Default(UpAxis.Z), 4, 64, style);
        Assert.NotEqual(buffer[0], buffer[63 * 4]);
        Assert.Equal(buffer[0], buffer[3]);
    }

    [Fact]
    public void Model_covers_the_center_and_not_the_corner()
    {
        var mesh = RenderMeshBuilder.Build([new ModelPart("cube", TestModels.Flatten(TestModels.Cube()), TestModels.Sequence(36), null)]);
        var camera = CameraState.Default(UpAxis.Z).WithPreset(ViewPreset.Front).Fit(mesh, 1);
        var style = RenderStyle.Light with { ShowEdges = false };
        var empty = Render(null, camera, 64, 64, style);
        var buffer = Render(mesh, camera, 64, 64, style);
        Assert.NotEqual(empty[32 * 64 + 32], buffer[32 * 64 + 32]);
        Assert.Equal(empty[1 * 64 + 1], buffer[1 * 64 + 1]);
    }

    [Fact]
    public void Nearer_face_wins_the_depth_test()
    {
        // 赤の四角（手前、y = -1）と青の四角（奥、y = +1）を前から見る。真ん中は赤
        float[] Quad(float y) => [-1, y, -1, 1, y, -1, 1, y, 1, -1, y, -1, 1, y, 1, -1, y, 1];
        var mesh = RenderMeshBuilder.Build([
            new ModelPart("far", Quad(1), TestModels.Sequence(6), new ModelColor(0, 0, 1)),
            new ModelPart("near", Quad(-1), TestModels.Sequence(6), new ModelColor(1, 0, 0)),
        ]);
        var camera = CameraState.Default(UpAxis.Z).WithPreset(ViewPreset.Front).Fit(mesh, 1);
        var buffer = Render(mesh, camera, 32, 32, RenderStyle.Light with { ShowEdges = false });
        var c = buffer[16 * 32 + 16];
        var r = (c >> 16) & 0xFF;
        var b = c & 0xFF;
        Assert.True(r > b, $"中央の色 {c:X8}");
    }
}
