using System.Buffers.Binary;
using System.Text;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Acis;

internal enum AcisTokenKind : byte
{
    Integer,
    Double,
    Text,
    /// <summary>記録の種類の名前・曲線や曲面の種類の名前（"cone" "surface" など）。</summary>
    Name,
    /// <summary>ほかの記録を指す番号（-1 は無し）。</summary>
    Reference,
    /// <summary>列挙の番号（開閉など）。</summary>
    Enumeration,
    True,
    False,
    Begin,
    End,
    Point,
    Vector,
    PointUv,
}

internal readonly record struct AcisToken(AcisTokenKind Kind, long Integer, double X, double Y, double Z, string? Text)
{
    public Vec3 Vector => new(X, Y, Z);
}

/// <summary>
/// ACIS・Autodesk ShapeManager（ASM）の形のデータ（バイナリ。.sab .smb .smbh）。Fusion の .f3d の中身がこの形式。
/// 先頭に「ASM BinaryFile8」のような印（末尾の 4・8 は整数の幅）、続けて記録が並び、記録は番号で互いを指す。
/// 値の前に 1 バイトの型の印が付くので、知らない種類の記録も読み飛ばせる。
/// 記録の位置だけを先に控え、中身は使うときに読む（形に関係のない属性の記録が多いため）。
/// </summary>
internal sealed class AcisFile
{
    private const int MaxRecords = 20_000_000;

    private readonly byte[] _data;
    private readonly int _intSize;
    private readonly int[] _start;
    private readonly string[] _names;
    private readonly int[] _subtypes;

    private AcisFile(byte[] data, int intSize, int[] start, string[] names, int[] subtypes, double millimeters, int activeCount)
    {
        _subtypes = subtypes;
        _data = data;
        _intSize = intSize;
        _start = start;
        _names = names;
        MillimetersPerUnit = millimeters;
        ActiveCount = activeCount;
    }

    /// <summary>1 単位が何 mm か（Fusion は cm なので 10）。</summary>
    public double MillimetersPerUnit { get; }

    public int Count => _names.Length;

    /// <summary>今の形の記録の数（この後ろに、作業の履歴の記録が続くことがある）。</summary>
    public int ActiveCount { get; }

    public string NameOf(int index) => (uint)index < (uint)_names.Length ? _names[index] : string.Empty;

    public static bool LooksLike(ReadOnlySpan<byte> head)
        => head.StartsWith("ASM BinaryFile"u8) || head.StartsWith("ACIS BinaryFile"u8);

    /// <param name="millimeters">1 単位が何 mm か。null なら先頭に書いてある値（Fusion は履歴付きのファイルに違う値を書くので、10 を渡す）。</param>
    public static AcisFile Parse(byte[] data, double? millimeters = null, CancellationToken ct = default)
    {
        if (!LooksLike(data)) throw new ModelLoadException("形のデータ（ACIS・ASM）として読めません");
        var mark = data.AsSpan().StartsWith("ASM"u8) ? 14 : 15;
        if (data.Length < mark + 40) throw new ModelLoadException("形のデータが途中で切れています");
        var intSize = data[mark] switch
        {
            (byte)'4' => 4,
            (byte)'8' => 8,
            _ => throw new ModelLoadException("対応していない版の形のデータです"),
        };
        // 印の後: 版（4 バイト）・記録の数・もとになる記録の数・旗。幅は整数の幅に従う
        var p = mark + 1 + 4 * intSize;
        // 8 バイトの形式は版だけ 4 バイトで書くものがある。文字列の印（7）が来る位置で決める
        if (p >= data.Length || data[p] != 7) p = mark + 1 + 4 + 3 * intSize;
        if (p >= data.Length || data[p] != 7) p = FindHeaderText(data, mark + 1);

        var reader = new TokenReader(data, intSize, p);
        // 作ったソフト・ACIS の版・日付・1 単位の mm・許容差 2 つ
        for (var i = 0; i < 3; i++) reader.Expect(AcisTokenKind.Text);
        var unit = reader.Expect(AcisTokenKind.Double).X;
        reader.Expect(AcisTokenKind.Double);
        reader.Expect(AcisTokenKind.Double);
        if (!double.IsFinite(unit) || unit <= 0) unit = 1;

        var starts = new List<int>();
        var names = new List<string>();
        var subtypes = new List<int>();
        var pool = new Dictionary<string, string>(StringComparer.Ordinal);
        var active = -1;
        while (reader.Position < data.Length)
        {
            if ((starts.Count & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (starts.Count > MaxRecords) throw new ModelLoadException("形のデータの記録が多すぎます");
            starts.Add(reader.Position);
            var name = reader.ReadRecordName();
            if (name.StartsWith("End-of-", StringComparison.Ordinal) && !name.Contains("History", StringComparison.Ordinal))
            {
                starts.RemoveAt(starts.Count - 1);
                break;
            }
            if (active < 0 && name.StartsWith("Begin-of-", StringComparison.Ordinal)) active = names.Count;
            if (!pool.TryGetValue(name, out var pooled)) pool[name] = pooled = name;
            names.Add(pooled);
            if (!reader.SkipToRecordEnd(subtypes)) break;
        }
        return new AcisFile(data, intSize, [.. starts], [.. names], [.. subtypes], millimeters ?? unit, active < 0 ? names.Count : active);
    }

    private static int FindHeaderText(byte[] data, int from)
    {
        for (var i = from; i < Math.Min(data.Length - 2, from + 64); i++)
        {
            if (data[i] != 7 || data[i + 1] < 4 || i + 2 + data[i + 1] > data.Length) continue;
            var printable = true;
            for (var k = 0; k < data[i + 1] && printable; k++) printable = data[i + 2 + k] is >= 0x20 and < 0x7F;
            if (printable) return i;
        }
        throw new ModelLoadException("形のデータの先頭を読めません");
    }

    /// <summary>記録の中身（種類の名前の後から、記録の終わりまで）。</summary>
    public List<AcisToken> Read(int index)
    {
        var list = new List<AcisToken>();
        if ((uint)index >= (uint)_start.Length) return list;
        var reader = new TokenReader(_data, _intSize, _start[index]);
        reader.ReadRecordName();
        while (reader.TryRead(out var token)) list.Add(token);
        return list;
    }

    /// <summary>番号で指された曲線・曲面の定義（{ から対の } まで）。無ければ空。</summary>
    public List<AcisToken> ReadSubtype(long index)
    {
        var list = new List<AcisToken>();
        if (index < 0 || index >= _subtypes.Length) return list;
        var reader = new TokenReader(_data, _intSize, _subtypes[index]);
        var depth = 0;
        while (reader.TryRead(out var token))
        {
            list.Add(token);
            if (token.Kind == AcisTokenKind.Begin) depth++;
            else if (token.Kind == AcisTokenKind.End && --depth == 0) break;
        }
        return list;
    }

    private ref struct TokenReader(ReadOnlySpan<byte> data, int intSize, int position)
    {
        private readonly ReadOnlySpan<byte> _d = data;

        public int Position { get; private set; } = position;

        public AcisToken Expect(AcisTokenKind kind)
        {
            if (!TryRead(out var token) || token.Kind != kind) throw new ModelLoadException("形のデータの先頭を読めません");
            return token;
        }

        /// <summary>種類の名前（"cone-surface" のように、派生の側から - でつなぐ）。</summary>
        public string ReadRecordName()
        {
            string? name = null;
            while (Position < _d.Length && _d[Position] is 13 or 14)
            {
                var last = _d[Position] == 13;
                Position++;
                var text = ShortText();
                name = name is null ? text : name + "-" + text;
                if (last) break;
            }
            return name ?? string.Empty;
        }

        /// <summary>記録の終わりの印の後ろまで進める。データが切れていたら false。</summary>
        /// <param name="subtypes">曲線・曲面の定義（{ 種類の名前 … }）の始まりの位置を、出てきた順に足す。後の記録は「ref 番号」でこれを指す。</param>
        public bool SkipToRecordEnd(List<int> subtypes)
        {
            while (Position < _d.Length)
            {
                var tag = _d[Position];
                if (tag == 17)
                {
                    Position++;
                    return true;
                }
                if (tag == 15 && Position + 5 < _d.Length && _d[Position + 1] is 13 or 14
                    && !(_d[Position + 2] == 3 && _d.Slice(Position + 3, 3).SequenceEqual("ref"u8)))
                    subtypes.Add(Position);
                if (!Skip(tag)) return false;
            }
            return false;
        }

        private bool Skip(byte tag)
        {
            Position++;
            int length;
            switch (tag)
            {
                case 2: length = 1; break;
                case 3: length = 2; break;
                case 4 or 12 or 21: length = intSize; break;
                case 5: length = 4; break;
                case 6 or 23: length = 8; break;
                case 10 or 11 or 15 or 16: length = 0; break;
                case 7 or 13 or 14:
                    if (Position >= _d.Length) return false;
                    length = 1 + _d[Position];
                    break;
                case 8:
                    if (Position + 2 > _d.Length) return false;
                    length = 2 + BinaryPrimitives.ReadUInt16LittleEndian(_d[Position..]);
                    break;
                case 9 or 18:
                    if (Position + 4 > _d.Length) return false;
                    var n = BinaryPrimitives.ReadInt32LittleEndian(_d[Position..]);
                    if (n < 0 || n > _d.Length) return false;
                    length = 4 + n;
                    break;
                case 19 or 20: length = 24; break;
                case 22: length = 16; break;
                default: throw new ModelLoadException($"形のデータに知らない値の種類があります（{tag}）");
            }
            if (Position + length > _d.Length) return false;
            Position += length;
            return true;
        }

        /// <summary>次の値。記録の終わりなら false（終わりの印は読んで進む）。</summary>
        public bool TryRead(out AcisToken token)
        {
            token = default;
            if (Position >= _d.Length) return false;
            var tag = _d[Position];
            var start = Position;
            if (tag == 17)
            {
                Position++;
                return false;
            }
            if (!Skip(tag)) return false;
            var body = _d[(start + 1)..Position];
            token = tag switch
            {
                2 => new(AcisTokenKind.Integer, body[0], 0, 0, 0, null),
                3 => new(AcisTokenKind.Integer, BinaryPrimitives.ReadInt16LittleEndian(body), 0, 0, 0, null),
                4 => new(AcisTokenKind.Integer, Int(body), 0, 0, 0, null),
                5 => new(AcisTokenKind.Double, 0, BinaryPrimitives.ReadSingleLittleEndian(body), 0, 0, null),
                6 => new(AcisTokenKind.Double, 0, BinaryPrimitives.ReadDoubleLittleEndian(body), 0, 0, null),
                7 => new(AcisTokenKind.Text, 0, 0, 0, 0, Encoding.UTF8.GetString(body[1..])),
                8 => new(AcisTokenKind.Text, 0, 0, 0, 0, Encoding.UTF8.GetString(body[2..])),
                9 or 18 => new(AcisTokenKind.Text, 0, 0, 0, 0, Encoding.UTF8.GetString(body[4..])),
                10 => new(AcisTokenKind.True, 1, 0, 0, 0, null),
                11 => new(AcisTokenKind.False, 0, 0, 0, 0, null),
                12 => new(AcisTokenKind.Reference, Int(body), 0, 0, 0, null),
                13 or 14 => new(AcisTokenKind.Name, 0, 0, 0, 0, Encoding.Latin1.GetString(body[1..])),
                15 => new(AcisTokenKind.Begin, 0, 0, 0, 0, null),
                16 => new(AcisTokenKind.End, 0, 0, 0, 0, null),
                19 => new(AcisTokenKind.Point, 0, D(body, 0), D(body, 8), D(body, 16), null),
                20 => new(AcisTokenKind.Vector, 0, D(body, 0), D(body, 8), D(body, 16), null),
                21 => new(AcisTokenKind.Enumeration, Int(body), 0, 0, 0, null),
                22 => new(AcisTokenKind.PointUv, 0, D(body, 0), D(body, 8), 0, null),
                _ => new(AcisTokenKind.Integer, BinaryPrimitives.ReadInt64LittleEndian(body), 0, 0, 0, null),
            };
            return true;
        }

        private readonly long Int(ReadOnlySpan<byte> body)
            => intSize == 8 ? BinaryPrimitives.ReadInt64LittleEndian(body) : BinaryPrimitives.ReadInt32LittleEndian(body);

        private static double D(ReadOnlySpan<byte> body, int offset) => BinaryPrimitives.ReadDoubleLittleEndian(body[offset..]);

        private string ShortText()
        {
            if (Position >= _d.Length) throw new ModelLoadException("形のデータが途中で切れています");
            int length = _d[Position];
            if (Position + 1 + length > _d.Length) throw new ModelLoadException("形のデータが途中で切れています");
            var text = Encoding.Latin1.GetString(_d.Slice(Position + 1, length));
            Position += 1 + length;
            return text;
        }
    }
}

/// <summary>倍精度の 3 次元のベクトル（形のデータの精度を保つため。System.Numerics は単精度）。</summary>
internal readonly record struct Vec3(double X, double Y, double Z)
{
    public static readonly Vec3 Zero = new(0, 0, 0);

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);

    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public double Dot(Vec3 b) => X * b.X + Y * b.Y + Z * b.Z;

    public Vec3 Cross(Vec3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);

    public double Length => Math.Sqrt(Dot(this));

    public Vec3 Unit()
    {
        var l = Length;
        return l > 1e-300 ? this * (1 / l) : new Vec3(0, 0, 1);
    }

    /// <summary>この向きに直交する単位ベクトル（どれでもよい 1 つ）。</summary>
    public Vec3 AnyPerpendicular()
    {
        var a = Math.Abs(X) < 0.9 * Length ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
        return Cross(a).Unit();
    }

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}
