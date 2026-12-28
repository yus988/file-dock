namespace FileDock.Model3D.Geometry;

/// <summary>
/// 描画用のメッシュ（全部品をつないだもの）。頂点は溶接した後、折れ角で分けた法線ごとに 1 つ（平面は平らに、曲面は滑らかに）。
/// 配列は x・y・z ごとに分けて持つ（描画の頂点の処理を速くするため）。
/// </summary>
public sealed class RenderMesh
{
    internal RenderMesh(float[] x, float[] y, float[] z, float[] nx, float[] ny, float[] nz, float[] r, float[] g, float[] b,
        int[] indices, int[] edges, BoundingBox bounds, int partCount)
    {
        X = x;
        Y = y;
        Z = z;
        NX = nx;
        NY = ny;
        NZ = nz;
        R = r;
        G = g;
        B = b;
        Indices = indices;
        Edges = edges;
        Bounds = bounds;
        PartCount = partCount;
    }

    public float[] X { get; }
    public float[] Y { get; }
    public float[] Z { get; }
    public float[] NX { get; }
    public float[] NY { get; }
    public float[] NZ { get; }

    /// <summary>頂点ごとの部品の色（0〜1）。</summary>
    public float[] R { get; }
    public float[] G { get; }
    public float[] B { get; }

    /// <summary>三角形ごとに 3 つの頂点番号。</summary>
    public int[] Indices { get; }

    /// <summary>頂点ごとの画像の位置（左下が 0,0）。画像を貼る三角形が無ければ null。</summary>
    public float[]? U { get; init; }
    public float[]? V { get; init; }

    /// <summary>三角形ごとの Textures の番号（-1 は画像なし）。</summary>
    public int[]? TriangleTextures { get; init; }

    public IReadOnlyList<TextureImage> Textures { get; init; } = [];

    /// <summary>輪郭の線（折れ角の大きい辺と境界の辺）。2 つずつの頂点番号。</summary>
    public int[] Edges { get; }

    public BoundingBox Bounds { get; }

    public int PartCount { get; }

    public int VertexCount => X.Length;

    public int TriangleCount => Indices.Length / 3;

    public int EdgeCount => Edges.Length / 2;
}
