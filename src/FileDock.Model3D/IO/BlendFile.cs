using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace FileDock.Model3D.IO;

/// <summary>
/// .blend の入れ物: 見出し → ブロックの並び（ID のブロックと、それが指すデータのブロック）→ 構造体の定義（DNA1）。
/// 構造体の欄は版ごとに並びも大きさも変わるので、必ず DNA1 の名前で引く。ポインターは保存した時のメモリの番地で、番地 → ブロックの表で引く。
/// 3D の表示に使わないブロック（画面の配置・ブラシ・音など）は中身を持たない。圧縮していないファイルの大きなブロックは、使う時に読む。
/// </summary>
internal sealed class BlendFile : IDisposable
{
    /// <summary>展開後の大きさの上限（小さなファイルが際限なく膨らむのを止める）。</summary>
    private const long MaxExpanded = 4L << 30;

    private const int EagerSize = 64 << 10;

    /// <summary>中身を持つ ID の種類（2 文字）。ほかの ID とそのデータは読み飛ばす。</summary>
    private static readonly HashSet<string> KeptCodes = ["SC", "OB", "ME", "CU", "MA", "TE", "IM", "GR", "NT", "GLOB", "DNA1", "ID"];

    private readonly Stream _stream;
    private readonly bool _lazy;
    private readonly long _length;
    private readonly CancellationToken _ct;
    private long _position;
    private byte[] _chunk = [];
    private int _chunkUsed;

    private readonly List<BlendBlock> _blocks = [];
    private readonly Dictionary<ulong, BlendBlock> _ids = [];
    private readonly Dictionary<int, Dictionary<ulong, BlendBlock>> _dataByOwner = [];
    private BlendStruct?[] _structs = [];
    private readonly Dictionary<string, BlendStruct> _structByName = new(StringComparer.Ordinal);

    public int Version { get; private set; }

    public int PointerSize { get; private set; }

    public bool BigEndian { get; private set; }

    public IReadOnlyList<BlendBlock> Blocks => _blocks;

    private BlendFile(Stream stream, CancellationToken ct)
    {
        _stream = stream;
        _ct = ct;
        _lazy = stream.CanSeek;
        _length = _lazy ? stream.Length : long.MaxValue;
        _position = _lazy ? stream.Position : 0;
    }

    /// <summary>開いて、ブロックの表と構造体の定義を読む。stream は Dispose で閉じる。</summary>
    public static BlendFile Open(Stream stream, CancellationToken ct)
    {
        var file = new BlendFile(Unwrap(stream), ct);
        try
        {
            file.ReadAll();
            return file;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            file.Dispose();
            throw new ModelLoadException("Blender のファイルが壊れているため読めません", ex);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Dispose() => _stream.Dispose();

    private static Stream Unwrap(Stream stream)
    {
        Span<byte> head = stackalloc byte[4];
        var start = stream.Position;
        var n = stream.ReadAtLeast(head, 4, throwOnEndOfStream: false);
        stream.Position = start;
        if (n == 4)
        {
            if (head[0] == 0x1F && head[1] == 0x8B) return new GZipStream(stream, CompressionMode.Decompress);
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(head);
            if (magic == ZstdDecoder.FrameMagic || (magic & 0xFFFFFFF0) == 0x184D2A50) return new ZstdDecoder(stream);
        }
        return stream;
    }

    // ── 並びを読む ──

    private void ReadExactly(Span<byte> buffer)
    {
        _stream.ReadExactly(buffer);
        Advance(buffer.Length);
    }

    private void Advance(long count)
    {
        _position += count;
        if (!_lazy && _position > MaxExpanded) throw new ModelLoadException("展開すると大きすぎるため表示しません（4 GB を超えています）");
    }

    private void Skip(long count)
    {
        if (_lazy)
        {
            if (count > _length - _position) throw new EndOfStreamException();
            _position += count;
            _stream.Position = _position;
            return;
        }
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 17);
        try
        {
            while (count > 0)
            {
                _ct.ThrowIfCancellationRequested();
                var n = _stream.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
                if (n <= 0) throw new EndOfStreamException();
                Advance(n);
                count -= n;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void ReadAll()
    {
        Span<byte> h = stackalloc byte[32];
        if (_stream.ReadAtLeast(h[..12], 12, throwOnEndOfStream: false) < 12 || !h[..7].SequenceEqual("BLENDER"u8))
            throw new ModelLoadException("Blender のファイルの形式ではありません");
        Advance(12);
        var large = false;
        if (h[7] is (byte)'-' or (byte)'_')
        {
            PointerSize = h[7] == '-' ? 8 : 4;
            BigEndian = h[8] == 'V';
            Version = Digits(h[9..12]);
        }
        else
        {
            // 5.0 から: BLENDER + 見出しの大きさ 2 桁 + "-" + 形式の版 2 桁 + "v" + 版 4 桁
            var size = Digits(h[7..9]);
            if (size != 17 || h[9] != '-') throw new ModelLoadException("新しすぎる Blender の形式のため読めません");
            ReadExactly(h[12..17]);
            if (Digits(h[10..12]) != 1 || h[12] != 'v') throw new ModelLoadException("新しすぎる Blender の形式のため読めません");
            PointerSize = 8;
            Version = Digits(h[13..17]);
            large = true;
        }

        var headSize = large ? 32 : PointerSize == 8 ? 24 : 20;
        var owner = -1;
        var keep = false;
        BlendBlock? dna = null;
        while (true)
        {
            _ct.ThrowIfCancellationRequested();
            var b = h[..headSize];
            ReadExactly(b);
            var code = CodeOf(b);
            if (code == "ENDB") break;
            long length, count;
            ulong address;
            int structIndex;
            if (large)
            {
                structIndex = I32(b[4..]);
                address = U64(b[8..]);
                length = I64(b[16..]);
                count = I64(b[24..]);
            }
            else
            {
                length = I32(b[4..]);
                address = PointerSize == 8 ? U64(b[8..]) : U32(b[8..]);
                structIndex = I32(b[(8 + PointerSize)..]);
                count = I32(b[(12 + PointerSize)..]);
            }
            if (length < 0 || count < 0 || length > _length) throw new InvalidDataException("ブロックの大きさが正しくありません");
            if (code != "DATA")
            {
                owner = _blocks.Count;
                keep = KeptCodes.Contains(code);
            }
            if (!keep)
            {
                Skip(length);
                continue;
            }
            var block = new BlendBlock(code, address, structIndex, count, length, owner);
            if (_lazy && length > EagerSize)
            {
                block.FileOffset = _position;
                Skip(length);
            }
            else
            {
                Load(block);
            }
            _blocks.Add(block);
            if (code == "DNA1") dna = block;
            else if (code != "DATA" && address != 0) _ids.TryAdd(address, block);
        }
        if (dna is null) throw new InvalidDataException("構造体の定義がありません");
        ReadDna(Bytes(dna));
    }

    private void Load(BlendBlock block)
    {
        if (block.Length > Array.MaxLength) throw new ModelLoadException("データが大きすぎるため表示しません");
        var n = (int)block.Length;
        if (n <= EagerSize)
        {
            // 小さいブロックは数が多いので、まとめて 1 つの配列に置く
            if (_chunk.Length - _chunkUsed < n)
            {
                _chunk = new byte[1 << 20];
                _chunkUsed = 0;
            }
            ReadExactly(_chunk.AsSpan(_chunkUsed, n));
            block.Buffer = _chunk;
            block.Offset = _chunkUsed;
            _chunkUsed += n + 7 & ~7;
            if (_chunkUsed > _chunk.Length) _chunkUsed = _chunk.Length;
            return;
        }
        // 大きさは嘘かもしれないので、読めた分だけ広げていく
        var data = new byte[Math.Min(n, 16 << 20)];
        var read = 0;
        while (true)
        {
            _ct.ThrowIfCancellationRequested();
            var step = Math.Min(4 << 20, data.Length - read);
            ReadExactly(data.AsSpan(read, step));
            read += step;
            if (read == n) break;
            if (read == data.Length) Array.Resize(ref data, (int)Math.Min(n, data.Length * 2L));
        }
        block.Buffer = data;
        block.Offset = 0;
    }

    /// <summary>ブロックの中身（まだ読んでいなければファイルから読む）。</summary>
    public ReadOnlySpan<byte> Bytes(BlendBlock block)
    {
        if (block.Buffer is null)
        {
            if (block.Length > Array.MaxLength) throw new ModelLoadException("データが大きすぎるため表示しません");
            _ct.ThrowIfCancellationRequested();
            var data = GC.AllocateUninitializedArray<byte>((int)block.Length);
            _stream.Position = block.FileOffset;
            try
            {
                _stream.ReadExactly(data);
            }
            catch (EndOfStreamException ex)
            {
                throw new ModelLoadException("Blender のファイルが壊れているため読めません", ex);
            }
            block.Buffer = data;
        }
        return block.Buffer.AsSpan(block.Offset, (int)block.Length);
    }

    private static int Digits(ReadOnlySpan<byte> s)
    {
        var v = 0;
        foreach (var c in s)
        {
            if (c is < (byte)'0' or > (byte)'9') throw new ModelLoadException("Blender のファイルの形式ではありません");
            v = v * 10 + c - '0';
        }
        return v;
    }

    private static string CodeOf(ReadOnlySpan<byte> b)
    {
        var n = 4;
        while (n > 0 && b[n - 1] == 0) n--;
        return Encoding.ASCII.GetString(b[..n]);
    }

    // ── 構造体の定義 ──

    private void ReadDna(ReadOnlySpan<byte> d)
    {
        var p = 0;
        void Expect(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tag)
        {
            if (!data[p..].StartsWith(tag)) throw new InvalidDataException("構造体の定義が正しくありません");
            p += 4;
        }
        int Count(ReadOnlySpan<byte> data)
        {
            var n = I32(data.Slice(p, 4));
            p += 4;
            if (n < 0 || n > data.Length) throw new InvalidDataException("構造体の定義が正しくありません");
            return n;
        }
        string[] Strings(ReadOnlySpan<byte> data)
        {
            var list = new string[Count(data)];
            for (var i = 0; i < list.Length; i++)
            {
                var n = data[p..].IndexOf((byte)0);
                if (n < 0) throw new InvalidDataException("構造体の定義が正しくありません");
                list[i] = Encoding.UTF8.GetString(data.Slice(p, n));
                p += n + 1;
            }
            p = p + 3 & ~3;
            return list;
        }
        try
        {
            Expect(d, "SDNA"u8);
            Expect(d, "NAME"u8);
            var names = Strings(d);
            Expect(d, "TYPE"u8);
            var types = Strings(d);
            Expect(d, "TLEN"u8);
            var sizes = new int[types.Length];
            for (var i = 0; i < sizes.Length; i++, p += 2) sizes[i] = (ushort)I16(d.Slice(p, 2));
            p = p + 3 & ~3;
            Expect(d, "STRC"u8);
            _structs = new BlendStruct[Count(d)];
            for (var i = 0; i < _structs.Length; i++)
            {
                int type = I16(d.Slice(p, 2)), fields = I16(d.Slice(p + 2, 2));
                p += 4;
                if ((uint)type >= (uint)types.Length || fields < 0) throw new InvalidDataException("構造体の定義が正しくありません");
                var s = new BlendStruct(types[type], sizes[type]);
                var offset = 0;
                for (var k = 0; k < fields; k++, p += 4)
                {
                    int ft = I16(d.Slice(p, 2)), fn = I16(d.Slice(p + 2, 2));
                    if ((uint)ft >= (uint)types.Length || (uint)fn >= (uint)names.Length) throw new InvalidDataException("構造体の定義が正しくありません");
                    var f = BlendField.Parse(names[fn], types[ft], sizes[ft], PointerSize, offset);
                    s.Fields.TryAdd(f.Name, f);
                    offset = checked(offset + f.TotalSize);
                }
                _structs[i] = s;
                _structByName.TryAdd(s.Name, s);
            }
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("構造体の定義が正しくありません", ex);
        }
    }

    public BlendStruct? StructAt(int index) => (uint)index < (uint)_structs.Length ? _structs[index] : null;

    public BlendStruct? StructNamed(string name) => _structByName.GetValueOrDefault(name);

    // ── 引く ──

    /// <summary>番地からブロックを引く。データの番地は ID ごとに使い回されるので、同じ ID の中を先に探す。</summary>
    public BlendBlock? Find(ulong address, int owner)
    {
        if (address == 0) return null;
        if (owner >= 0)
        {
            if (!_dataByOwner.TryGetValue(owner, out var table))
            {
                table = [];
                for (var i = owner + 1; i < _blocks.Count && _blocks[i].Owner == owner; i++) table.TryAdd(_blocks[i].Address, _blocks[i]);
                _dataByOwner[owner] = table;
            }
            if (table.TryGetValue(address, out var found)) return found;
        }
        return _ids.GetValueOrDefault(address);
    }

    /// <summary>ID のブロック（"OB" など）を並びの順に返す。</summary>
    public IEnumerable<BlendRecord> Ids(string code)
    {
        foreach (var b in _blocks)
        {
            if (b.Code == code && RecordOf(b, 0) is { } r) yield return r;
        }
    }

    public BlendRecord? RecordOf(BlendBlock block, int index, BlendStruct? type = null)
    {
        type ??= StructAt(block.StructIndex);
        if (type is null || type.Size <= 0 || index < 0 || (index + 1L) * type.Size > block.Length) return null;
        return new BlendRecord(this, block, index * type.Size, type);
    }

    public short I16(ReadOnlySpan<byte> s) => BigEndian ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s);
    public int I32(ReadOnlySpan<byte> s) => BigEndian ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s);
    public uint U32(ReadOnlySpan<byte> s) => (uint)I32(s);
    public long I64(ReadOnlySpan<byte> s) => BigEndian ? BinaryPrimitives.ReadInt64BigEndian(s) : BinaryPrimitives.ReadInt64LittleEndian(s);
    public ulong U64(ReadOnlySpan<byte> s) => (ulong)I64(s);
    public float F32(ReadOnlySpan<byte> s) => BitConverter.Int32BitsToSingle(I32(s));

    /// <summary>
    /// ポインターの先の、同じ型の数の並び（頂点の位置・面の番号など）を写す。足りなければ null。
    /// T は 1・4 バイトの数か、4 バイトの数だけの構造体（Vector3 など）。
    /// </summary>
    public T[]? ReadArray<T>(ulong address, int owner, long count) where T : unmanaged
    {
        if (count < 0 || Find(address, owner) is not { } block) return null;
        var size = Marshal.SizeOf<T>();
        if (count * size > block.Length) return null;
        var result = new T[count];
        var bytes = MemoryMarshal.AsBytes(result.AsSpan());
        Bytes(block)[..bytes.Length].CopyTo(bytes);
        if (BigEndian && size >= 4)
        {
            var words = MemoryMarshal.Cast<byte, uint>(bytes);
            BinaryPrimitives.ReverseEndianness(words, words);
        }
        return result;
    }
}

/// <summary>ファイルの中の 1 つのブロック。</summary>
internal sealed class BlendBlock(string code, ulong address, int structIndex, long count, long length, int owner)
{
    public string Code { get; } = code;
    public ulong Address { get; } = address;
    public int StructIndex { get; } = structIndex;
    public long Count { get; } = count;
    public long Length { get; } = length;

    /// <summary>このデータを持つ ID のブロックの番号（ID 自身も）。</summary>
    public int Owner { get; } = owner;

    public byte[]? Buffer;
    public int Offset;
    public long FileOffset;
}

internal sealed class BlendStruct(string name, int size)
{
    public string Name { get; } = name;
    public int Size { get; } = size;
    public Dictionary<string, BlendField> Fields { get; } = new(StringComparer.Ordinal);
}

/// <summary>構造体の欄。Name は記号と [n] を外した名前。</summary>
internal sealed record BlendField(string Name, string Type, bool IsPointer, int Offset, int ElementSize, int Count)
{
    public int TotalSize => ElementSize * Count;

    public static BlendField Parse(string text, string type, int typeSize, int pointerSize, int offset)
    {
        // *name・**name・name[4][4]・(*name)()
        var pointer = text.StartsWith('*') || text.StartsWith('(');
        var name = text.TrimStart('*', '(');
        var count = 1;
        var end = name.IndexOfAny(['[', ')']);
        if (end >= 0)
        {
            for (var i = name.IndexOf('['); i >= 0; i = name.IndexOf('[', i + 1))
            {
                var close = name.IndexOf(']', i);
                if (close < 0 || !int.TryParse(name.AsSpan(i + 1, close - i - 1), out var n) || n < 0) throw new InvalidDataException("構造体の定義が正しくありません");
                count = checked(count * n);
            }
            name = name[..end];
        }
        return new BlendField(name, type, pointer, offset, pointer ? pointerSize : typeSize, count);
    }
}

/// <summary>ブロックの中の構造体 1 つ。無い欄は既定の値になる（版によって欄が無いことがあるため）。</summary>
internal sealed record BlendRecord(BlendFile File, BlendBlock Block, int Offset, BlendStruct Type)
{
    /// <summary>同じものかを確かめるための鍵（番地は ID の間で重なることがあるので使わない）。</summary>
    public (BlendBlock Block, int Offset) Key => (Block, Offset);

    public bool Has(string name) => Type.Fields.ContainsKey(name);

    private ReadOnlySpan<byte> Slice(BlendField f, int index)
    {
        var at = Offset + (long)f.Offset + (long)index * f.ElementSize;
        var bytes = File.Bytes(Block);
        return (uint)index < (uint)f.Count && at + f.ElementSize <= bytes.Length ? bytes.Slice((int)at, f.ElementSize) : default;
    }

    public int Int(string name, int fallback = 0, int index = 0)
    {
        if (!Type.Fields.TryGetValue(name, out var f) || f.IsPointer) return fallback;
        var s = Slice(f, index);
        return f.Type switch
        {
            "char" or "uchar" when s.Length == 1 => s[0],
            "int8_t" when s.Length == 1 => (sbyte)s[0],
            "short" when s.Length == 2 => File.I16(s),
            "ushort" when s.Length == 2 => (ushort)File.I16(s),
            _ when s.Length == 8 => (int)Math.Clamp(File.I64(s), int.MinValue, int.MaxValue),
            _ when s.Length == 4 => File.I32(s),
            _ => fallback,
        };
    }

    public float Float(string name, float fallback = 0, int index = 0)
    {
        if (!Type.Fields.TryGetValue(name, out var f) || f.IsPointer || f.Type != "float") return fallback;
        var s = Slice(f, index);
        if (s.Length != 4) return fallback;
        var v = File.F32(s);
        return float.IsFinite(v) ? v : fallback;
    }

    public Vector3 Vector(string name, Vector3 fallback = default)
        => Has(name) ? new Vector3(Float(name, fallback.X, 0), Float(name, fallback.Y, 1), Float(name, fallback.Z, 2)) : fallback;

    public ulong Pointer(string name)
    {
        if (!Type.Fields.TryGetValue(name, out var f) || !f.IsPointer) return 0;
        var s = Slice(f, 0);
        return s.Length == 8 ? File.U64(s) : s.Length == 4 ? File.U32(s) : 0;
    }

    /// <summary>ポインターの先の構造体（index 番目）。</summary>
    public BlendRecord? Follow(string name, int index = 0)
    {
        if (File.Find(Pointer(name), Block.Owner) is not { } block) return null;
        // 汎用のポインター（void*）でなければ、ブロックに書いてある型を使う。無い時は欄の型
        var type = File.StructAt(block.StructIndex);
        var declared = File.StructNamed(Type.Fields[name].Type);
        if (declared is not null && (type is null || type.Size * block.Count > block.Length)) type = declared;
        return File.RecordOf(block, index, type);
    }

    /// <summary>埋め込まれた構造体の欄。</summary>
    public BlendRecord? Sub(string name)
        => Type.Fields.TryGetValue(name, out var f) && !f.IsPointer && File.StructNamed(f.Type) is { } t && Offset + (long)f.Offset + t.Size <= Block.Length
            ? new BlendRecord(File, Block, Offset + f.Offset, t) : null;

    /// <summary>ListBase（前後につながるリスト）をたどる。輪になっていたら止める。</summary>
    public IEnumerable<BlendRecord> List(string name)
    {
        var seen = new HashSet<(BlendBlock, int)>();
        var item = Sub(name)?.FollowAny("first");
        while (item is not null && seen.Add(item.Key))
        {
            yield return item;
            item = (item.FirstMember ?? item).FollowAny("next");
        }
    }

    private BlendRecord? FollowAny(string name)
        => File.Find(Pointer(name), Block.Owner) is { } block ? File.RecordOf(block, 0) : null;

    /// <summary>先頭に埋め込まれた構造体（モディファイアの共通の部分）。</summary>
    private BlendRecord? FirstMember => Sub("modifier");

    /// <summary>ポインターの表（Material** など）の index 番目。</summary>
    public BlendRecord? FollowIndirect(string name, int index)
    {
        if (index < 0 || File.Find(Pointer(name), Block.Owner) is not { } table) return null;
        var at = (long)index * File.PointerSize;
        if (at + File.PointerSize > table.Length) return null;
        var s = File.Bytes(table).Slice((int)at, File.PointerSize);
        return File.Find(s.Length == 8 ? File.U64(s) : File.U32(s), Block.Owner) is { } block ? File.RecordOf(block, 0) : null;
    }

    /// <summary>構造体の中に並ぶポインター（*mtex[18] など）の index 番目。</summary>
    public BlendRecord? FollowIndirectArray(string name, int index)
    {
        if (!Type.Fields.TryGetValue(name, out var f) || !f.IsPointer) return null;
        var s = Slice(f, index);
        var address = s.Length == 8 ? File.U64(s) : s.Length == 4 ? File.U32(s) : 0;
        return File.Find(address, Block.Owner) is { } block ? File.RecordOf(block, 0) : null;
    }

    public string Text(string name)
    {
        if (!Type.Fields.TryGetValue(name, out var f)) return string.Empty;
        ReadOnlySpan<byte> s;
        if (f.IsPointer)
        {
            if (File.Find(Pointer(name), Block.Owner) is not { } block) return string.Empty;
            s = File.Bytes(block);
        }
        else
        {
            var bytes = File.Bytes(Block);
            var at = Offset + f.Offset;
            if (at + (long)f.TotalSize > bytes.Length) return string.Empty;
            s = bytes.Slice(at, f.TotalSize);
        }
        var n = s.IndexOf((byte)0);
        return Encoding.UTF8.GetString(n < 0 ? s : s[..n]);
    }

    public T[]? ReadArray<T>(string name, long count) where T : unmanaged => File.ReadArray<T>(Pointer(name), Block.Owner, count);

    /// <summary>ID の名前（先頭の 2 文字は種類なので外す）。</summary>
    public string IdName
    {
        get
        {
            var n = Sub("id")?.Text("name") ?? string.Empty;
            return n.Length > 2 ? n[2..] : n;
        }
    }
}
