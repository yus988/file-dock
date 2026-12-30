using System.Numerics;
using System.Runtime.CompilerServices;
using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.Rendering;

/// <summary>描画の見た目の設定。色は 0〜1。</summary>
public sealed record RenderStyle
{
    public bool ShowEdges { get; init; } = true;
    public Vector3 BackgroundTop { get; init; } = new(0.96f, 0.97f, 0.98f);
    public Vector3 BackgroundBottom { get; init; } = new(0.84f, 0.87f, 0.91f);
    public Vector3 EdgeColor { get; init; } = new(0.12f, 0.14f, 0.18f);
    public float EdgeOpacity { get; init; } = 0.78f;

    public static RenderStyle Light { get; } = new();

    public static RenderStyle Dark { get; } = new()
    {
        BackgroundTop = new(0.25f, 0.27f, 0.30f),
        BackgroundBottom = new(0.13f, 0.14f, 0.16f),
        EdgeColor = new(0.05f, 0.06f, 0.07f),
        EdgeOpacity = 0.85f,
    };
}

/// <summary>
/// CPU のソフトウェアのラスタライザ。uint の BGRA（不透明）に描く。
/// 頂点ごとに表と裏の 2 通りの明るさを求め（両面のライティング。裏面の除去はしない）、三角形の向きで選んで画面の上で補間する（グーロー）。
/// z バッファ。三角形は画面の横帯に振り分けて、帯ごとに並列に描く。輪郭の線は深度で隠れない所だけ重ねる。
/// supersample = 2 なら縦横 2 倍で描いて縮める（ギザギザを抑える）。インスタンスは作業領域を使い回すので、同時に 1 つの描画だけに使う。
/// </summary>
public sealed class SoftwareRasterizer
{
    private const int BandHeight = 16;
    private const int ChunkCount = 96;

    // 光（カメラの空間。x 右・y 上・z 手前）
    private static readonly Vector3 KeyLight = Vector3.Normalize(new Vector3(-0.35f, 0.45f, 0.82f));
    private static readonly Vector3 FillLight = Vector3.Normalize(new Vector3(0.6f, -0.3f, 0.45f));
    private static readonly Vector3 KeyHalf = Vector3.Normalize(KeyLight + Vector3.UnitZ);
    private const float Ambient = 0.30f;
    private const float KeyDiffuse = 0.62f;
    private const float FillDiffuse = 0.20f;
    private const float Specular = 0.16f;

    private float[] _sx = [], _sy = [], _sz = [];
    private float[] _fr = [], _fg = [], _fb = [], _br = [], _bg = [], _bb = [];
    private bool[] _valid = [];
    private int[] _triBands = [];
    private int[] _chunkCounts = [];
    private int[] _bandStart = [];
    private int[] _bandTris = [];
    private uint[] _color = [];
    private float[] _depth = [];

    /// <summary>描いた三角形の振り分けの合計（確認用）。</summary>
    public long LastBinnedTriangles { get; private set; }

    public void Render(RenderMesh? mesh, CameraState camera, int width, int height, int supersample, RenderStyle style, uint[] output)
    {
        if (width <= 0 || height <= 0) return;
        if (output.Length < width * height) throw new ArgumentException("output が小さい", nameof(output));
        var ss = Math.Clamp(supersample, 1, 3);
        int W = width * ss, H = height * ss;
        var color = ss == 1 ? output : Ensure(ref _color, W * H);
        var depth = Ensure(ref _depth, W * H);

        FillBackground(color, depth, W, H, style);
        if (mesh is not null && mesh.TriangleCount > 0)
        {
            TransformVertices(mesh, camera, W, H);
            RasterizeTriangles(mesh, color, depth, W, H);
            if (style.ShowEdges && mesh.EdgeCount > 0) DrawEdges(mesh, camera, color, depth, W, H, ss, style);
        }
        if (ss > 1) Downsample(color, W, output, width, height, ss);
    }

    private static T[] Ensure<T>(ref T[] array, int length)
    {
        if (array.Length < length) array = new T[length];
        return array;
    }

    private static void FillBackground(uint[] color, float[] depth, int W, int H, RenderStyle style)
    {
        Parallel.For(0, H, y =>
        {
            var t = H <= 1 ? 0f : y / (float)(H - 1);
            var c = Vector3.Lerp(style.BackgroundTop, style.BackgroundBottom, t);
            var packed = Pack(c.X, c.Y, c.Z);
            var row = y * W;
            color.AsSpan(row, W).Fill(packed);
            depth.AsSpan(row, W).Fill(float.MinValue);
        });
    }

    private void TransformVertices(RenderMesh mesh, CameraState camera, int W, int H)
    {
        var n = mesh.VertexCount;
        Ensure(ref _sx, n);
        Ensure(ref _sy, n);
        Ensure(ref _sz, n);
        Ensure(ref _fr, n);
        Ensure(ref _fg, n);
        Ensure(ref _fb, n);
        Ensure(ref _br, n);
        Ensure(ref _bg, n);
        Ensure(ref _bb, n);
        Ensure(ref _valid, n);
        var (right, up, back) = camera.Basis;
        var eye = camera.Eye;
        var perspective = camera.Perspective;
        var halfH = camera.HalfHeightAtTarget;
        var k = H / 2f / (perspective ? MathF.Tan(camera.FieldOfViewDegrees * MathF.PI / 360f) : halfH);
        var near = camera.Distance * 1e-3f;
        float cx = W / 2f, cy = H / 2f;
        var X = mesh.X; var Y = mesh.Y; var Z = mesh.Z;
        var NX = mesh.NX; var NY = mesh.NY; var NZ = mesh.NZ;
        var R = mesh.R; var G = mesh.G; var B = mesh.B;
        float[] sx = _sx, sy = _sy, sz = _sz, fr = _fr, fg = _fg, fb = _fb, br = _br, bg = _bg, bb = _bb;
        var valid = _valid;
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, n, 8192), range =>
        {
            for (var i = range.Item1; i < range.Item2; i++)
            {
                var px = X[i] - eye.X;
                var py = Y[i] - eye.Y;
                var pz = Z[i] - eye.Z;
                var vx = px * right.X + py * right.Y + pz * right.Z;
                var vy = px * up.X + py * up.Y + pz * up.Z;
                var d = -(px * back.X + py * back.Y + pz * back.Z);
                if (perspective)
                {
                    if (d <= near)
                    {
                        valid[i] = false;
                        continue;
                    }
                    var inv = 1f / d;
                    sx[i] = cx + vx * k * inv;
                    sy[i] = cy - vy * k * inv;
                    sz[i] = inv;
                }
                else
                {
                    sx[i] = cx + vx * k;
                    sy[i] = cy - vy * k;
                    sz[i] = -d;
                }
                valid[i] = true;

                var nx = NX[i]; var ny = NY[i]; var nz = NZ[i];
                var cnx = nx * right.X + ny * right.Y + nz * right.Z;
                var cny = nx * up.X + ny * up.Y + nz * up.Z;
                var cnz = nx * back.X + ny * back.Y + nz * back.Z;
                Shade(cnx, cny, cnz, out var lf, out var sf);
                Shade(-cnx, -cny, -cnz, out var lb, out var sb);
                fr[i] = R[i] * lf + sf; fg[i] = G[i] * lf + sf; fb[i] = B[i] * lf + sf;
                br[i] = R[i] * lb + sb; bg[i] = G[i] * lb + sb; bb[i] = B[i] * lb + sb;
            }
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Shade(float nx, float ny, float nz, out float light, out float specular)
    {
        var kd = MathF.Max(0, nx * KeyLight.X + ny * KeyLight.Y + nz * KeyLight.Z);
        var fd = MathF.Max(0, nx * FillLight.X + ny * FillLight.Y + nz * FillLight.Z);
        light = Ambient + KeyDiffuse * kd + FillDiffuse * fd;
        var h = MathF.Max(0, nx * KeyHalf.X + ny * KeyHalf.Y + nz * KeyHalf.Z);
        var h2 = h * h; var h4 = h2 * h2; var h8 = h4 * h4; var h16 = h8 * h8;
        specular = Specular * h16 * h16;
    }

    private void RasterizeTriangles(RenderMesh mesh, uint[] color, float[] depth, int W, int H)
    {
        var nt = mesh.TriangleCount;
        var bands = (H + BandHeight - 1) / BandHeight;
        var triBands = Ensure(ref _triBands, nt);
        var chunkCounts = Ensure(ref _chunkCounts, ChunkCount * bands);
        Array.Clear(chunkCounts, 0, ChunkCount * bands);
        var idx = mesh.Indices;
        float[] sx = _sx, sy = _sy;
        var valid = _valid;
        var chunkSize = (nt + ChunkCount - 1) / ChunkCount;

        // 1. 三角形ごとに、かかる帯の範囲を求めて数える（画面の外・裏の頂点を含むもの・面積 0 は捨てる）
        Parallel.For(0, ChunkCount, c =>
        {
            var start = c * chunkSize;
            var end = Math.Min(nt, start + chunkSize);
            var counts = chunkCounts.AsSpan(c * bands, bands);
            for (var t = start; t < end; t++)
            {
                int a = idx[t * 3], b = idx[t * 3 + 1], d = idx[t * 3 + 2];
                if (!valid[a] || !valid[b] || !valid[d])
                {
                    triBands[t] = -1;
                    continue;
                }
                float x0 = sx[a], x1 = sx[b], x2 = sx[d];
                float y0 = sy[a], y1 = sy[b], y2 = sy[d];
                var minX = MathF.Min(x0, MathF.Min(x1, x2));
                var maxX = MathF.Max(x0, MathF.Max(x1, x2));
                var minY = MathF.Min(y0, MathF.Min(y1, y2));
                var maxY = MathF.Max(y0, MathF.Max(y1, y2));
                // 画素の中心（+0.5）を 1 つも含まないものは捨てる
                var ix0 = (int)MathF.Ceiling(minX - 0.5f);
                var ix1 = (int)MathF.Floor(maxX - 0.5f);
                var iy0 = (int)MathF.Ceiling(minY - 0.5f);
                var iy1 = (int)MathF.Floor(maxY - 0.5f);
                if (ix1 < ix0 || iy1 < iy0 || ix1 < 0 || iy1 < 0 || ix0 >= W || iy0 >= H)
                {
                    triBands[t] = -1;
                    continue;
                }
                var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
                if (area == 0 || !float.IsFinite(area))
                {
                    triBands[t] = -1;
                    continue;
                }
                var b0 = Math.Max(iy0, 0) / BandHeight;
                var b1 = Math.Min(iy1, H - 1) / BandHeight;
                triBands[t] = (b0 << 16) | b1;
                for (var band = b0; band <= b1; band++) counts[band]++;
            }
        });

        // 2. 帯ごとの並びの位置を決めて振り分ける
        var bandStart = Ensure(ref _bandStart, bands + 1);
        var offsets = new int[ChunkCount * bands];
        var total = 0;
        for (var band = 0; band < bands; band++)
        {
            bandStart[band] = total;
            for (var c = 0; c < ChunkCount; c++)
            {
                offsets[c * bands + band] = total;
                total += chunkCounts[c * bands + band];
            }
        }
        bandStart[bands] = total;
        LastBinnedTriangles = total;
        var bandTris = Ensure(ref _bandTris, total);
        Parallel.For(0, ChunkCount, c =>
        {
            var start = c * chunkSize;
            var end = Math.Min(nt, start + chunkSize);
            var off = offsets.AsSpan(c * bands, bands);
            for (var t = start; t < end; t++)
            {
                var tb = triBands[t];
                if (tb < 0) continue;
                for (var band = tb >> 16; band <= (tb & 0xFFFF); band++) bandTris[off[band]++] = t;
            }
        });

        // 3. 帯ごとに描く
        Parallel.For(0, bands, band =>
        {
            var y0 = band * BandHeight;
            var y1 = Math.Min(H, y0 + BandHeight);
            for (var i = bandStart[band]; i < bandStart[band + 1]; i++)
            {
                var t = bandTris[i];
                if (mesh.TriangleTextures is { } tt && tt[t] >= 0) RasterizeTextured(mesh, t, mesh.Textures[tt[t]], color, depth, W, y0, y1);
                else RasterizeTriangle(t, idx, color, depth, W, y0, y1);
            }
        });
    }

    /// <summary>
    /// 画像を貼った三角形。画像の位置は奥行きで割って補間する（透視で歪まないように）。画像の細かさは、三角形ごとに画面での大きさに合う版を選ぶ。
    /// 透けた画素（不透明さが半分より下）は描かない。
    /// </summary>
    private void RasterizeTextured(RenderMesh mesh, int t, TextureImage image, uint[] color, float[] depth, int W, int bandY0, int bandY1)
    {
        var idx = mesh.Indices;
        int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2];
        float x0 = _sx[a], y0 = _sy[a], z0 = _sz[a];
        float x1 = _sx[b], y1 = _sy[b], z1 = _sz[b];
        float x2 = _sx[c], y2 = _sy[c], z2 = _sz[c];
        var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
        var front = area < 0;
        float[] cr = front ? _fr : _br, cg = front ? _fg : _bg, cb = front ? _fb : _bb;
        float r0 = cr[a], g0 = cg[a], b0 = cb[a];
        float r1 = cr[b], g1 = cg[b], b1 = cb[b];
        float r2 = cr[c], g2 = cg[c], b2 = cb[c];
        var inv = 1f / area;
        var minX = Math.Max(0, (int)MathF.Ceiling(MathF.Min(x0, MathF.Min(x1, x2)) - 0.5f));
        var maxX = Math.Min(W - 1, (int)MathF.Floor(MathF.Max(x0, MathF.Max(x1, x2)) - 0.5f));
        var minY = Math.Max(bandY0, (int)MathF.Ceiling(MathF.Min(y0, MathF.Min(y1, y2)) - 0.5f));
        var maxY = Math.Min(bandY1 - 1, (int)MathF.Floor(MathF.Max(y0, MathF.Max(y1, y2)) - 0.5f));
        if (minX > maxX || minY > maxY) return;

        float u0 = mesh.U![a], v0 = mesh.V![a], u1 = mesh.U[b], v1 = mesh.V[b], u2 = mesh.U[c], v2 = mesh.V[c];
        var texels = MathF.Abs((u1 - u0) * (v2 - v0) - (u2 - u0) * (v1 - v0)) * image.Width * image.Height;
        var level = texels > 0 ? (int)(0.5f * MathF.Log2(texels / MathF.Max(MathF.Abs(area), 1e-6f)) + 0.3f) : 0;
        level = Math.Clamp(level, 0, image.LevelCount - 1);
        var pixels = image.Level(level);
        int tw = image.WidthOf(level), th = image.HeightOf(level);
        // 平行投影の深度（-距離）は割る数に使えないので、そのまま補間する
        var perspective = z0 > 0 && z1 > 0 && z2 > 0;
        if (perspective)
        {
            u0 *= z0; v0 *= z0;
            u1 *= z1; v1 *= z1;
            u2 *= z2; v2 *= z2;
        }
        var alphaTest = image.HasAlpha;

        var a0 = (y1 - y2) * inv;
        var a1 = (y2 - y0) * inv;
        var px = minX + 0.5f;
        for (var y = minY; y <= maxY; y++)
        {
            var py = y + 0.5f;
            var w0 = ((x2 - x1) * (py - y1) - (y2 - y1) * (px - x1)) * inv;
            var w1 = ((x0 - x2) * (py - y2) - (y0 - y2) * (px - x2)) * inv;
            var row = y * W;
            var started = false;
            for (var x = minX; x <= maxX; x++, w0 += a0, w1 += a1)
            {
                var w2 = 1f - w0 - w1;
                if (w0 < 0 || w1 < 0 || w2 < 0)
                {
                    if (started) break;
                    continue;
                }
                started = true;
                var z = w0 * z0 + w1 * z1 + w2 * z2;
                var i = row + x;
                if (z <= depth[i]) continue;
                var u = w0 * u0 + w1 * u1 + w2 * u2;
                var v = w0 * v0 + w1 * v1 + w2 * v2;
                if (perspective)
                {
                    var d = 1f / z;
                    u *= d;
                    v *= d;
                }
                Sample(pixels, tw, th, u, v, out var tr, out var tg, out var tb, out var ta);
                if (alphaTest && ta < 0.5f) continue;
                depth[i] = z;
                color[i] = Pack(tr * (w0 * r0 + w1 * r1 + w2 * r2), tg * (w0 * g0 + w1 * g1 + w2 * g2), tb * (w0 * b0 + w1 * b1 + w2 * b2));
            }
        }
    }

    /// <summary>画像の色を、まわりの 4 画素をなめらかにつないで取る（範囲の外は繰り返す）。値は 0〜1。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sample(uint[] pixels, int w, int h, float u, float v, out float r, out float g, out float b, out float a)
    {
        u -= MathF.Floor(u);
        v -= MathF.Floor(v);
        var x = u * w - 0.5f;
        var y = (1f - v) * h - 0.5f;
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        int xa = xi < 0 ? w - 1 : Math.Min(xi, w - 1), xb = xi + 1 >= w ? 0 : xi + 1;
        int ya = yi < 0 ? h - 1 : Math.Min(yi, h - 1), yb = yi + 1 >= h ? 0 : yi + 1;
        uint p0 = pixels[ya * w + xa], p1 = pixels[ya * w + xb], p2 = pixels[yb * w + xa], p3 = pixels[yb * w + xb];
        float w3 = fx * fy, w2 = fy - w3, w1 = fx - w3, w0 = 1 - fx - w2;
        const float k = 1f / 255f;
        r = (((p0 >> 16) & 0xFF) * w0 + ((p1 >> 16) & 0xFF) * w1 + ((p2 >> 16) & 0xFF) * w2 + ((p3 >> 16) & 0xFF) * w3) * k;
        g = (((p0 >> 8) & 0xFF) * w0 + ((p1 >> 8) & 0xFF) * w1 + ((p2 >> 8) & 0xFF) * w2 + ((p3 >> 8) & 0xFF) * w3) * k;
        b = ((p0 & 0xFF) * w0 + (p1 & 0xFF) * w1 + (p2 & 0xFF) * w2 + (p3 & 0xFF) * w3) * k;
        a = ((p0 >> 24) * w0 + (p1 >> 24) * w1 + (p2 >> 24) * w2 + (p3 >> 24) * w3) * k;
    }

    private void RasterizeTriangle(int t, int[] idx, uint[] color, float[] depth, int W, int bandY0, int bandY1)
    {
        int a = idx[t * 3], b = idx[t * 3 + 1], c = idx[t * 3 + 2];
        float x0 = _sx[a], y0 = _sy[a], z0 = _sz[a];
        float x1 = _sx[b], y1 = _sy[b], z1 = _sz[b];
        float x2 = _sx[c], y2 = _sy[c], z2 = _sz[c];
        var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
        // 画面は y が下向きなので、表（反時計回り）の三角形は面積が負になる
        var front = area < 0;
        float[] cr, cg, cb;
        if (front)
        {
            cr = _fr; cg = _fg; cb = _fb;
        }
        else
        {
            cr = _br; cg = _bg; cb = _bb;
        }
        float r0 = cr[a], g0 = cg[a], b0 = cb[a];
        float r1 = cr[b], g1 = cg[b], b1 = cb[b];
        float r2 = cr[c], g2 = cg[c], b2 = cb[c];
        var inv = 1f / area;

        var minX = Math.Max(0, (int)MathF.Ceiling(MathF.Min(x0, MathF.Min(x1, x2)) - 0.5f));
        var maxX = Math.Min(W - 1, (int)MathF.Floor(MathF.Max(x0, MathF.Max(x1, x2)) - 0.5f));
        var minY = Math.Max(bandY0, (int)MathF.Ceiling(MathF.Min(y0, MathF.Min(y1, y2)) - 0.5f));
        var maxY = Math.Min(bandY1 - 1, (int)MathF.Floor(MathF.Max(y0, MathF.Max(y1, y2)) - 0.5f));
        if (minX > maxX || minY > maxY) return;

        // 重心座標（画素の中心で）。w0 は頂点 a の重み: 辺 b→c の関数 / 面積
        var a0 = (y1 - y2) * inv;
        var a1 = (y2 - y0) * inv;
        var px = minX + 0.5f;
        for (var y = minY; y <= maxY; y++)
        {
            var py = y + 0.5f;
            var w0 = ((x2 - x1) * (py - y1) - (y2 - y1) * (px - x1)) * inv;
            var w1 = ((x0 - x2) * (py - y2) - (y0 - y2) * (px - x2)) * inv;
            // w0 は (x - x1) が 1 増えると -(y2 - y1) * inv = a0 だけ変わる
            var row = y * W;
            var started = false;
            for (var x = minX; x <= maxX; x++, w0 += a0, w1 += a1)
            {
                var w2 = 1f - w0 - w1;
                if (w0 < 0 || w1 < 0 || w2 < 0)
                {
                    // 行の中で三角形を抜けたら残りは外
                    if (started) break;
                    continue;
                }
                started = true;
                var z = w0 * z0 + w1 * z1 + w2 * z2;
                var i = row + x;
                if (z <= depth[i]) continue;
                depth[i] = z;
                color[i] = Pack(w0 * r0 + w1 * r1 + w2 * r2, w0 * g0 + w1 * g1 + w2 * g2, w0 * b0 + w1 * b1 + w2 * b2);
            }
        }
    }

    private void DrawEdges(RenderMesh mesh, CameraState camera, uint[] color, float[] depth, int W, int H, int ss, RenderStyle style)
    {
        var edges = mesh.Edges;
        var ne = mesh.EdgeCount;
        var bands = (H + BandHeight - 1) / BandHeight;
        var thickness = ss >= 2 ? 2 : 1;
        var perspective = camera.Perspective;
        // 線を面より少し手前とみなす量（自分の面で隠れないように）
        var relBias = 0.004f;
        var absBias = camera.Distance * 0.004f;
        var ec = style.EdgeColor;
        var alpha = style.EdgeOpacity;
        float[] sx = _sx, sy = _sy, sz = _sz;
        var valid = _valid;
        Parallel.For(0, bands, band =>
        {
            var by0 = band * BandHeight;
            var by1 = Math.Min(H, by0 + BandHeight);
            for (var e = 0; e < ne; e++)
            {
                int a = edges[e * 2], b = edges[e * 2 + 1];
                if (!valid[a] || !valid[b]) continue;
                float xa = sx[a], ya = sy[a], xb = sx[b], yb = sy[b];
                if (MathF.Max(ya, yb) < by0 - thickness || MathF.Min(ya, yb) > by1 + thickness) continue;
                float za = sz[a], zb = sz[b];
                var dx = xb - xa;
                var dy = yb - ya;
                var steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(dx), MathF.Abs(dy)));
                if (steps <= 0) steps = 1;
                if (steps > 100_000) continue;
                var s0 = 0;
                var s1 = steps;
                if (MathF.Abs(dy) > 1e-6f)
                {
                    // 帯にかかる区間だけ
                    var ta = (by0 - thickness - ya) / dy;
                    var tb = (by1 + thickness - ya) / dy;
                    if (ta > tb) (ta, tb) = (tb, ta);
                    s0 = Math.Max(0, (int)MathF.Floor(ta * steps));
                    s1 = Math.Min(steps, (int)MathF.Ceiling(tb * steps));
                }
                for (var s = s0; s <= s1; s++)
                {
                    var t = s / (float)steps;
                    var x = (int)MathF.Floor(xa + dx * t);
                    var y = (int)MathF.Floor(ya + dy * t);
                    var z = za + (zb - za) * t;
                    var zTest = perspective ? z * (1 + relBias) : z + absBias;
                    for (var oy = 0; oy < thickness; oy++)
                    {
                        var yy = y + oy;
                        if (yy < by0 || yy >= by1) continue;
                        for (var ox = 0; ox < thickness; ox++)
                        {
                            var xx = x + ox;
                            if ((uint)xx >= (uint)W) continue;
                            var i = yy * W + xx;
                            if (zTest < depth[i]) continue;
                            color[i] = Blend(color[i], ec, alpha);
                        }
                    }
                }
            }
        });
    }

    private static void Downsample(uint[] src, int srcW, uint[] dst, int width, int height, int ss)
    {
        var n = ss * ss;
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                uint r = 0, g = 0, b = 0;
                for (var oy = 0; oy < ss; oy++)
                {
                    var row = (y * ss + oy) * srcW + x * ss;
                    for (var ox = 0; ox < ss; ox++)
                    {
                        var p = src[row + ox];
                        r += (p >> 16) & 0xFF;
                        g += (p >> 8) & 0xFF;
                        b += p & 0xFF;
                    }
                }
                dst[y * width + x] = 0xFF000000u | ((uint)(r / n) << 16) | ((uint)(g / n) << 8) | (uint)(b / n);
            }
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pack(float r, float g, float b)
    {
        var ri = (uint)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
        var gi = (uint)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
        var bi = (uint)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
        return 0xFF000000u | (ri << 16) | (gi << 8) | bi;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Blend(uint dst, Vector3 c, float alpha)
    {
        var r = ((dst >> 16) & 0xFF) / 255f;
        var g = ((dst >> 8) & 0xFF) / 255f;
        var b = (dst & 0xFF) / 255f;
        return Pack(r + (c.X - r) * alpha, g + (c.Y - g) * alpha, b + (c.Z - b) * alpha);
    }
}
