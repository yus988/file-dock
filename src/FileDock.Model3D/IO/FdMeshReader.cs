using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// 変換プログラム fd-step2mesh.exe の出力（.fdmesh。リトルエンディアン）:
/// <code>
/// 8 バイト  "FDMESH" + 0x00 + 0x01（版 1）
/// uint32    partCount
/// 各 part: uint32 nameByteLength, UTF-8 の名前 / float r,g,b,a（0〜1。色なしは a = -1） / uint32 vertexCount, uint32 triangleCount
///          / float positions[vertexCount*3]（mm） / float normals[vertexCount*3] / uint32 indices[triangleCount*3]
/// </code>
/// 法線は読み飛ばす（RenderMeshBuilder が作り直す）。
/// </summary>
public static class FdMeshReader
{
    public static ReadOnlySpan<byte> Magic => "FDMESH\0\u0001"u8;

    public static RawModel Read(string path, ModelFormat format = ModelFormat.FdMesh, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        return Read(stream, format, cancellationToken);
    }

    public static RawModel Read(Stream stream, ModelFormat format = ModelFormat.FdMesh, CancellationToken cancellationToken = default)
    {
        Span<byte> header = stackalloc byte[12];
        ReadExactly(stream, header);
        if (!header[..8].SequenceEqual(Magic)) throw new ModelLoadException("変換結果の形式が違います（FDMESH の版 1 ではありません）");
        var partCount = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (partCount > 1_000_000) throw new ModelLoadException("変換結果が壊れています（部品の数）");
        var parts = new List<ModelPart>((int)partCount);
        long triangles = 0;
        Span<byte> buf = stackalloc byte[24];
        for (var p = 0; p < partCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadExactly(stream, buf[..4]);
            var nameLength = BinaryPrimitives.ReadUInt32LittleEndian(buf);
            if (nameLength > 1 << 20) throw new ModelLoadException("変換結果が壊れています（部品の名前）");
            var nameBytes = new byte[nameLength];
            ReadExactly(stream, nameBytes);
            ReadExactly(stream, buf);
            var r = BinaryPrimitives.ReadSingleLittleEndian(buf);
            var g = BinaryPrimitives.ReadSingleLittleEndian(buf[4..]);
            var b = BinaryPrimitives.ReadSingleLittleEndian(buf[8..]);
            var a = BinaryPrimitives.ReadSingleLittleEndian(buf[12..]);
            var vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(buf[16..]);
            var triangleCount = BinaryPrimitives.ReadUInt32LittleEndian(buf[20..]);
            triangles += triangleCount;
            ModelLimits.Check(triangles);
            if (vertexCount > 3L * ModelLimits.MaxTriangles) throw new ModelLoadException("変換結果が壊れています（頂点の数）");
            var positions = new float[vertexCount * 3];
            ReadExactly(stream, MemoryMarshal.AsBytes(positions.AsSpan()));
            Skip(stream, vertexCount * 3L * 4);
            var indices = new int[triangleCount * 3];
            ReadExactly(stream, MemoryMarshal.AsBytes(indices.AsSpan()));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
            foreach (var i in indices)
            {
                if ((uint)i >= vertexCount) throw new ModelLoadException("変換結果が壊れています（頂点の番号）");
            }
            ModelColor? color = a < 0 ? null : new ModelColor(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1), Math.Clamp(a, 0, 1));
            var name = Encoding.UTF8.GetString(nameBytes);
            parts.Add(new ModelPart(name.Length == 0 ? $"部品 {p + 1}" : name, positions, indices, color));
        }
        return new RawModel(parts, format, UpAxis.Z, unitsAssumed: false);
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        try
        {
            stream.ReadExactly(buffer);
        }
        catch (EndOfStreamException ex)
        {
            throw new ModelLoadException("変換結果が途中で切れています", ex);
        }
    }

    private static void Skip(Stream stream, long bytes)
    {
        if (stream.CanSeek)
        {
            if (stream.Position + bytes > stream.Length) throw new ModelLoadException("変換結果が途中で切れています");
            stream.Seek(bytes, SeekOrigin.Current);
            return;
        }
        var buffer = new byte[Math.Min(bytes, 1 << 16)];
        while (bytes > 0)
        {
            var n = (int)Math.Min(buffer.Length, bytes);
            ReadExactly(stream, buffer.AsSpan(0, n));
            bytes -= n;
        }
    }
}
