using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.IO;

/// <summary>
/// STL（バイナリと ASCII）。先頭が "solid" でもバイナリのことがあるので、大きさが 84 + 50n（n は 80 バイト目の数）ならバイナリとみなす。
/// 法線は読まない。単位は持たないので mm とみなす。ASCII で solid が複数あれば部品に分ける。
/// </summary>
public static class StlReader
{
    public static RawModel Read(string path, CancellationToken cancellationToken = default)
    {
        var data = ModelFile.ReadAllBytes(path, cancellationToken);
        return Read(data, Path.GetFileNameWithoutExtension(path), cancellationToken);
    }

    public static RawModel Read(byte[] data, string name, CancellationToken cancellationToken = default)
    {
        if (IsBinary(data, out var count)) return ReadBinary(data, count, name, cancellationToken);
        return ReadAscii(data, name, cancellationToken);
    }

    internal static bool IsBinary(ReadOnlySpan<byte> data, out long triangleCount)
    {
        triangleCount = 0;
        if (data.Length < 84) return false;
        var n = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(80, 4));
        if (84L + 50L * n == data.Length)
        {
            triangleCount = n;
            return true;
        }
        if (StartsWithSolid(data)) return false;
        // 数が合わないバイナリ（書き出しの誤り）: 入る分だけ読む
        triangleCount = (data.Length - 84) / 50;
        return true;
    }

    private static bool StartsWithSolid(ReadOnlySpan<byte> data)
    {
        var i = 0;
        while (i < data.Length && i < 64 && (data[i] == ' ' || data[i] == '\t' || data[i] == '\r' || data[i] == '\n')) i++;
        return data.Length - i >= 5 && Ascii.EqualsIgnoreCase(data.Slice(i, 5), "solid"u8);
    }

    private static RawModel ReadBinary(byte[] data, long count, string name, CancellationToken ct)
    {
        ModelLimits.Check(count);
        var n = (int)count;
        var positions = new float[n * 9];
        Parallel.For(0, (n + 65535) / 65536, new ParallelOptions { CancellationToken = ct }, chunk =>
        {
            var start = chunk * 65536;
            var end = Math.Min(n, start + 65536);
            var span = data.AsSpan();
            for (var t = start; t < end; t++)
            {
                // 50 バイト: 法線 12・頂点 36・属性 2
                var offset = 84 + t * 50 + 12;
                for (var k = 0; k < 9; k++)
                    positions[t * 9 + k] = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset + k * 4, 4));
            }
        });
        var indices = new int[n * 3];
        for (var i = 0; i < indices.Length; i++) indices[i] = i;
        return new RawModel([new ModelPart(name, positions, indices, null)], ModelFormat.Stl, UpAxis.Z, unitsAssumed: true);
    }

    private static RawModel ReadAscii(byte[] data, string name, CancellationToken ct)
    {
        var parts = new List<ModelPart>();
        var positions = new List<float>();
        var partName = name;
        var tokens = new AsciiTokenizer(data);
        var vertexTokens = 0;
        long triangles = 0;
        while (tokens.Next(out var token))
        {
            if (token.SequenceEqual("vertex"u8))
            {
                for (var k = 0; k < 3; k++)
                {
                    if (!tokens.Next(out var num) || !float.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                        throw new ModelLoadException("STL（ASCII）の頂点を読めません");
                    positions.Add(v);
                }
                if (++vertexTokens % 3 == 0)
                {
                    triangles++;
                    if ((triangles & 0xFFFF) == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        ModelLimits.Check(triangles);
                    }
                }
            }
            else if (token.SequenceEqual("solid"u8))
            {
                // 名前は同じ行の残り
                partName = tokens.RestOfLine() is { Length: > 0 } rest ? Encoding.UTF8.GetString(rest).Trim() : name;
                if (partName.Length == 0) partName = name;
            }
            else if (token.SequenceEqual("endsolid"u8))
            {
                tokens.RestOfLine();
                Flush();
            }
        }
        Flush();
        if (parts.Count == 0) throw new ModelLoadException("STL に三角形がありません");
        return new RawModel(parts, ModelFormat.Stl, UpAxis.Z, unitsAssumed: true);

        void Flush()
        {
            var usable = positions.Count / 9 * 9;
            if (usable == 0)
            {
                positions.Clear();
                return;
            }
            var p = positions.GetRange(0, usable).ToArray();
            var idx = new int[usable / 3];
            for (var i = 0; i < idx.Length; i++) idx[i] = i;
            parts.Add(new ModelPart(partName, p, idx, null));
            positions.Clear();
            vertexTokens = 0;
        }
    }
}

/// <summary>空白で区切った語を順に返す（ASCII の STL・OBJ 用）。</summary>
internal ref struct AsciiTokenizer
{
    private readonly ReadOnlySpan<byte> _data;
    private int _pos;

    public AsciiTokenizer(ReadOnlySpan<byte> data)
    {
        _data = data;
        _pos = 0;
    }

    public bool Next(out ReadOnlySpan<byte> token)
    {
        while (_pos < _data.Length && _data[_pos] <= (byte)' ') _pos++;
        var start = _pos;
        while (_pos < _data.Length && _data[_pos] > (byte)' ') _pos++;
        token = _data[start.._pos];
        return token.Length > 0;
    }

    public ReadOnlySpan<byte> RestOfLine()
    {
        var start = _pos;
        while (_pos < _data.Length && _data[_pos] != (byte)'\n') _pos++;
        return _data[start.._pos];
    }
}

internal static class ModelFile
{
    /// <summary>共有して読む（ロックしない）。2 GB を超えるファイルは読まない。</summary>
    public static byte[] ReadAllBytes(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > int.MaxValue - 64) throw new ModelLoadException("ファイルが大きすぎるため表示しません（2 GB を超えています）");
        var data = new byte[length];
        var read = 0;
        while (read < data.Length)
        {
            ct.ThrowIfCancellationRequested();
            var n = stream.Read(data, read, Math.Min(4 << 20, data.Length - read));
            if (n <= 0) break;
            read += n;
        }
        if (read < data.Length) Array.Resize(ref data, read);
        return data;
    }
}
