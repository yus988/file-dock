using System.Numerics;
using System.Text;

namespace FileDock.Model3D.Tests;

/// <summary>テスト用の一時フォルダ。Dispose で中身ごと消す。</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FileDockModel3DTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // 変換プログラムの後始末が遅れても、テストの結果には関係しない
        }
    }
}

/// <summary>テスト用の形とファイル（第三者の 3D データは使わない）。</summary>
internal static class TestModels
{
    /// <summary>1 辺 s の立方体（原点中心、外向き、12 三角形）。三角形ごとに 3 頂点を並べる。</summary>
    public static List<Vector3> Cube(float s = 2)
    {
        var t = new List<Vector3>();
        var h = s / 2;
        Vector3 P(float x, float y, float z) => new(x * h, y * h, z * h);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => t.AddRange([a, b, c, a, c, d]);
        Quad(P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1));
        Quad(P(-1, 1, -1), P(1, 1, -1), P(1, -1, -1), P(-1, -1, -1));
        Quad(P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), P(1, -1, 1));
        Quad(P(-1, 1, -1), P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1));
        Quad(P(1, 1, -1), P(-1, 1, -1), P(-1, 1, 1), P(1, 1, 1));
        Quad(P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1));
        return t;
    }

    public static float[] Flatten(List<Vector3> tris)
    {
        var a = new float[tris.Count * 3];
        for (var i = 0; i < tris.Count; i++)
        {
            a[i * 3] = tris[i].X;
            a[i * 3 + 1] = tris[i].Y;
            a[i * 3 + 2] = tris[i].Z;
        }
        return a;
    }

    public static int[] Sequence(int count) => Enumerable.Range(0, count).ToArray();

    public static byte[] BinaryStl(List<Vector3> tris, string header = "")
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        var head = new byte[80];
        Encoding.ASCII.GetBytes(header).AsSpan(0, Math.Min(80, header.Length)).CopyTo(head);
        bw.Write(head);
        bw.Write((uint)(tris.Count / 3));
        for (var i = 0; i < tris.Count; i += 3)
        {
            bw.Write(0f);
            bw.Write(0f);
            bw.Write(0f);
            for (var k = 0; k < 3; k++)
            {
                bw.Write(tris[i + k].X);
                bw.Write(tris[i + k].Y);
                bw.Write(tris[i + k].Z);
            }
            bw.Write((ushort)0);
        }
        bw.Flush();
        return ms.ToArray();
    }

    public static string AsciiStl(List<Vector3> tris, string name = "test")
    {
        var sb = new StringBuilder();
        sb.Append("solid ").Append(name).Append('\n');
        for (var i = 0; i < tris.Count; i += 3)
        {
            sb.Append("  facet normal 0 0 0\n    outer loop\n");
            for (var k = 0; k < 3; k++)
                sb.Append(FormattableString.Invariant($"      vertex {tris[i + k].X} {tris[i + k].Y} {tris[i + k].Z}\n"));
            sb.Append("    endloop\n  endfacet\n");
        }
        sb.Append("endsolid ").Append(name).Append('\n');
        return sb.ToString();
    }

    /// <summary>FDMESH（変換プログラムの出力）を書く。color の a &lt; 0 は色なし。</summary>
    public static byte[] FdMesh(params (string Name, float[] Color, float[] Positions, int[] Indices)[] parts)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write("FDMESH\0\u0001"u8);
        bw.Write((uint)parts.Length);
        foreach (var (name, color, positions, indices) in parts)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            bw.Write((uint)nameBytes.Length);
            bw.Write(nameBytes);
            foreach (var c in color) bw.Write(c);
            bw.Write((uint)(positions.Length / 3));
            bw.Write((uint)(indices.Length / 3));
            foreach (var p in positions) bw.Write(p);
            for (var i = 0; i < positions.Length; i++) bw.Write(0f);
            foreach (var i in indices) bw.Write((uint)i);
        }
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>四面体 1 つ（4 頂点・4 三角形）の FDMESH の部品。</summary>
    public static (string, float[], float[], int[]) Tetra(string name, float[] color, float offset = 0) =>
        (name, color, [offset, 0, 0, offset + 1, 0, 0, offset, 1, 0, offset, 0, 1], [0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3]);
}
