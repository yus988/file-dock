using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace FileDock.Model3D.Tests;

/// <summary>
/// テスト用の FBX をその場で組み立てる（第三者のデータは使わない）。同じ節の木を、バイナリ（7.4 = 32 ビット、7.5 = 64 ビット、6.1）と ASCII で書ける。
/// 名前は「種類::名前」で書く（バイナリでは「名前\0\x01種類」に直す）。
/// </summary>
internal sealed class Fbx(string name, params object[] values)
{
    public List<Fbx> Children { get; } = [];

    public Fbx With(params Fbx[] children)
    {
        Children.AddRange(children);
        return this;
    }

    // ───────── よく使う節 ─────────

    public static Fbx P(string key, params object[] values) => new("P", [key, "", "", "A", .. values]);

    public static Fbx Properties(params Fbx[] properties) => new Fbx("Properties70").With(properties);

    public static Fbx C(long child, long parent, string? property = null)
        => property is null ? new Fbx("C", "OO", child, parent) : new Fbx("C", "OP", child, parent, property);

    public static Fbx Model(long id, string name, string type, params Fbx[] properties)
        => new Fbx("Model", id, "Model::" + name, type).With(Properties(properties));

    public static Fbx Layer(string element, string mapping, string reference, params Fbx[] data)
        => new Fbx(element, 0).With(new Fbx("MappingInformationType", mapping), new Fbx("ReferenceInformationType", reference)).With(data);

    public static Fbx Geometry(long id, double[] vertices, int[] polygons, params Fbx[] layers)
        => new Fbx("Geometry", id, "Geometry::", "Mesh").With(new Fbx("Vertices", vertices), new Fbx("PolygonVertexIndex", polygons)).With(layers);

    public static Fbx Axes(int up = 1, int upSign = 1, int front = 2, int frontSign = 1, int coord = 0, int coordSign = 1, double unit = 0.1)
        => new Fbx("GlobalSettings").With(Properties(P("UpAxis", up), P("UpAxisSign", upSign), P("FrontAxis", front), P("FrontAxisSign", frontSign),
            P("CoordAxis", coord), P("CoordAxisSign", coordSign), P("UnitScaleFactor", unit)));

    /// <summary>GlobalSettings（既定は Y が上、1 単位 = 1 mm）・Objects・Connections を並べる。</summary>
    public static Fbx[] File(Fbx[] objects, Fbx[] connections, Fbx? settings = null)
        => [settings ?? Axes(), new Fbx("Objects").With(objects), new Fbx("Connections").With(connections)];

    /// <summary>三角形 1 つ（0,0,0）（1,0,0）（0,1,0）。</summary>
    public static Fbx Triangle(long id, params Fbx[] layers) => Geometry(id, [0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, ~2], layers);

    // ───────── 書き出し ─────────

    public static byte[] Binary(int version, IEnumerable<Fbx> nodes, bool compress = true)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("Kaydara FBX Binary  \0"u8);
        w.Write((byte)0x1A);
        w.Write((byte)0);
        w.Write(version);
        var wide = version >= 7500;
        foreach (var n in nodes) n.WriteBinary(w, wide, compress && version >= 7000, scalars: version < 7000);
        w.Write(new byte[wide ? 25 : 13]);
        w.Write(new byte[160]);
        return ms.ToArray();
    }

    private void WriteBinary(BinaryWriter w, bool wide, bool compress, bool scalars)
    {
        var start = w.BaseStream.Position;
        w.Write(new byte[wide ? 24 : 12]);
        w.Write((byte)name.Length);
        w.Write(Encoding.ASCII.GetBytes(name));
        var first = w.BaseStream.Position;
        var count = 0;
        foreach (var v in values)
        {
            if (scalars && v is Array and not byte[] and var many)
            {
                // 6.1 には配列の型が無く、数を 1 つずつ並べる
                foreach (var one in many) WriteValue(w, one, false);
                count += many.Length;
                continue;
            }
            WriteValue(w, v, compress);
            count++;
        }
        var length = w.BaseStream.Position - first;
        if (Children.Count > 0)
        {
            foreach (var c in Children) c.WriteBinary(w, wide, compress, scalars);
            w.Write(new byte[wide ? 25 : 13]);
        }
        var end = w.BaseStream.Position;
        w.BaseStream.Position = start;
        foreach (var v in new[] { end, count, length })
        {
            if (wide) w.Write(v);
            else w.Write((uint)v);
        }
        w.BaseStream.Position = end;
    }

    private static void WriteValue(BinaryWriter w, object value, bool compress)
    {
        switch (value)
        {
            case int v:
                w.Write('I');
                w.Write(v);
                break;
            case long v:
                w.Write('L');
                w.Write(v);
                break;
            case double v:
                w.Write('D');
                w.Write(v);
                break;
            case float v:
                w.Write('F');
                w.Write(v);
                break;
            case string v:
                var colons = v.IndexOf("::", StringComparison.Ordinal);
                var bytes = Encoding.UTF8.GetBytes(colons < 0 ? v : v[(colons + 2)..] + "\0\x01" + v[..colons]);
                w.Write('S');
                w.Write(bytes.Length);
                w.Write(bytes);
                break;
            case byte[] v:
                w.Write('R');
                w.Write(v.Length);
                w.Write(v);
                break;
            case Array v:
                var (type, size) = v switch
                {
                    double[] => ('d', 8),
                    float[] => ('f', 4),
                    int[] => ('i', 4),
                    long[] => ('l', 8),
                    _ => throw new NotSupportedException(),
                };
                var raw = new byte[v.Length * size];
                Buffer.BlockCopy(v, 0, raw, 0, raw.Length);
                if (compress) raw = Deflate(raw);
                w.Write(type);
                w.Write(v.Length);
                w.Write(compress ? 1 : 0);
                w.Write(raw.Length);
                w.Write(raw);
                break;
            default:
                throw new NotSupportedException(value.GetType().Name);
        }
    }

    public static byte[] Deflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) z.Write(raw);
        return ms.ToArray();
    }

    /// <param name="old">6.1 の書き方（配列は値の並び。長い行は次の行の頭のカンマで続ける）。</param>
    public static byte[] Ascii(IEnumerable<Fbx> nodes, bool old = false)
    {
        var sb = new StringBuilder(old ? "; FBX 6.1.0 project file\n" : "; FBX 7.4.0 project file\n; ----\n\n");
        new Fbx("FBXHeaderExtension").With(new Fbx("FBXVersion", old ? 6100 : 7400)).WriteAscii(sb, 0, old);
        foreach (var n in nodes) n.WriteAscii(sb, 0, old);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private void WriteAscii(StringBuilder sb, int depth, bool old)
    {
        var tab = new string('\t', depth);
        sb.Append(tab).Append(name).Append(": ");
        if (values is [Array and not byte[] and var array])
        {
            var numbers = array.Cast<IFormattable>().Select(v => v.ToString(null, CultureInfo.InvariantCulture)).ToArray();
            if (old) sb.Append(string.Join("\n,", numbers.Chunk(4).Select(c => string.Join(',', c)))).Append('\n');
            else sb.Append('*').Append(numbers.Length).Append(" {\n").Append(tab).Append("\ta: ").Append(string.Join(",\n", numbers.Chunk(4).Select(c => string.Join(',', c)))).Append('\n').Append(tab).Append("}\n");
            return;
        }
        sb.Append(string.Join(", ", values.Select(v => v switch
        {
            string s => $"\"{s.Replace("\"", "&quot;")}\"",
            byte[] b => $"\n\"{Convert.ToBase64String(b)}\"",
            _ => ((IFormattable)v).ToString(null, CultureInfo.InvariantCulture),
        })));
        if (values is [byte[]]) sb.Insert(sb.ToString().LastIndexOf('\n'), ',');
        if (Children.Count > 0 || values.Length == 0)
        {
            sb.Append(" {\n");
            foreach (var c in Children) c.WriteAscii(sb, depth + 1, old);
            sb.Append(tab).Append('}');
        }
        sb.Append('\n');
    }
}
