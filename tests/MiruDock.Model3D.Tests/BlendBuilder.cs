using System.Text;

namespace MiruDock.Model3D.Tests;

/// <summary>
/// テスト用の小さな .blend を組み立てる（構造体の定義も付ける）。古い版の本物を同梱しないため。
/// ポインターの大きさ・バイトの並び・見出しの形を変えられる。
/// </summary>
internal sealed class BlendBuilder(int version, int pointerSize = 8, bool bigEndian = false, bool large = false)
{
    private sealed record Field(string Type, string Text, string Name, bool Pointer, int Count, int Offset, int Size);

    private readonly List<(string Name, List<Field> Fields, int Size)> _structs = [];
    private readonly Dictionary<string, int> _types = new() { ["char"] = 1, ["uchar"] = 1, ["short"] = 2, ["int"] = 4, ["float"] = 4, ["void"] = 0, ["int8_t"] = 1, ["int64_t"] = 8 };
    private readonly MemoryStream _body = new();
    private ulong _next = 0x1000;

    /// <summary>構造体を足す。fields は "float loc[3]; Object *parent" の形。</summary>
    public BlendBuilder Struct(string name, string fields)
    {
        var list = new List<Field>();
        var offset = 0;
        foreach (var part in fields.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var space = part.IndexOf(' ');
            string type = part[..space], text = part[(space + 1)..];
            var pointer = text[0] == '*';
            var count = 1;
            foreach (var dimension in text.Split('[').Skip(1)) count *= int.Parse(dimension.TrimEnd(']'));
            if (pointer) _types.TryAdd(type, 0);
            var size = (pointer ? pointerSize : _types[type]) * count;
            list.Add(new Field(type, text, text.TrimStart('*').Split('[')[0], pointer, count, offset, size));
            offset += size;
        }
        _types[name] = offset;
        _structs.Add((name, list, offset));
        return this;
    }

    public ulong NewAddress() => _next += 0x100;

    private void Number(byte[] data, int at, int size, object value)
    {
        var bits = value switch
        {
            float f => BitConverter.SingleToInt32Bits(f),
            double d => BitConverter.SingleToInt32Bits((float)d),
            ulong u => (long)u,
            _ => Convert.ToInt64(value),
        };
        for (var i = 0; i < size; i++) data[at + (bigEndian ? size - 1 - i : i)] = (byte)(bits >> 8 * i);
    }

    private void Put(byte[] data, int at, string structName, string path, object value)
    {
        var dot = path.IndexOf('.');
        var name = dot < 0 ? path : path[..dot];
        var field = _structs.Single(s => s.Name == structName).Fields.Single(f => f.Name == name);
        at += field.Offset;
        if (dot >= 0)
        {
            Put(data, at, field.Type, path[(dot + 1)..], value);
            return;
        }
        if (value is string text)
        {
            Encoding.UTF8.GetBytes(text).CopyTo(data, at);
            return;
        }
        var each = field.Size / field.Count;
        if (value is Array values)
        {
            for (var i = 0; i < values.Length; i++) Number(data, at + i * each, each, values.GetValue(i)!);
            return;
        }
        Number(data, at, each, value);
    }

    /// <summary>構造体の並びのブロックを足す。1 つ分は（欄の名前, 値）の組。</summary>
    public ulong Add(string code, string structName, ulong address, params (string Field, object Value)[][] rows)
    {
        var size = _types[structName];
        var data = new byte[size * rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            foreach (var (field, value) in rows[i]) Put(data, i * size, structName, field, value);
        }
        return Block(code, _structs.FindIndex(s => s.Name == structName), rows.Length, address, data);
    }

    /// <summary>4 バイトの数の並びのブロックを足す。</summary>
    public ulong Numbers(params float[] values) => Raw(4, values.Cast<object>().ToArray());

    public ulong Numbers(params int[] values) => Raw(4, values.Cast<object>().ToArray());

    public ulong Pointers(params ulong[] values) => Raw(pointerSize, values.Cast<object>().ToArray());

    public ulong Bytes(byte[] data) => Block("DATA", 0, 1, NewAddress(), data);

    public ulong Text(string text) => Bytes([.. Encoding.UTF8.GetBytes(text), 0]);

    private ulong Raw(int size, object[] values)
    {
        var data = new byte[size * values.Length];
        for (var i = 0; i < values.Length; i++) Number(data, i * size, size, values[i]);
        return Block("DATA", 0, 1, NewAddress(), data);
    }

    private ulong Block(string code, int structIndex, int count, ulong address, byte[] data)
    {
        var padded = new byte[data.Length + 3 & ~3];
        data.CopyTo(padded, 0);
        var head = new byte[large ? 32 : 16 + pointerSize];
        Encoding.ASCII.GetBytes(code).CopyTo(head, 0);
        if (large)
        {
            Number(head, 4, 4, structIndex);
            Number(head, 8, 8, address);
            Number(head, 16, 8, padded.Length);
            Number(head, 24, 8, count);
        }
        else
        {
            Number(head, 4, 4, padded.Length);
            Number(head, 8, pointerSize, address);
            Number(head, 8 + pointerSize, 4, structIndex);
            Number(head, 12 + pointerSize, 4, count);
        }
        _body.Write(head);
        _body.Write(padded);
        return address;
    }

    public byte[] Build()
    {
        Block("DNA1", 0, 1, NewAddress(), Dna());
        Block("ENDB", 0, 0, 0, []);
        var header = large ? $"BLENDER17-01v{version:0000}" : $"BLENDER{(pointerSize == 8 ? '-' : '_')}{(bigEndian ? 'V' : 'v')}{version:000}";
        return [.. Encoding.ASCII.GetBytes(header), .. _body.ToArray()];
    }

    private byte[] Dna()
    {
        var types = _types.Keys.ToList();
        var names = _structs.SelectMany(s => s.Fields).Select(f => f.Text).Distinct().ToList();
        var s = new MemoryStream();
        void Int(int v)
        {
            var b = new byte[4];
            Number(b, 0, 4, v);
            s.Write(b);
        }
        void Short(int v)
        {
            var b = new byte[2];
            Number(b, 0, 2, v);
            s.Write(b);
        }
        void Align()
        {
            while (s.Length % 4 != 0) s.WriteByte(0);
        }
        void Strings(string tag, List<string> list)
        {
            s.Write(Encoding.ASCII.GetBytes(tag));
            Int(list.Count);
            foreach (var text in list)
            {
                s.Write(Encoding.ASCII.GetBytes(text));
                s.WriteByte(0);
            }
            Align();
        }
        s.Write("SDNA"u8);
        Strings("NAME", names);
        Strings("TYPE", types);
        s.Write("TLEN"u8);
        foreach (var type in types) Short(_types[type]);
        Align();
        s.Write("STRC"u8);
        Int(_structs.Count);
        foreach (var (name, fields, _) in _structs)
        {
            Short(types.IndexOf(name));
            Short(fields.Count);
            foreach (var f in fields)
            {
                Short(types.IndexOf(f.Type));
                Short(names.IndexOf(f.Text));
            }
        }
        return s.ToArray();
    }
}
