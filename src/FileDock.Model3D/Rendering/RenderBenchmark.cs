using System.Diagnostics;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.Rendering;

/// <summary>描画の時間を測る（確認・キャプチャ用）。</summary>
public static class RenderBenchmark
{
    /// <summary>
    /// 方位角を少しずつ変えながら frames 回描き、1 コマの平均と最大（ms）を返す。最初の 1 回（作業領域の確保）は数えない。
    /// </summary>
    public static (double AverageMs, double MaxMs) Measure(RenderMesh mesh, CameraState camera, int width, int height, int supersample,
        RenderStyle style, int frames = 20)
    {
        var rasterizer = new SoftwareRasterizer();
        var output = new uint[width * height];
        rasterizer.Render(mesh, camera, width, height, supersample, style, output);
        double total = 0, max = 0;
        for (var i = 0; i < frames; i++)
        {
            var cam = camera with { Azimuth = camera.Azimuth + i * 3f };
            var sw = Stopwatch.StartNew();
            rasterizer.Render(mesh, cam, width, height, supersample, style, output);
            var ms = sw.Elapsed.TotalMilliseconds;
            total += ms;
            max = Math.Max(max, ms);
        }
        return (total / frames, max);
    }
}
