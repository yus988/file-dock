using System.Buffers.Binary;
using System.Text;

namespace FileDock.Documents.Mail;

/// <summary>
/// OLE の複合ファイル（.msg の入れ物）の読み取り。外から来たファイルを読むので、セクター番号はすべて範囲を調べ、
/// 鎖はセクターの総数より長くたどらない（FAT の輪で止まらなくならないように）。
/// </summary>
internal sealed class CompoundFile
{
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint NoEntry = 0xFFFFFFFF;
    private const int MaxEntries = 100_000;

    public sealed class Entry
    {
        public required string Name { get; init; }
        public required int Type { get; init; } // 1 = 入れ物、2 = 中身、5 = 根
        public uint Left { get; init; }
        public uint Right { get; init; }
        public uint Child { get; init; }
        public uint Start { get; init; }
        public long Size { get; init; }
    }

    private readonly byte[] _data;
    private readonly int _sectorSize;
    private readonly int _miniSectorSize;
    private readonly uint _miniCutoff;
    private readonly uint[] _fat;
    private readonly uint[] _miniFat;
    private readonly byte[] _miniStream;
    private readonly List<Entry> _entries = [];

    public Entry Root => _entries[0];

    private static DocumentReadException Broken() => new("メールのファイルが壊れています");

    public static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

    public CompoundFile(byte[] data, CancellationToken cancellationToken)
    {
        _data = data;
        if (data.Length < 512 || !HasSignature(data)) throw Broken();
        var sectorShift = U16(30);
        var miniShift = U16(32);
        if (sectorShift is not (9 or 12) || miniShift != 6) throw Broken();
        _sectorSize = 1 << sectorShift;
        _miniSectorSize = 1 << miniShift;
        _miniCutoff = U32(56);
        var sectors = Math.Max(0, (data.Length - 1) / _sectorSize);

        // FAT の場所の表（DIFAT）。見出しに 109 個、残りは専用のセクターの鎖
        var fatSectorCount = (int)Math.Min(U32(44), (uint)sectors);
        var fatSectors = new List<uint>(fatSectorCount);
        for (var i = 0; i < 109 && fatSectors.Count < fatSectorCount; i++) fatSectors.Add(U32(76 + 4 * i));
        var difat = U32(68);
        for (var n = 0; fatSectors.Count < fatSectorCount && difat < sectors && n < sectors; n++)
        {
            var offset = Offset(difat, _sectorSize);
            for (var i = 0; i < _sectorSize / 4 - 1 && fatSectors.Count < fatSectorCount; i++) fatSectors.Add(U32(offset + 4 * i));
            difat = U32(offset + _sectorSize - 4);
        }

        var perSector = _sectorSize / 4;
        _fat = new uint[(long)fatSectors.Count * perSector <= sectors + perSector ? fatSectors.Count * perSector : sectors + perSector];
        for (var i = 0; i < fatSectors.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fatSectors[i] >= sectors) throw Broken();
            var offset = Offset(fatSectors[i], _sectorSize);
            for (var j = 0; j < perSector && (long)i * perSector + j < _fat.Length; j++) _fat[i * perSector + j] = U32(offset + 4 * j);
        }

        var directory = ReadChain(U32(48), long.MaxValue, cancellationToken);
        for (var offset = 0; offset + 128 <= directory.Length && _entries.Count < MaxEntries; offset += 128)
        {
            var span = directory.AsSpan(offset, 128);
            var nameBytes = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(span[64..]) - 2, 0, 62);
            var size = BinaryPrimitives.ReadInt64LittleEndian(span[120..]);
            if (_sectorSize == 512) size &= 0xFFFFFFFF; // 版 3 は上の 4 バイトが不定
            _entries.Add(new Entry
            {
                Name = Encoding.Unicode.GetString(span[..(nameBytes & ~1)]),
                Type = span[66],
                Left = BinaryPrimitives.ReadUInt32LittleEndian(span[68..]),
                Right = BinaryPrimitives.ReadUInt32LittleEndian(span[72..]),
                Child = BinaryPrimitives.ReadUInt32LittleEndian(span[76..]),
                Start = BinaryPrimitives.ReadUInt32LittleEndian(span[116..]),
                Size = Math.Max(0, size),
            });
        }
        if (_entries.Count == 0 || _entries[0].Type != 5) throw Broken();

        var miniFat = ReadChain(U32(60), long.MaxValue, cancellationToken);
        _miniFat = new uint[miniFat.Length / 4];
        for (var i = 0; i < _miniFat.Length; i++) _miniFat[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniFat.AsSpan(4 * i));
        _miniStream = ReadChain(_entries[0].Start, _entries[0].Size, cancellationToken);
    }

    /// <summary>入れ物の直下の項目（名前で引く）。</summary>
    public Dictionary<string, Entry> Children(Entry storage)
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<uint>();
        var seen = new HashSet<uint>();
        stack.Push(storage.Child);
        while (stack.Count > 0)
        {
            var index = stack.Pop();
            if (index == NoEntry || index >= _entries.Count || !seen.Add(index)) continue;
            var entry = _entries[(int)index];
            if (entry.Type is 1 or 2) result.TryAdd(entry.Name, entry);
            stack.Push(entry.Left);
            stack.Push(entry.Right);
        }
        return result;
    }

    /// <summary>項目の中身（limit バイトまで）。</summary>
    public byte[] Read(Entry entry, int limit, CancellationToken cancellationToken)
    {
        var size = Math.Min(entry.Size, limit);
        if (entry.Size >= _miniCutoff) return ReadChain(entry.Start, size, cancellationToken);

        // 小さい中身は、根の中身の中の小さなセクターにある
        var result = new byte[(int)Math.Min(size, _miniStream.Length)];
        var sector = entry.Start;
        var written = 0;
        while (written < result.Length)
        {
            if (sector >= _miniFat.Length) throw Broken();
            var offset = (long)sector * _miniSectorSize;
            var count = Math.Min(_miniSectorSize, result.Length - written);
            if (offset + count > _miniStream.Length) throw Broken();
            Array.Copy(_miniStream, offset, result, written, count);
            written += count;
            sector = _miniFat[sector];
        }
        return result;
    }

    private byte[] ReadChain(uint sector, long size, CancellationToken cancellationToken)
    {
        // 長さの欄は信じず、ファイルより長くは読まない
        var limit = Math.Min(size, _data.Length);
        var result = new MemoryStream();
        for (var n = 0; result.Length < limit && sector != EndOfChain && sector != NoEntry; n++)
        {
            if ((n & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            // ファイルにあるセクターの数より長い鎖は輪になっている
            if (sector >= _fat.Length || n >= (_data.Length - 1) / _sectorSize) throw Broken();
            var offset = ((long)sector + 1) * _sectorSize;
            if (offset >= _data.Length) throw Broken();
            var count = (int)Math.Min(Math.Min(_sectorSize, _data.Length - offset), limit - result.Length);
            result.Write(_data, (int)offset, count);
            sector = _fat[sector];
        }
        return result.ToArray();
    }

    private int Offset(uint sector, int sectorSize)
    {
        var offset = ((long)sector + 1) * sectorSize;
        if (offset + sectorSize > _data.Length) throw Broken();
        return (int)offset;
    }

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset));

    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset));
}
