using System.Text;

namespace FileDock.Documents.Tests;

/// <summary>
/// 試験用の OLE の複合ファイル（512 バイトのセクター）。4,096 バイト未満の中身は小さなセクターに置く。
/// 兄弟は右へ一列につなぐ。FAT は最後のセクター。
/// </summary>
internal sealed class CompoundBuilder
{
    private readonly string _name;
    private readonly byte[]? _data;
    private readonly List<CompoundBuilder> _children = [];

    public CompoundBuilder() : this("Root Entry", null) { }

    private CompoundBuilder(string name, byte[]? data)
    {
        _name = name;
        _data = data;
    }

    public void Stream(string name, byte[] data) => _children.Add(new CompoundBuilder(name, data));

    public void Unicode(int id, string text) => Stream($"__substg1.0_{id:X4}001F", Encoding.Unicode.GetBytes(text));

    public CompoundBuilder Storage(string name)
    {
        var storage = new CompoundBuilder(name, null);
        _children.Add(storage);
        return storage;
    }

    public byte[] Build()
    {
        var all = new List<CompoundBuilder> { this };
        for (var i = 0; i < all.Count; i++) all.AddRange(all[i]._children);

        var sectors = new MemoryStream();
        var fat = new List<uint>();
        var mini = new MemoryStream();
        var miniFat = new List<uint>();
        var starts = new uint[all.Count];

        uint Add(byte[] data)
        {
            if (data.Length == 0) return 0xFFFFFFFE;
            var start = (uint)fat.Count;
            var count = (data.Length + 511) / 512;
            for (var i = 0; i < count; i++) fat.Add(i == count - 1 ? 0xFFFFFFFE : start + (uint)i + 1);
            sectors.Write(data);
            sectors.Write(new byte[count * 512 - data.Length]);
            return start;
        }

        for (var i = 1; i < all.Count; i++)
        {
            if (all[i]._data is not { } data) continue;
            if (data.Length >= 4096)
            {
                starts[i] = Add(data);
                continue;
            }
            starts[i] = data.Length == 0 ? 0xFFFFFFFE : (uint)miniFat.Count;
            var count = (data.Length + 63) / 64;
            for (var n = 0; n < count; n++) miniFat.Add(n == count - 1 ? 0xFFFFFFFE : (uint)miniFat.Count + 1);
            mini.Write(data);
            mini.Write(new byte[count * 64 - data.Length]);
        }
        starts[0] = Add(mini.ToArray());
        var miniFatStart = Add(miniFat.SelectMany(BitConverter.GetBytes).ToArray());

        var directory = new byte[(all.Count + 3) / 4 * 512];
        for (var i = 0; i < all.Count; i++)
        {
            var node = all[i];
            var entry = directory.AsSpan(i * 128, 128);
            var name = Encoding.Unicode.GetBytes(node._name);
            name.CopyTo(entry);
            BitConverter.TryWriteBytes(entry[64..], (ushort)(name.Length + 2));
            entry[66] = (byte)(i == 0 ? 5 : node._data is null ? 1 : 2);
            var parent = all.FirstOrDefault(p => p._children.Contains(node));
            var next = parent is null ? -1 : parent._children.IndexOf(node) + 1;
            BitConverter.TryWriteBytes(entry[68..], 0xFFFFFFFF);
            BitConverter.TryWriteBytes(entry[72..], parent is not null && next < parent._children.Count ? (uint)all.IndexOf(parent._children[next]) : 0xFFFFFFFF);
            BitConverter.TryWriteBytes(entry[76..], node._children.Count > 0 ? (uint)all.IndexOf(node._children[0]) : 0xFFFFFFFF);
            BitConverter.TryWriteBytes(entry[116..], starts[i]);
            BitConverter.TryWriteBytes(entry[120..], (long)(i == 0 ? mini.Length : node._data?.Length ?? 0));
        }
        var directoryStart = Add(directory);

        var fatStart = (uint)fat.Count;
        if (fat.Count >= 127) throw new InvalidOperationException("見本が大きすぎます");
        fat.Add(0xFFFFFFFD);
        while (fat.Count < 128) fat.Add(0xFFFFFFFF);
        sectors.Write(fat.SelectMany(BitConverter.GetBytes).ToArray());

        var header = new byte[512];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        void U16(int at, int value) => BitConverter.GetBytes((ushort)value).CopyTo(header, at);
        void U32(int at, uint value) => BitConverter.GetBytes(value).CopyTo(header, at);
        U16(24, 0x3E);
        U16(26, 3);
        U16(28, 0xFFFE);
        U16(30, 9);
        U16(32, 6);
        U32(44, 1);
        U32(48, directoryStart);
        U32(56, 4096);
        U32(60, miniFatStart);
        U32(64, (uint)((miniFat.Count + 127) / 128));
        U32(68, 0xFFFFFFFE);
        for (var i = 0; i < 109; i++) U32(76 + 4 * i, i == 0 ? fatStart : 0xFFFFFFFF);
        return [.. header, .. sectors.ToArray()];
    }
}
