using System.Buffers.Binary;
using System.Text;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Fusion;

/// <summary>
/// Fusion の設計データ（Design1/MetaStream.dat と BulkStream.dat）。MetaStream は目録で、
/// クラス（GUID で名指す）ごとの実体の番号の一覧と、実体の番号 → BulkStream の中の位置の表を持つ。
/// BulkStream は実体の中身の並び。実体は「1（1 バイト）+ 番号（8 バイト）」で互いを指し、文字列は長さ + UTF-16 か 1 バイト文字。
/// 中身の並びは版ごとに変わるので、位置を決め打ちせず、欲しいクラスの実体を指す所と文字列だけを拾う。
/// </summary>
internal sealed class FusionStreams
{
    private const int MaxEntities = 20_000_000;

    private readonly byte[] _bulk;
    private readonly Dictionary<string, List<long>> _classes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, string> _classOf = [];
    private readonly Dictionary<long, (int Start, int End)> _ranges = [];

    private FusionStreams(byte[] bulk) => _bulk = bulk;

    public static FusionStreams Parse(byte[] meta, byte[] bulk)
    {
        var streams = new FusionStreams(bulk);
        var r = new Cursor(meta);
        r.Ascii(); // 名前（"Design"）
        r.UInt32();
        r.Wide(); // 識別子
        r.UInt32(); // 版
        r.UInt32();
        r.Ascii();
        r.UInt32();
        r.UInt32();
        r.UInt32();
        var classCount = r.UInt32();
        if (classCount > 100_000) throw Broken();
        for (var c = 0; c < classCount; c++)
        {
            var id = r.Ascii();
            r.Ascii(); // 親のクラス
            r.UInt32(); // 版
            r.Ascii(); // 部品の名前（"Body" "Component" など）
            var n = r.UInt32();
            if (n > MaxEntities || n * 8L > meta.Length - r.Position) throw Broken();
            var list = new List<long>((int)n);
            for (var i = 0; i < n; i++)
            {
                var entity = r.Int64();
                list.Add(entity);
                streams._classOf[entity] = id;
            }
            streams._classes[id] = list;
        }
        var roots = r.UInt32();
        if (roots > MaxEntities || roots * 8L > meta.Length - r.Position) throw Broken();
        r.Skip((int)roots * 8);
        var count = r.UInt32();
        if (count > MaxEntities || count * 16L > meta.Length - r.Position) throw Broken();
        var table = new List<(long Entity, long Offset)>((int)count);
        for (var i = 0; i < count; i++) table.Add((r.Int64(), r.Int64()));
        table.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
        for (var i = 0; i < table.Count; i++)
        {
            var start = table[i].Offset;
            var end = i + 1 < table.Count ? table[i + 1].Offset : bulk.Length;
            if (start < 0 || end > bulk.Length || end < start) throw Broken();
            streams._ranges[table[i].Entity] = ((int)start, (int)end);
        }
        return streams;
    }

    private static ModelLoadException Broken() => new("Fusion の設計データを読めません");

    public IReadOnlyList<long> EntitiesOf(string classId) => _classes.TryGetValue(classId, out var list) ? list : [];

    /// <summary>GUID の頭 8 文字から、目録にある正式な名前を引く。無ければ null。</summary>
    public string? FindClass(string prefix) => _classes.Keys.FirstOrDefault(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>「数（4 バイト）、続けて 目印（8 バイト）・実体の番号（8 バイト）の組」の並びを探し、目印 → 番号の表にする。</summary>
    public Dictionary<long, long> KeyPairs(long entity, string classId)
    {
        var best = new Dictionary<long, long>();
        var data = DataOf(entity);
        for (var i = 0; i + 20 <= data.Length; i++)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(data[i..]);
            if (count < 1 || count <= best.Count || i + 4 + count * 16L > data.Length) continue;
            var found = new Dictionary<long, long>();
            for (var k = 0; k < count; k++)
            {
                var key = BinaryPrimitives.ReadInt64LittleEndian(data[(i + 4 + k * 16)..]);
                var id = BinaryPrimitives.ReadInt64LittleEndian(data[(i + 12 + k * 16)..]);
                if (!Is(id, classId)) break;
                found[key] = id;
            }
            if (found.Count == count) best = found;
        }
        return best;
    }

    public ReadOnlySpan<byte> DataOf(long entity)
        => _ranges.TryGetValue(entity, out var range) ? _bulk.AsSpan(range.Start, range.End - range.Start) : [];

    /// <summary>中身のうち、指定のクラスの実体を指している所を、出てくる順に返す。</summary>
    public List<long> References(long entity, params string[] classIds)
    {
        var list = new List<long>();
        var data = DataOf(entity);
        for (var i = 0; i + 9 <= data.Length; i++)
        {
            if (data[i] != 1) continue;
            var id = BinaryPrimitives.ReadInt64LittleEndian(data[(i + 1)..]);
            if (id == entity || !_classOf.TryGetValue(id, out var type) || !Contains(classIds, type)) continue;
            list.Add(id);
            i += 8;
        }
        return list;
    }

    private static bool Contains(string[] ids, string type)
    {
        foreach (var id in ids)
        {
            if (id.Equals(type, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public bool Is(long entity, string classId) => _classOf.TryGetValue(entity, out var type) && type.Equals(classId, StringComparison.OrdinalIgnoreCase);

    /// <summary>中身の UTF-16 の文字列（長さ + 文字）を、出てくる順に返す。</summary>
    public static List<(int Offset, string Text)> WideStrings(ReadOnlySpan<byte> data)
    {
        var list = new List<(int, string)>();
        for (var i = 0; i + 6 <= data.Length; i++)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(data[i..]);
            if (length is < 1 or > 4096 || i + 4 + length * 2 > data.Length) continue;
            var body = data.Slice(i + 4, length * 2);
            var ok = true;
            for (var k = 0; k < body.Length && ok; k += 2)
            {
                var c = (char)BinaryPrimitives.ReadUInt16LittleEndian(body[k..]);
                ok = c >= ' ' && c is not ('\uFFFF' or '\uFFFE') && (c < 0x7F || c >= 0xA0) && !(length == 1 && c > 0x7F);
            }
            // 1 文字だけのものは、数が文字に見えただけのことが多い
            if (!ok || (length == 1 && !char.IsAsciiLetterOrDigit((char)body[0]))) continue;
            list.Add((i, Encoding.Unicode.GetString(body)));
            i += 3 + length * 2;
        }
        return list;
    }

    internal ref struct Cursor(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _d = data;

        public int Position { get; private set; }

        private void Need(int n)
        {
            if (n < 0 || Position + (long)n > _d.Length) throw Broken();
        }

        public uint UInt32()
        {
            Need(4);
            var v = BinaryPrimitives.ReadUInt32LittleEndian(_d[Position..]);
            Position += 4;
            return v;
        }

        public long Int64()
        {
            Need(8);
            var v = BinaryPrimitives.ReadInt64LittleEndian(_d[Position..]);
            Position += 8;
            return v;
        }

        public void Skip(int n)
        {
            Need(n);
            Position += n;
        }

        public string Ascii()
        {
            var n = UInt32();
            if (n > 4096) throw Broken();
            Need((int)n);
            var v = Encoding.Latin1.GetString(_d.Slice(Position, (int)n));
            Position += (int)n;
            return v;
        }

        public string Wide()
        {
            var n = UInt32();
            if (n > 4096) throw Broken();
            Need((int)n * 2);
            var v = Encoding.Unicode.GetString(_d.Slice(Position, (int)n * 2));
            Position += (int)n * 2;
            return v;
        }
    }
}
