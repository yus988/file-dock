using System.IO.Compression;
using System.Text;

namespace MiruDock.Model3D.Tests;

/// <summary>ASM のバイナリ（.smbh）を記録から組み立てる。Fusion の見本は同梱しないので、箱と円筒をここで作る。長さは cm。</summary>
internal sealed class AsmBuilder
{
    private readonly List<byte[]> _records = [];

    public int Next => _records.Count;

    private sealed class Record : IDisposable
    {
        private readonly MemoryStream _stream = new();
        private readonly BinaryWriter _w;

        /// <param name="name">"plane-surface" のような名前。- の手前は派生の印（14）、最後は 13 で書く。</param>
        public Record(string name)
        {
            _w = new BinaryWriter(_stream);
            var parts = name.Split('-');
            for (var i = 0; i < parts.Length; i++) Name(parts[i], i == parts.Length - 1);
        }

        private void Name(string text, bool last)
        {
            _w.Write((byte)(last ? 13 : 14));
            _w.Write((byte)text.Length);
            _w.Write(Encoding.ASCII.GetBytes(text));
        }

        public Record Ref(params long[] ids)
        {
            foreach (var id in ids)
            {
                _w.Write((byte)12);
                _w.Write(id);
            }
            return this;
        }

        public Record Int(long value)
        {
            _w.Write((byte)4);
            _w.Write(value);
            return this;
        }

        public Record Num(params double[] values)
        {
            foreach (var v in values)
            {
                _w.Write((byte)6);
                _w.Write(v);
            }
            return this;
        }

        public Record Bool(params bool[] values)
        {
            foreach (var v in values) _w.Write((byte)(v ? 10 : 11));
            return this;
        }

        public Record Point(double[] p) => Triple(19, p);

        public Record Vector(double[] v) => Triple(20, v);

        private Record Triple(byte tag, double[] v)
        {
            _w.Write(tag);
            foreach (var x in v) _w.Write(x);
            return this;
        }

        public byte[] End()
        {
            _w.Write((byte)17);
            return _stream.ToArray();
        }

        public void Dispose() => _w.Dispose();
    }

    private int Add(Record record)
    {
        using (record) _records.Add(record.End());
        return _records.Count - 1;
    }

    /// <summary>原点から (a, b, c) までの箱。面 6・辺 12・頂点 8。</summary>
    /// <param name="offset">ボディの置き場所（記録の transform）。null なら無し。</param>
    public int Box(long key, double a, double b, double c, double[]? offset = null)
    {
        double[][] corners = [[0, 0, 0], [a, 0, 0], [a, b, 0], [0, b, 0], [0, 0, c], [a, 0, c], [a, b, c], [0, b, c]];
        // 外から見て左回り
        (int[] Loop, double[] Normal)[] faces =
        [
            ([0, 3, 2, 1], [0, 0, -1]), ([4, 5, 6, 7], [0, 0, 1]), ([0, 1, 5, 4], [0, -1, 0]),
            ([1, 2, 6, 5], [1, 0, 0]), ([2, 3, 7, 6], [0, 1, 0]), ([3, 0, 4, 7], [-1, 0, 0]),
        ];
        var body = Next;
        // 並び: body・lump・shell・transform・面(6)・輪(6)・面の式(6)・点(8)・頂点(8)・辺(12)・線(12)・coedge(24)
        int lump = body + 1, shell = body + 2, transform = body + 3, face = body + 4, loop = face + 6, plane = loop + 6, point = plane + 6,
            vertex = point + 8, edge = vertex + 8, line = edge + 12, coedge = line + 12;
        Add(new Record("body").Ref(-1).Int(key).Ref(-1, lump, -1, offset is null ? -1 : transform));
        Add(new Record("lump").Ref(-1, -1, -1, shell, body));
        Add(new Record("shell").Ref(-1, -1, -1, -1, face, -1, lump));
        Add(new Record("transform").Ref(-1).Vector([1, 0, 0]).Vector([0, 1, 0]).Vector([0, 0, 1]).Vector(offset ?? [0, 0, 0]).Num(1).Bool(false, false, false));
        for (var f = 0; f < 6; f++) Add(new Record("face").Ref(-1, -1, f < 5 ? face + f + 1 : -1, loop + f, shell, -1, plane + f).Bool(false, false));
        for (var f = 0; f < 6; f++) Add(new Record("loop").Ref(-1, -1, -1, coedge + f * 4, face + f));
        foreach (var (l, n) in faces)
        {
            double[] p = corners[l[0]], q = corners[l[1]];
            Add(new Record("plane-surface").Ref(-1, -1).Point(p).Vector(n).Vector([q[0] - p[0], q[1] - p[1], q[2] - p[2]]).Bool(false));
        }
        foreach (var p in corners) Add(new Record("point").Ref(-1, -1).Point(p));
        for (var v = 0; v < 8; v++) Add(new Record("vertex").Ref(-1, -1, edge, point + v));
        var edges = faces.SelectMany(f => Enumerable.Range(0, 4).Select(k => (f.Loop[k], f.Loop[(k + 1) % 4])))
            .Where(e => e.Item1 < e.Item2).Distinct().ToList();
        Assert.Equal(12, edges.Count);
        for (var e = 0; e < 12; e++) Add(new Record("edge").Ref(-1, -1, vertex + edges[e].Item1).Num(0).Ref(vertex + edges[e].Item2).Num(1).Ref(coedge, line + e).Bool(false));
        foreach (var (s, t) in edges)
            Add(new Record("straight-curve").Ref(-1, -1).Point(corners[s]).Vector([corners[t][0] - corners[s][0], corners[t][1] - corners[s][1], corners[t][2] - corners[s][2]]));
        for (var f = 0; f < 6; f++)
        {
            for (var k = 0; k < 4; k++)
            {
                int s = faces[f].Loop[k], t = faces[f].Loop[(k + 1) % 4];
                var at = coedge + f * 4;
                Add(new Record("coedge").Ref(-1, -1, at + (k + 1) % 4, at + (k + 3) % 4, -1, edge + edges.IndexOf((Math.Min(s, t), Math.Max(s, t)))).Bool(s > t).Ref(loop + f, -1));
            }
        }
        return body;
    }

    /// <summary>原点から上へ立つ円筒（半径 r・高さ h）。面 3・辺 2。</summary>
    public int Cylinder(long key, double r, double h)
    {
        var body = Next;
        int lump = body + 1, shell = body + 2, face = body + 3, loop = face + 3, surface = loop + 4, point = surface + 3, vertex = point + 2,
            edge = vertex + 2, curve = edge + 2, coedge = curve + 2;
        Add(new Record("body").Ref(-1).Int(key).Ref(-1, lump, -1, -1));
        Add(new Record("lump").Ref(-1, -1, -1, shell, body));
        Add(new Record("shell").Ref(-1, -1, -1, -1, face, -1, lump));
        // 底・上・まわり。輪は 底・上・まわりの下・まわりの上
        Add(new Record("face").Ref(-1, -1, face + 1, loop, shell, -1, surface).Bool(false, false));
        Add(new Record("face").Ref(-1, -1, face + 2, loop + 1, shell, -1, surface + 1).Bool(false, false));
        Add(new Record("face").Ref(-1, -1, -1, loop + 2, shell, -1, surface + 2).Bool(false, false));
        for (var l = 0; l < 4; l++) Add(new Record("loop").Ref(-1, -1, l == 2 ? loop + 3 : -1, coedge + l, face + Math.Min(l, 2)));
        Add(new Record("plane-surface").Ref(-1, -1).Point([0, 0, 0]).Vector([0, 0, -1]).Vector([1, 0, 0]).Bool(false));
        Add(new Record("plane-surface").Ref(-1, -1).Point([0, 0, h]).Vector([0, 0, 1]).Vector([1, 0, 0]).Bool(false));
        Add(new Record("cone-surface").Ref(-1, -1).Point([0, 0, 0]).Vector([0, 0, 1]).Vector([r, 0, 0]).Num(1, 0, 1).Bool(false));
        Add(new Record("point").Ref(-1, -1).Point([r, 0, 0]));
        Add(new Record("point").Ref(-1, -1).Point([r, 0, h]));
        for (var v = 0; v < 2; v++) Add(new Record("vertex").Ref(-1, -1, edge + v, point + v));
        for (var e = 0; e < 2; e++) Add(new Record("edge").Ref(-1, -1, vertex + e).Num(0).Ref(vertex + e).Num(2 * Math.PI).Ref(coedge + e, curve + e).Bool(false));
        for (var e = 0; e < 2; e++) Add(new Record("ellipse-curve").Ref(-1, -1).Point([0, 0, e * h]).Vector([0, 0, 1]).Vector([r, 0, 0]).Num(1));
        // 底は下から見て左回り = 曲線と逆。まわりの下は曲線の向き、上は逆
        bool[] reversed = [true, false, false, true];
        for (var c = 0; c < 4; c++) Add(new Record("coedge").Ref(-1, -1, coedge + c, coedge + c, coedge + (c + 2) % 4, edge + c % 2).Bool(reversed[c]).Ref(loop + c, -1));
        return body;
    }

    /// <summary>知らない種類の記録（読み飛ばされる）。</summary>
    public void Unknown() => Add(new Record("tag-attrib").Ref(-1).Num(3.5).Bool(true).Int(7));

    /// <param name="unit">先頭に書く「1 単位が何 mm か」。</param>
    /// <param name="history">作業の履歴の記録（前の形のボディ）を後ろに足す。</param>
    public byte[] Build(double unit = 10, bool history = false)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("ASM BinaryFile8"u8);
        w.Write(23000); // 版だけ 4 バイト
        w.Write((long)_records.Count);
        w.Write(1L);
        w.Write(0L);
        foreach (var s in new[] { "MiruDock test", "ASM 230.0", "Wed Dec 30 00:00:00 2026" })
        {
            w.Write((byte)7);
            w.Write((byte)s.Length);
            w.Write(Encoding.ASCII.GetBytes(s));
        }
        foreach (var v in new[] { unit, 1e-6, 1e-10 })
        {
            w.Write((byte)6);
            w.Write(v);
        }
        foreach (var r in _records) w.Write(r);
        if (history)
        {
            using (var begin = new Record("Begin-of-ASM-History-Data")) w.Write(begin.End());
            using (var old = new Record("body")) w.Write(old.Ref(-1).Int(99).Ref(-1, -1, -1, -1).End());
            using (var end = new Record("End-of-ASM-History-Section")) w.Write(end.End());
        }
        using (var end = new Record("End-of-ASM-data")) w.Write(end.End());
        return ms.ToArray();
    }
}

/// <summary>Fusion の .f3d（zip）を組み立てる: 部品の階層・形のファイル・外観の色。</summary>
internal sealed class FusionBuilder
{
    // 本物と同じ頭の 8 文字に、試験用の続きを付けたクラスの名前
    private static string ClassId(string head) => head + "-0000-4000-8000-000000000000";

    private static readonly string Component = ClassId("E03784ED"), Occurrence = ClassId("CE2913AA"), Children = ClassId("904F885E"),
        Body = ClassId("D3937028"), Group = ClassId("CD57BC48"), Shape = ClassId("74CA4562");

    private readonly Dictionary<string, List<long>> _classes = new() { [Component] = [], [Occurrence] = [], [Children] = [], [Body] = [], [Group] = [], [Shape] = [] };
    private readonly List<(long Id, byte[] Data)> _entities = [];
    private readonly Dictionary<string, byte[]> _files = [];
    private long _next = 0x5A0001;

    /// <summary>設計データの代わりに入れる壊れた中身（あれば）。</summary>
    public byte[]? BrokenMeta { get; init; }

    private long Entity(string type, Action<BinaryWriter> write)
    {
        var id = _next++;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true)) write(w);
        _classes[type].Add(id);
        _entities.Add((id, ms.ToArray()));
        return id;
    }

    private static void Wide(BinaryWriter w, string text)
    {
        w.Write(text.Length);
        w.Write(Encoding.Unicode.GetBytes(text));
    }

    private static void Ascii(BinaryWriter w, string text)
    {
        w.Write(text.Length);
        w.Write(Encoding.ASCII.GetBytes(text));
    }

    private static void Pointer(BinaryWriter w, long id)
    {
        w.Write((byte)1);
        w.Write(id);
    }

    public long AddComponent(string name) => Entity(Component, w =>
    {
        w.Write(0);
        Wide(w, "id-" + _next);
        Wide(w, name);
    });

    /// <summary>部品に形を付ける。bodies はボディの目印と外観の識別子（無ければ null）。</summary>
    public void AddShape(long component, string file, byte[] asm, params (long Key, string? Appearance)[] bodies)
    {
        _files["Breps.BlobParts/" + file] = asm;
        var group = Entity(Group, w => Pointer(w, component));
        var ids = bodies.Select(b => (b.Key, Id: Entity(Body, w =>
        {
            w.Write(0);
            Wide(w, "Body");
            if (b.Appearance is not null) Wide(w, b.Appearance);
        }))).ToList();
        Entity(Shape, w =>
        {
            Wide(w, file);
            Pointer(w, group);
            w.Write(ids.Count);
            foreach (var (key, id) in ids)
            {
                w.Write(key);
                w.Write(id);
            }
        });
    }

    public void AddChildren(long owner, params long[] parts)
    {
        var occurrences = parts.Select(p => Entity(Occurrence, w => Pointer(w, p))).ToList();
        Entity(Children, w =>
        {
            Pointer(w, owner);
            foreach (var o in occurrences) Pointer(w, o);
        });
    }

    public void SetRoot(long component) => Entity(Occurrence, w =>
    {
        Ascii(w, "rootInstance");
        Pointer(w, component);
    });

    /// <summary>外観（.protein）。記録が 1 ページに収まらない大きさにして、ページのつながりも試す。</summary>
    public void AddAppearance(string id, double r, double g, double b)
    {
        using var record = new MemoryStream();
        using (var w = new BinaryWriter(record, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var text in new[] { "GenericSchema", id, "試験の色", id })
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                w.Write(bytes.Length);
                w.Write(bytes);
            }
            w.Write(new byte[5]);
            foreach (var v in new[] { r, g, b, 1.0 }) w.Write(v);
        }
        const int size = 48;
        var body = record.ToArray();
        var pages = (body.Length + size - 9) / (size - 8);
        using var bin = new MemoryStream();
        using (var w = new BinaryWriter(bin, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(size);
            w.Write(new byte[12]);
            for (var p = 0; p < pages; p++)
            {
                var part = body.AsSpan(p * (size - 8), Math.Min(size - 8, body.Length - p * (size - 8)));
                w.Write(p < pages - 1 ? p + 1 : -1);
                w.Write((ushort)part.Length);
                w.Write((ushort)(p == 0 ? 1 : 0));
                w.Write(part);
                w.Write(new byte[size - 8 - part.Length]);
            }
        }
        _files[$"Materials/{id}.protein"] = Zip(new() { ["Assets/InstanceProperties.bin"] = bin.ToArray() });
    }

    private static byte[] Zip(Dictionary<string, byte[]> files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        }
        return ms.ToArray();
    }

    public string Save(string path)
    {
        using var bulk = new MemoryStream();
        var offsets = new List<(long Id, long Offset)>();
        foreach (var (id, data) in _entities)
        {
            offsets.Add((id, bulk.Position));
            bulk.Write(data);
        }
        using var meta = new MemoryStream();
        using (var w = new BinaryWriter(meta, Encoding.UTF8, leaveOpen: true))
        {
            Ascii(w, "Design");
            w.Write(1);
            Wide(w, "試験の設計");
            w.Write(1);
            w.Write(0);
            Ascii(w, "x");
            w.Write(0);
            w.Write(0);
            w.Write(0);
            w.Write(_classes.Count);
            foreach (var (type, ids) in _classes)
            {
                Ascii(w, type);
                Ascii(w, string.Empty);
                w.Write(1);
                Ascii(w, "Part");
                w.Write(ids.Count);
                foreach (var id in ids) w.Write(id);
            }
            w.Write(0);
            w.Write(offsets.Count);
            foreach (var (id, offset) in offsets)
            {
                w.Write(id);
                w.Write(offset);
            }
        }
        const string root = "FusionAssetName[Active]/";
        var files = _files.ToDictionary(f => root + f.Key, f => f.Value);
        files[root + "Design1/BulkStream.dat"] = bulk.ToArray();
        files[root + "Design1/MetaStream.dat"] = BrokenMeta ?? meta.ToArray();
        File.WriteAllBytes(path, Zip(files));
        return path;
    }
}
