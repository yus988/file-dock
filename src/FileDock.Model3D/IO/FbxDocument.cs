using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace FileDock.Model3D.IO;

internal enum FbxValueKind : byte
{
    Integer,
    Real,
    /// <summary>文字列・生のバイト列・ASCII の裸の語。</summary>
    Text,
    /// <summary>バイナリの数の配列（中身は FbxNode.ReadArray で取り出す）。</summary>
    Array,
}

/// <summary>節に付いた値 1 つ。文字列と配列は、元のファイルの中の範囲だけを持つ。</summary>
internal readonly record struct FbxValue(FbxValueKind Kind, long Integer, double Real, int Offset, int Length, byte ArrayType = 0)
{
    public double Number => Kind switch
    {
        FbxValueKind.Integer => Integer,
        FbxValueKind.Real => Real,
        _ => double.NaN,
    };
}

/// <summary>
/// FBX の節（名前・値・子の節）。値は要る時に取り出す: 形の配列も動きのデータも同じ節なので、使わないものまで展開しない。
/// </summary>
internal sealed class FbxNode(FbxDocument document, string name)
{
    /// <summary>1 つずつの値として読む数の上限（6.1 は座標の 1 つ 1 つが値なので、多いものは ReadArray で読む）。</summary>
    private const int MaxValues = 64;

    private List<FbxNode>? _children;
    private FbxValue[]? _values;

    public string Name { get; } = name;

    /// <summary>値の並びのファイルの中の範囲。</summary>
    public int ValueStart { get; set; }

    public int ValueEnd { get; set; }

    /// <summary>値の数（バイナリだけ）。</summary>
    public int ValueCount { get; set; }

    public IReadOnlyList<FbxNode> Children => _children ?? (IReadOnlyList<FbxNode>)[];

    public void Add(FbxNode child) => (_children ??= []).Add(child);

    public FbxNode? Child(string name)
    {
        if (_children is null) return null;
        foreach (var c in _children)
        {
            if (c.Name == name) return c;
        }
        return null;
    }

    public FbxValue[] Values => _values ??= document.ReadValues(this, MaxValues);

    public string? Text(int index)
    {
        var v = Values;
        return index < v.Length && v[index].Kind == FbxValueKind.Text ? document.DecodeText(v[index]) : null;
    }

    /// <summary>生のバイト列（ASCII は base64 の文字列）。埋め込みの画像に使う。</summary>
    public byte[]? Bytes() => document.ReadBytes(this);

    /// <summary>数の配列。7.x の配列（圧縮あり）、ASCII の「*N { a: … }」、6.1 の値の並びのどれでも読む。途中で切れていれば、読めた分だけ。</summary>
    public T[] ReadArray<T>(CancellationToken ct) where T : unmanaged, INumber<T> => document.ReadArray<T>(this, ct);
}

/// <summary>
/// FBX のファイルを節の木にする。バイナリ（7500 から位置が 64 ビット）と ASCII の違いは、ここで吸収する。
/// 他人の作ったファイルを読むので、長さ・位置はすべてファイルの範囲に収まるかを確かめ、壊れていればそこまでの分を返す（Damaged）。
/// </summary>
internal sealed class FbxDocument
{
    private const int MaxDepth = 64;
    private const int MaxNodes = 8_000_000;
    /// <summary>1 つの配列を展開した大きさの上限。上限の 2,000 万三角形の頂点（倍精度）が入る大きさ。</summary>
    private const long MaxArrayBytes = 1L << 30;
    /// <summary>展開した大きさの合計の上限（小さなファイルに、展開すると大きくなる配列を並べたものに備える）。</summary>
    private const long MaxTotalArrayBytes = 8L << 30;
    /// <summary>zlib（deflate）が縮められる限界の倍率。これより大きく展開されるという宣言は嘘。</summary>
    private const long MaxDeflateRatio = 1040;

    private static readonly byte[] Magic = "Kaydara FBX Binary  \0"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly byte[] _data;
    private readonly CancellationToken _ct;
    /// <summary>数が大きい桁から並ぶファイル（昔の Mac などで作ったもの）。</summary>
    private readonly bool _bigEndian;
    private int _nodeCount;
    private long _expanded;

    private FbxDocument(byte[] data, bool binary, bool bigEndian, CancellationToken ct)
    {
        _data = data;
        _ct = ct;
        IsBinary = binary;
        _bigEndian = bigEndian;
        Root = new FbxNode(this, string.Empty);
    }

    public bool IsBinary { get; }

    /// <summary>7400 など。ASCII で書いていなければ 0。</summary>
    public int Version { get; private set; }

    public FbxNode Root { get; }

    /// <summary>途中が壊れている・切れているため、読めた分だけになった。</summary>
    public bool Damaged { get; set; }

    public static FbxDocument Parse(byte[] data, CancellationToken ct)
    {
        if (data.AsSpan().StartsWith(Magic) && data.Length >= 27)
        {
            var doc = new FbxDocument(data, true, data[22] == 1, ct);
            doc.Version = (int)doc.UInt32(data.AsSpan(23));
            doc.ParseBinary(doc.Root, 27, data.Length, doc.Version >= 7500, 0);
            return doc;
        }
        var head = data.AsSpan(0, Math.Min(data.Length, 4096));
        if (!head.Contains((byte)0) && (head.IndexOf("FBXHeaderExtension"u8) >= 0 || (head.IndexOf("; FBX"u8) is >= 0 and < 8)))
        {
            var doc = new FbxDocument(data, false, false, ct);
            var pos = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
            doc.ParseAscii(doc.Root, ref pos, 0, keep: true);
            if (doc.Root.Child("FBXHeaderExtension")?.Child("FBXVersion")?.Values is [{ Kind: FbxValueKind.Integer } v, ..]) doc.Version = (int)Math.Clamp(v.Integer, 0, 100_000);
            return doc;
        }
        throw new ModelLoadException("FBX（3D モデル）の形式ではありません");
    }

    /// <summary>形に関係の無い、数の多い節（動き）は木に入れない。</summary>
    private static bool IsSkipped(string name, int depth)
        => depth == 0 ? name == "Takes" : depth == 1 && name is "AnimationCurve" or "AnimationCurveNode";

    // ───────── バイナリ ─────────

    /// <returns>終わりの印（空の節）まで読めたら true。</returns>
    private bool ParseBinary(FbxNode parent, int pos, int end, bool wide, int depth)
    {
        var header = wide ? 25 : 13;
        while (true)
        {
            if (pos > end - header) return Fail();
            if ((++_nodeCount & 0xFFF) == 0) _ct.ThrowIfCancellationRequested();
            var span = _data.AsSpan(pos);
            ulong nodeEnd, count, length;
            if (wide)
            {
                nodeEnd = UInt64(span);
                count = UInt64(span[8..]);
                length = UInt64(span[16..]);
            }
            else
            {
                nodeEnd = UInt32(span);
                count = UInt32(span[4..]);
                length = UInt32(span[8..]);
            }
            int nameLength = span[header - 1];
            if (nodeEnd == 0) return true;
            var valueStart = pos + header + nameLength;
            if (_nodeCount > MaxNodes || depth >= MaxDepth || valueStart > end || nodeEnd < (ulong)valueStart || length > (ulong)(end - valueStart)) return Fail();

            var cut = nodeEnd > (ulong)end;
            if (cut) Damaged = true;
            var childEnd = cut ? end : (int)nodeEnd;
            var valueEnd = valueStart + (int)length;
            if (valueEnd > childEnd) return Fail();
            var name = Encoding.ASCII.GetString(_data, pos + header, nameLength);
            if (!IsSkipped(name, depth))
            {
                var node = new FbxNode(this, name) { ValueStart = valueStart, ValueEnd = valueEnd, ValueCount = (int)Math.Min(count, length) };
                parent.Add(node);
                if (valueEnd < childEnd) ParseBinary(node, valueEnd, childEnd, wide, depth + 1);
            }
            if (cut) return false;
            pos = childEnd;
        }

        bool Fail()
        {
            Damaged = true;
            return false;
        }
    }

    /// <summary>値を 1 つ読んで pos を進める。壊れていれば false。</summary>
    private bool NextBinary(ref int pos, int end, out FbxValue value)
    {
        value = default;
        if (pos >= end) return false;
        var type = _data[pos++];
        var span = _data.AsSpan(pos, end - pos);
        int size;
        switch (type)
        {
            case (byte)'Y' when span.Length >= (size = 2):
                value = Integer(_bigEndian ? BinaryPrimitives.ReadInt16BigEndian(span) : BinaryPrimitives.ReadInt16LittleEndian(span));
                break;
            case (byte)'C' or (byte)'B' when span.Length >= (size = 1):
                value = Integer(span[0]);
                break;
            case (byte)'I' when span.Length >= (size = 4):
                value = Integer((int)UInt32(span));
                break;
            case (byte)'L' when span.Length >= (size = 8):
                value = Integer((long)UInt64(span));
                break;
            case (byte)'F' when span.Length >= (size = 4):
                value = new FbxValue(FbxValueKind.Real, 0, BitConverter.UInt32BitsToSingle(UInt32(span)), 0, 0);
                break;
            case (byte)'D' when span.Length >= (size = 8):
                value = new FbxValue(FbxValueKind.Real, 0, BitConverter.UInt64BitsToDouble(UInt64(span)), 0, 0);
                break;
            case (byte)'S' or (byte)'R' when span.Length >= 4:
            {
                var length = UInt32(span);
                if (length > (uint)(span.Length - 4)) return false;
                value = new FbxValue(FbxValueKind.Text, 0, 0, pos + 4, (int)length);
                size = 4 + (int)length;
                break;
            }
            case (byte)'f' or (byte)'d' or (byte)'l' or (byte)'i' or (byte)'b' or (byte)'c' when span.Length >= 12:
            {
                var length = UInt32(span);
                var encoding = UInt32(span[4..]);
                var stored = encoding == 0 ? (long)length * ElementSize(type) : UInt32(span[8..]);
                if (length > int.MaxValue || stored > span.Length - 12)
                {
                    // 途中で切れた配列は、入っている分だけ読めるように範囲を縮める
                    Damaged = true;
                    stored = span.Length - 12;
                }
                value = new FbxValue(FbxValueKind.Array, Math.Min(length, int.MaxValue), encoding, pos + 12, (int)stored, type);
                size = 12 + (int)stored;
                break;
            }
            default:
                return false;
        }
        pos += size;
        return true;

        static FbxValue Integer(long v) => new(FbxValueKind.Integer, v, 0, 0, 0);
    }

    private uint UInt32(ReadOnlySpan<byte> s) => _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s);

    private ulong UInt64(ReadOnlySpan<byte> s) => _bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(s) : BinaryPrimitives.ReadUInt64LittleEndian(s);

    private static int ElementSize(byte type) => type switch
    {
        (byte)'d' or (byte)'l' => 8,
        (byte)'f' or (byte)'i' => 4,
        _ => 1,
    };

    // ───────── ASCII ─────────

    /// <summary>「名前: 値, 値 { 子 }」の並び。値はここでは範囲だけを覚える。</summary>
    private void ParseAscii(FbxNode parent, ref int pos, int depth, bool keep)
    {
        while (true)
        {
            SkipSpace(ref pos, stopAtLineEnd: false);
            if (pos >= _data.Length)
            {
                if (depth > 0) Damaged = true;
                return;
            }
            if (_data[pos] == '}')
            {
                pos++;
                if (depth > 0) return;
                Damaged = true;
                continue;
            }
            var nameStart = pos;
            while (pos < _data.Length && _data[pos] is not ((byte)':' or (byte)'\n' or (byte)'{' or (byte)'}' or (byte)'"')) pos++;
            if (pos >= _data.Length || _data[pos] != ':' || pos - nameStart > 255 || ++_nodeCount > MaxNodes || depth >= MaxDepth)
            {
                Damaged = true;
                pos = _data.Length;
                return;
            }
            if ((_nodeCount & 0xFFF) == 0) _ct.ThrowIfCancellationRequested();
            var name = Encoding.ASCII.GetString(_data, nameStart, pos - nameStart).Trim();
            pos++;
            var keepNode = keep && !IsSkipped(name, depth);
            var node = new FbxNode(this, name) { ValueStart = pos };
            SkipAsciiValues(ref pos);
            node.ValueEnd = pos;
            if (keepNode) parent.Add(node);
            SkipSpace(ref pos, stopAtLineEnd: false);
            if (pos < _data.Length && _data[pos] == '{')
            {
                pos++;
                ParseAscii(node, ref pos, depth + 1, keepNode);
            }
        }
    }

    /// <summary>値の並びの終わりまで進める。行の終わりで終わるが、カンマの後と、カンマや数で始まる次の行（6.1）は続き。</summary>
    private void SkipAsciiValues(ref int pos)
    {
        var comma = false;
        while (true)
        {
            SkipSpace(ref pos, stopAtLineEnd: !comma);
            if (pos >= _data.Length) return;
            var c = _data[pos];
            if (c == '\n')
            {
                var next = pos;
                SkipSpace(ref next, stopAtLineEnd: false);
                // 名前の後で改行してから値を並べる書き方もある（6.1 の Key:）。名前は数字や引用符では始まらない
                if (next >= _data.Length || !(char.IsAsciiDigit((char)_data[next]) || _data[next] is (byte)',' or (byte)'-' or (byte)'"')) return;
                pos = next;
                continue;
            }
            if (c is (byte)'{' or (byte)'}') return;
            if (c == ',')
            {
                comma = true;
                pos++;
                continue;
            }
            comma = false;
            if (c == '"')
            {
                var close = _data.AsSpan(pos + 1).IndexOf((byte)'"');
                if (close < 0)
                {
                    Damaged = true;
                    pos = _data.Length;
                    return;
                }
                pos += close + 2;
            }
            else
            {
                pos = TokenEnd(pos, _data.Length);
            }
        }
    }

    private int TokenEnd(int pos, int end)
    {
        while (pos < end && _data[pos] is not ((byte)',' or (byte)'\n' or (byte)'\r' or (byte)' ' or (byte)'\t' or (byte)'{' or (byte)'}' or (byte)'"')) pos++;
        return pos;
    }

    private void SkipSpace(ref int pos, bool stopAtLineEnd)
    {
        while (pos < _data.Length)
        {
            var c = _data[pos];
            if (c == ';')
            {
                var line = _data.AsSpan(pos).IndexOf((byte)'\n');
                pos = line < 0 ? _data.Length : pos + line;
                continue;
            }
            if (c is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') || (c == '\n' && stopAtLineEnd)) return;
            pos++;
        }
    }

    /// <summary>値の範囲の中の次の値の位置（引用符の中身は含めない）。</summary>
    private bool NextAscii(ref int pos, int end, out int start, out int length, out bool quoted)
    {
        while (pos < end)
        {
            var before = pos;
            SkipSpace(ref pos, stopAtLineEnd: false);
            if (pos < end && _data[pos] == ',') pos++;
            if (pos == before) break;
        }
        start = pos;
        length = 0;
        quoted = false;
        if (pos >= end) return false;
        if (_data[pos] == '"')
        {
            quoted = true;
            start = pos + 1;
            var close = _data.AsSpan(start, end - start).IndexOf((byte)'"');
            length = close < 0 ? end - start : close;
            pos = Math.Min(end, start + length + 1);
            return true;
        }
        pos = TokenEnd(pos, end);
        length = pos - start;
        return length > 0;
    }

    // ───────── 値 ─────────

    public FbxValue[] ReadValues(FbxNode node, int max)
    {
        var list = new List<FbxValue>();
        var pos = node.ValueStart;
        if (IsBinary)
        {
            for (var i = 0; i < node.ValueCount && list.Count < max; i++)
            {
                if (!NextBinary(ref pos, node.ValueEnd, out var v))
                {
                    Damaged = true;
                    break;
                }
                list.Add(v);
            }
            return [.. list];
        }
        while (list.Count < max && NextAscii(ref pos, node.ValueEnd, out var start, out var length, out var quoted))
        {
            var token = _data.AsSpan(start, length);
            if (!quoted && Utf8Parser.TryParse(token, out long integer, out var used) && used == length) list.Add(new FbxValue(FbxValueKind.Integer, integer, 0, start, length));
            else if (!quoted && Utf8Parser.TryParse(token, out double real, out used) && used == length) list.Add(new FbxValue(FbxValueKind.Real, 0, real, start, length));
            else list.Add(new FbxValue(FbxValueKind.Text, 0, 0, start, length));
        }
        return [.. list];
    }

    public string DecodeText(FbxValue value)
    {
        if (value.Length > 1 << 16) return string.Empty;
        string s;
        try
        {
            s = StrictUtf8.GetString(_data, value.Offset, value.Length);
        }
        catch (DecoderFallbackException)
        {
            // 古いファイルは、作った PC の文字コードで書かれている（何かは書いていない）
            s = Encoding.Latin1.GetString(_data, value.Offset, value.Length);
        }
        return IsBinary ? s : s.Replace("&quot;", "\"", StringComparison.Ordinal);
    }

    public byte[]? ReadBytes(FbxNode node)
    {
        if (IsBinary)
        {
            return node.Values is [{ Kind: FbxValueKind.Text, Length: > 0 } v, ..] ? _data.AsSpan(v.Offset, v.Length).ToArray() : null;
        }
        // ASCII は base64。長いものは、いくつもの文字列に分かれている
        using var ms = new MemoryStream();
        var pos = node.ValueStart;
        while (NextAscii(ref pos, node.ValueEnd, out var start, out var length, out var quoted))
        {
            if (!quoted) continue;
            var buffer = new byte[Base64.GetMaxDecodedFromUtf8Length(length)];
            if (Base64.DecodeFromUtf8(_data.AsSpan(start, length), buffer, out _, out var written) != System.Buffers.OperationStatus.Done) return null;
            ms.Write(buffer, 0, written);
        }
        return ms.Length == 0 ? null : ms.ToArray();
    }

    public T[] ReadArray<T>(FbxNode node, CancellationToken ct) where T : unmanaged, INumber<T>
    {
        if (!IsBinary)
        {
            // 7.x の「*個数 { a: 1,2,3 }」。個数は当てにせず、並んでいる分を読む
            var source = node.Child("a") is { } a ? a : node;
            return ReadAsciiNumbers<T>(source, ct);
        }
        if (node.Values is [{ Kind: FbxValueKind.Array } array, ..]) return ReadBinaryArray<T>(array, ct);
        var result = new T[Math.Min(node.ValueCount, node.ValueEnd - node.ValueStart)];
        var pos = node.ValueStart;
        for (var i = 0; i < result.Length; i++)
        {
            if ((i & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!NextBinary(ref pos, node.ValueEnd, out var v))
            {
                Damaged = true;
                Array.Resize(ref result, i);
                break;
            }
            result[i] = v.Kind == FbxValueKind.Integer ? T.CreateSaturating(v.Integer) : T.CreateSaturating(v.Number);
        }
        return result;
    }

    private T[] ReadAsciiNumbers<T>(FbxNode node, CancellationToken ct) where T : unmanaged, INumber<T>
    {
        var list = new List<T>();
        var pos = node.ValueStart;
        while (NextAscii(ref pos, node.ValueEnd, out var start, out var length, out _))
        {
            if ((list.Count & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
            var token = _data.AsSpan(start, length);
            // 数でないもの（-1.#IND など）は、並びがずれないように「数でない値」として入れる
            if (!Utf8Parser.TryParse(token, out double v, out var used) || used != length)
                v = double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var slow) ? slow : double.NaN;
            list.Add(T.CreateSaturating(v));
        }
        return [.. list];
    }

    private T[] ReadBinaryArray<T>(FbxValue array, CancellationToken ct) where T : unmanaged, INumber<T>
    {
        var size = ElementSize(array.ArrayType);
        var count = array.Integer;
        var compressed = array.Real != 0;
        var possible = (compressed ? array.Length * MaxDeflateRatio : array.Length) / size;
        if (count > possible)
        {
            Damaged = true;
            count = possible;
        }
        if (count * size > MaxArrayBytes || (_expanded += count * size) > MaxTotalArrayBytes)
            throw new ModelLoadException("FBX の中のデータが大きすぎるため表示しません");
        var result = new T[count];
        var done = 0;
        using var raw = new MemoryStream(_data, array.Offset, array.Length, writable: false);
        using Stream stream = compressed ? new ZLibStream(raw, CompressionMode.Decompress) : raw;
        var buffer = new byte[1 << 16];
        try
        {
            while (done < result.Length)
            {
                ct.ThrowIfCancellationRequested();
                var want = (int)Math.Min(buffer.Length, (long)(result.Length - done) * size);
                var got = stream.ReadAtLeast(buffer.AsSpan(0, want), want, throwOnEndOfStream: false);
                var n = got / size;
                if (_bigEndian && size > 1)
                {
                    for (var i = 0; i < n; i++) buffer.AsSpan(i * size, size).Reverse();
                }
                Convert(buffer.AsSpan(0, n * size), array.ArrayType, result.AsSpan(done, n));
                done += n;
                if (got < want) break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            Damaged = true;
        }
        if (done < result.Length)
        {
            Damaged = true;
            Array.Resize(ref result, done);
        }
        return result;
    }

    private static void Convert<T>(ReadOnlySpan<byte> source, byte type, Span<T> target) where T : unmanaged, INumber<T>
    {
        switch (type)
        {
            case (byte)'d':
                Each(MemoryMarshal.Cast<byte, double>(source), target);
                break;
            case (byte)'f':
                Each(MemoryMarshal.Cast<byte, float>(source), target);
                break;
            case (byte)'l':
                Each(MemoryMarshal.Cast<byte, long>(source), target);
                break;
            case (byte)'i':
                Each(MemoryMarshal.Cast<byte, int>(source), target);
                break;
            default:
                Each(source, target);
                break;
        }

        static void Each<S>(ReadOnlySpan<S> from, Span<T> to) where S : unmanaged, INumber<S>
        {
            for (var i = 0; i < to.Length; i++) to[i] = T.CreateSaturating(from[i]);
        }
    }
}
