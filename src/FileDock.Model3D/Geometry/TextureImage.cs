namespace FileDock.Model3D.Geometry;

/// <summary>画素にした画像（BGRA、左上から）と、縦横を半分ずつにした小さな版。遠くや斜めの面で、ちらつかないように小さな版から色を取る。</summary>
public sealed class TextureImage
{
    private readonly uint[][] _levels;

    public TextureImage(int width, int height, uint[] pixels)
    {
        if (width <= 0 || height <= 0 || pixels.Length != width * height) throw new ArgumentException("画素の数が大きさと合わない", nameof(pixels));
        Width = width;
        Height = height;
        var levels = new List<uint[]> { pixels };
        int w = width, h = height;
        while (w > 1 || h > 1)
        {
            levels.Add(Half(levels[^1], w, h));
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        _levels = [.. levels];
        foreach (var p in pixels)
        {
            if (p >> 24 >= 250) continue;
            HasAlpha = true;
            break;
        }
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>透けた所がある（葉・髪・金網など）。</summary>
    public bool HasAlpha { get; }

    public int LevelCount => _levels.Length;

    public uint[] Level(int level) => _levels[level];

    public int WidthOf(int level) => Math.Max(1, Width >> level);

    public int HeightOf(int level) => Math.Max(1, Height >> level);

    private static uint[] Half(uint[] source, int w, int h)
    {
        int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
        var result = new uint[nw * nh];
        for (var y = 0; y < nh; y++)
        {
            int y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
            for (var x = 0; x < nw; x++)
            {
                int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1);
                uint p0 = source[y0 * w + x0], p1 = source[y0 * w + x1], p2 = source[y1 * w + x0], p3 = source[y1 * w + x1];
                // 透けた画素の色（黒いことが多い）が縁ににじまないように、不透明さで重みを付ける
                uint a0 = p0 >> 24, a1 = p1 >> 24, a2 = p2 >> 24, a3 = p3 >> 24;
                var sum = a0 + a1 + a2 + a3;
                if (sum == 0)
                {
                    result[y * nw + x] = p0 & 0x00FFFFFF;
                    continue;
                }
                uint Mix(int shift) => (((p0 >> shift) & 0xFF) * a0 + ((p1 >> shift) & 0xFF) * a1 + ((p2 >> shift) & 0xFF) * a2 + ((p3 >> shift) & 0xFF) * a3 + sum / 2) / sum;
                result[y * nw + x] = ((sum + 2) / 4 << 24) | (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
            }
        }
        return result;
    }
}
