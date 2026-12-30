using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiruDock.Model3D.Geometry;
using MiruDock.Model3D.IO;
using MiruDock.Model3D.Rendering;

namespace MiruDock.Model3D.Tests;

/// <summary>材質・画像・角ごとの法線を持つ部品（FBX・Blender）の組み立てと描画。</summary>
public class TextureTests
{
    private const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF, White = 0xFFFFFFFF, Clear = 0x00000000;

    /// <summary>左上 赤・右上 緑・左下 青・右下 白の画像（1 色が 32 画素四方）。</summary>
    private static TextureImage FourColors(uint bottomRight = White)
    {
        var p = new uint[64 * 64];
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++) p[y * 64 + x] = y < 32 ? (x < 32 ? Red : Green) : x < 32 ? Blue : bottomRight;
        }
        return new TextureImage(64, 64, p);
    }

    /// <summary>正面（-Y の側）から見る 1 辺 2 の四角。u は右、v は上へ増える。</summary>
    private static ModelPart Quad(ModelMaterial material) => new("板",
        [-1, 0, -1, 1, 0, -1, 1, 0, 1, -1, 0, 1], [0, 1, 2, 0, 2, 3], null)
    {
        CornerTexCoords = [0, 0, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1],
        TriangleMaterials = [0, 0],
        Materials = [material],
    };

    private static uint[] Render(RenderMesh mesh, bool perspective, int size = 64)
    {
        var camera = (CameraState.Default(UpAxis.Z) with { Perspective = perspective }).WithPreset(ViewPreset.Front).Fit(mesh, 1);
        var buffer = new uint[size * size];
        new SoftwareRasterizer().Render(mesh, camera, size, size, 1, RenderStyle.Light with { ShowEdges = false }, buffer);
        return buffer;
    }

    private static (int R, int G, int B) Rgb(uint c) => ((int)(c >> 16 & 255), (int)(c >> 8 & 255), (int)(c & 255));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Texture_is_drawn_the_right_way_up(bool perspective)
    {
        var texture = new ModelTexture("色", [0], null);
        var part = Quad(new ModelMaterial("m", new ModelColor(1, 1, 1), texture));
        var mesh = RenderMeshBuilder.Build([part], textures: new Dictionary<ModelTexture, TextureImage> { [texture] = FourColors() });
        var image = Render(mesh, perspective);
        var (r, g, b) = Rgb(image[24 * 64 + 24]);
        Assert.True(r > 150 && g < 60 && b < 60, $"左上 {r},{g},{b}");
        (r, g, b) = Rgb(image[24 * 64 + 40]);
        Assert.True(g > 150 && r < 60 && b < 60, $"右上 {r},{g},{b}");
        (r, g, b) = Rgb(image[40 * 64 + 24]);
        Assert.True(b > 150 && r < 60 && g < 60, $"左下 {r},{g},{b}");
        (r, g, b) = Rgb(image[40 * 64 + 40]);
        Assert.True(r > 150 && g > 150 && b > 150, $"右下 {r},{g},{b}");
    }

    [Fact]
    public void Transparent_texels_show_what_is_behind()
    {
        var texture = new ModelTexture("色", [0], null);
        var part = Quad(new ModelMaterial("m", new ModelColor(1, 1, 1), texture));
        var mesh = RenderMeshBuilder.Build([part], textures: new Dictionary<ModelTexture, TextureImage> { [texture] = FourColors(Clear) });
        var image = Render(mesh, true);
        // 右下は透けて、背景（明るい灰）が見える
        var (r, g, b) = Rgb(image[40 * 64 + 40]);
        Assert.True(r > 210 && b >= r, $"{r},{g},{b}");
        Assert.True(Rgb(image[24 * 64 + 24]).G < 60);
    }

    [Fact]
    public void Missing_texture_falls_back_to_the_material_color()
    {
        var part = Quad(new ModelMaterial("m", new ModelColor(0, 0, 1), new ModelTexture("無い", null, @"C:\no\such.png")));
        var decoded = TextureDecoder.DecodeAll([part], default, out var failed);
        Assert.Empty(decoded);
        Assert.Equal(1, failed);
        var (r, g, b) = Rgb(Render(RenderMeshBuilder.Build([part], textures: decoded), true)[32 * 64 + 32]);
        Assert.True(b > 150 && r < 60 && g < 60, $"{r},{g},{b}");
    }

    [Fact]
    public void Materials_split_colors_without_an_edge_line_between_them()
    {
        var part = new ModelPart("板", [-1, 0, -1, 1, 0, -1, 1, 0, 1, -1, 0, 1], [0, 1, 2, 0, 2, 3], null)
        {
            TriangleMaterials = [0, 1],
            Materials = [new ModelMaterial("赤", new ModelColor(1, 0, 0)), new ModelMaterial("青", new ModelColor(0, 0, 1))],
        };
        var mesh = RenderMeshBuilder.Build([part]);
        Assert.Equal(6, mesh.VertexCount);
        Assert.Equal(4, mesh.EdgeCount);
        var image = Render(mesh, true);
        Assert.True(Rgb(image[40 * 64 + 40]).R > 150);
        Assert.True(Rgb(image[24 * 64 + 24]).B > 150);
    }

    [Fact]
    public void Given_smooth_normals_remove_the_crease_line_and_hard_normals_keep_it()
    {
        // 90° に折れた 2 枚の三角形
        float[] positions = [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1];
        int[] indices = [0, 1, 2, 1, 0, 3];
        var s = MathF.Sqrt(0.5f);
        var smooth = new ModelPart("滑らか", positions, indices, null) { CornerNormals = [0, s, s, 0, s, s, 0, 0, 1, 0, s, s, 0, s, s, 0, 1, 0] };
        var hard = new ModelPart("角", positions, indices, null) { CornerNormals = [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 1, 0, 0, 1, 0, 0, 1, 0] };
        Assert.Equal(4, RenderMeshBuilder.Build([smooth]).EdgeCount);
        Assert.Equal(5, RenderMeshBuilder.Build([hard]).EdgeCount);
        var mesh = RenderMeshBuilder.Build([smooth]);
        Assert.Contains(Enumerable.Range(0, mesh.VertexCount), i => MathF.Abs(mesh.NY[i] - s) < 1e-4f && MathF.Abs(mesh.NZ[i] - s) < 1e-4f);
    }

    [Fact]
    public void Png_and_tga_decode_to_the_same_pixels()
    {
        uint[] pixels = [Red, Green, Blue, White, 0x80102030, 0xFF405060];
        var source = BitmapSource.Create(3, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 12);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var png = new MemoryStream();
        encoder.Save(png);
        var fromPng = TextureDecoder.Decode(new ModelTexture("png", png.ToArray(), null), 2048);
        Assert.NotNull(fromPng);
        Assert.Equal(pixels, fromPng.Level(0));

        // 左下から並ぶ 32 ビットの TGA。上の行は連長圧縮（2 画素同じ + そのまま 1 画素）
        byte[] header(byte type) => [0, 0, type, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 2, 0, 32, 8];
        static byte[] bytes(uint c) => [(byte)c, (byte)(c >> 8), (byte)(c >> 16), (byte)(c >> 24)];
        byte[] raw = [.. header(2), .. bytes(pixels[3]), .. bytes(pixels[4]), .. bytes(pixels[5]), .. bytes(pixels[0]), .. bytes(pixels[1]), .. bytes(pixels[2])];
        Assert.Equal(pixels, TextureDecoder.Decode(new ModelTexture("tga", raw, null), 2048)!.Level(0));
        byte[] packed = [.. header(10), 2, .. bytes(pixels[3]), .. bytes(pixels[4]), .. bytes(pixels[5]), 0x81, .. bytes(Red), 0, .. bytes(Blue)];
        Assert.Equal([Red, Red, Blue, White, 0x80102030, 0xFF405060], TextureDecoder.Decode(new ModelTexture("tga", packed, null), 2048)!.Level(0));
        Assert.Null(TextureDecoder.Decode(new ModelTexture("壊れ", [1, 2, 3, 4, 5], null), 2048));
        Assert.Null(TextureDecoder.Decode(new ModelTexture("切れ", raw[..20], null), 2048));
    }

    [Fact]
    public void Textures_are_looked_up_near_the_model_and_never_on_the_network()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Combine("textures"));
        File.WriteAllBytes(dir.Combine("textures", "wood.png"), [1]);
        File.WriteAllBytes(dir.Combine("model.png"), [1]);
        var model = dir.Combine("model.fbx");
        Assert.Equal(dir.Combine("textures", "wood.png"), TextureLocator.Find(model, @"D:\作業\素材\wood.png"));
        Assert.Equal(dir.Combine("textures", "wood.png"), TextureLocator.Find(model, @"\\server\share\wood.png"));
        Assert.Equal(dir.Combine("model.png"), TextureLocator.Find(model, null, "./model.png"));
        Assert.Null(TextureLocator.Find(model, @"\\localhost\c$\windows\win.ini", @"//localhost/c$/x.png", "nothing.png", ""));
        Assert.Null(TextureLocator.Find(model, @"\\?\C:\Windows\win.ini"));
    }

    [Fact]
    public void Small_levels_average_the_colors_and_ignore_transparent_ones()
    {
        var image = new TextureImage(2, 2, [Red, Clear, Red, Clear]);
        Assert.True(image.HasAlpha);
        Assert.Equal(2, image.LevelCount);
        var top = image.Level(1)[0];
        Assert.Equal((255, 0, 0), Rgb(top));
        Assert.InRange(top >> 24, 127u, 128u);
    }
}
