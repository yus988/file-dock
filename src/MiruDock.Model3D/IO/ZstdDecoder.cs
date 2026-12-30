using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace MiruDock.Model3D.IO;

/// <summary>
/// zstd（RFC 8878）の展開だけをする読み取り専用のストリーム。.NET 9 に zstd が無いので自前で持つ（Blender 3.0 以降の .blend の既定の圧縮）。
/// 複数のフレームと、読み飛ばすフレーム（Blender が付ける位置の表など）に対応する。辞書は使えない。チェックサムは確かめずに読み飛ばす。
/// 壊れた入力は InvalidDataException。窓（さかのぼれる範囲）の分だけを持つので、展開後の大きさに関係なくメモリは増えない。
/// </summary>
internal sealed class ZstdDecoder : Stream
{
    public const uint FrameMagic = 0xFD2FB528;

    /// <summary>窓の上限。zstd の道具の --long=27 まで（悪意のあるファイルに大きなメモリを取らせない）。</summary>
    private const long MaxWindow = 128L << 20;

    private const int MaxBlock = 128 << 10;

    private readonly Stream _input;
    private readonly bool _leaveOpen;

    // 展開したもの: [_read, _written) がまだ渡していない分、その前が窓
    private byte[] _out = new byte[MaxBlock * 4];
    private int _read;
    private int _written;
    private int _frameStart;
    private long _window;
    private int _blockMax;
    private bool _inFrame;
    private bool _checksum;
    private bool _end;

    // ビットの読み取りは 8 バイトずつなので、後ろに 0 の余白を置く
    private readonly byte[] _block = new byte[MaxBlock + 16];
    private readonly byte[] _literals = new byte[MaxBlock];

    // フレームの中で引き継ぐもの
    private readonly ushort[] _huffman = new ushort[1 << HuffmanMaxBits];
    private int _huffmanBits;
    private readonly FseTable _ll = new(9);
    private readonly FseTable _of = new(8);
    private readonly FseTable _ml = new(9);
    private readonly FseTable _weightsTable = new(6);
    private readonly uint[] _rep = new uint[3];

    public ZstdDecoder(Stream input, bool leaveOpen = false)
    {
        _input = input;
        _leaveOpen = leaveOpen;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen) _input.Dispose();
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0) return 0;
        while (_read == _written)
        {
            if (_end || !DecodeNext()) return 0;
        }
        var n = Math.Min(buffer.Length, _written - _read);
        _out.AsSpan(_read, n).CopyTo(buffer);
        _read += n;
        return n;
    }

    private static InvalidDataException Bad(string what) => new("zstd: " + what);

    private void Fill(Span<byte> buffer)
    {
        if (_input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length) throw Bad("途中で切れています");
    }

    /// <summary>次のフレームの見出しか、ブロックを 1 つ読む。入力が終わったら false。</summary>
    private bool DecodeNext()
    {
        if (!_inFrame) return ReadFrameHeader();
        Span<byte> h = stackalloc byte[4];
        Fill(h[..3]);
        var head = h[0] | h[1] << 8 | h[2] << 16;
        var last = (head & 1) != 0;
        var type = head >> 1 & 3;
        var size = head >> 3;
        if (size > _blockMax) throw Bad("ブロックが大きすぎます");
        MakeRoom(_blockMax);
        switch (type)
        {
            case 0:
                Fill(_out.AsSpan(_written, size));
                _written += size;
                break;
            case 1:
                Fill(h[..1]);
                _out.AsSpan(_written, size).Fill(h[0]);
                _written += size;
                break;
            case 2:
                Fill(_block.AsSpan(0, size));
                _block.AsSpan(size, 16).Clear();
                DecodeBlock(size);
                break;
            default:
                throw Bad("ブロックの種類が正しくありません");
        }
        if (last)
        {
            _inFrame = false;
            if (_checksum) Fill(h);
        }
        return true;
    }

    private bool ReadFrameHeader()
    {
        Span<byte> b = stackalloc byte[8];
        var got = _input.ReadAtLeast(b[..4], 4, throwOnEndOfStream: false);
        if (got == 0)
        {
            _end = true;
            return false;
        }
        if (got < 4) throw Bad("途中で切れています");
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(b);
        if ((magic & 0xFFFFFFF0) == 0x184D2A50)
        {
            Fill(b[..4]);
            Skip(BinaryPrimitives.ReadUInt32LittleEndian(b));
            return true;
        }
        if (magic != FrameMagic) throw Bad("目印がありません");
        Fill(b[..1]);
        var d = b[0];
        if ((d & 8) != 0) throw Bad("見出しが正しくありません");
        var single = (d & 0x20) != 0;
        _checksum = (d & 4) != 0;
        long window = 0;
        if (!single)
        {
            Fill(b[..1]);
            var unit = 1L << 10 + (b[0] >> 3);
            window = unit + unit / 8 * (b[0] & 7);
        }
        var dictBytes = (d & 3) switch { 0 => 0, 1 => 1, 2 => 2, _ => 4 };
        b.Clear();
        Fill(b[..dictBytes]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(b) != 0) throw Bad("辞書を使う圧縮は読めません");
        var sizeBytes = (d >> 6) switch { 0 => single ? 1 : 0, 1 => 2, 2 => 4, _ => 8 };
        b.Clear();
        Fill(b[..sizeBytes]);
        if (single)
        {
            var content = BinaryPrimitives.ReadUInt64LittleEndian(b) + (sizeBytes == 2 ? 256u : 0u);
            window = content > (ulong)MaxWindow ? long.MaxValue : (long)content;
        }
        if (window > MaxWindow) throw Bad("窓が大きすぎます");
        _window = window;
        _blockMax = (int)Math.Min(MaxBlock, Math.Max(window, 1));
        _inFrame = true;
        _frameStart = _written;
        _huffmanBits = 0;
        _ll.Clear();
        _of.Clear();
        _ml.Clear();
        _rep[0] = 1;
        _rep[1] = 4;
        _rep[2] = 8;
        return true;
    }

    private void Skip(long count)
    {
        while (count > 0)
        {
            var n = _input.Read(_block, 0, (int)Math.Min(count, MaxBlock));
            if (n <= 0) throw Bad("途中で切れています");
            count -= n;
        }
    }

    /// <summary>後ろに size バイトの空きを作る（呼ぶのは全部渡し終わった時だけ。窓は残す）。</summary>
    private void MakeRoom(int size)
    {
        if (_out.Length - _written >= size) return;
        var keep = (int)Math.Min(_window, _written - _frameStart);
        var from = _written - keep;
        // 前へ詰める。窓の半分も空かないなら、詰める回数が増えすぎないように広げる
        var target = _out;
        if (from < Math.Max(size, keep / 2)) target = new byte[Math.Max(_out.Length, keep * 2L + size * 4L)];
        Buffer.BlockCopy(_out, from, target, 0, keep);
        _out = target;
        _frameStart -= from;
        _written = _read = keep;
        // 詰めた後は、窓より前は捨てたことになる
        if (_frameStart < 0) _frameStart = 0;
    }

    private void DecodeBlock(int size)
    {
        var src = _block;
        var literalCount = ReadLiterals(size, out var p);
        if (p >= size) throw Bad("列の数がありません");
        int count = src[p++];
        if (count >= 128)
        {
            if (count == 255)
            {
                if (p + 2 > size) throw Bad("列の数がありません");
                count = src[p] + (src[p + 1] << 8) + 0x7F00;
                p += 2;
            }
            else
            {
                if (p + 1 > size) throw Bad("列の数がありません");
                count = (count - 128 << 8) + src[p++];
            }
        }
        var limit = _written + _blockMax;
        if (count == 0)
        {
            if (literalCount > limit - _written) throw Bad("ブロックが大きすぎます");
            Buffer.BlockCopy(_literals, 0, _out, _written, literalCount);
            _written += literalCount;
            return;
        }
        if (p >= size) throw Bad("列の見出しがありません");
        var modes = src[p++];
        if ((modes & 3) != 0) throw Bad("列の見出しが正しくありません");
        p = ReadTable(_ll, modes >> 6, p, size, 35, DefaultLl, 6);
        p = ReadTable(_of, modes >> 4 & 3, p, size, 31, DefaultOf, 5);
        p = ReadTable(_ml, modes >> 2 & 3, p, size, 52, DefaultMl, 6);

        var bits = new BackBits(src, p, size - p);
        var llState = (int)bits.Read(_ll.Bits);
        var ofState = (int)bits.Read(_of.Bits);
        var mlState = (int)bits.Read(_ml.Bits);
        var literal = 0;
        var output = _out;
        var w = _written;
        for (var i = 0; i < count; i++)
        {
            int llCode = _ll.Symbol[llState], ofCode = _of.Symbol[ofState], mlCode = _ml.Symbol[mlState];
            var offsetValue = (1u << ofCode) + bits.Read(ofCode);
            var matchLength = MlBase[mlCode] + (int)bits.Read(MlExtra[mlCode]);
            var literalLength = LlBase[llCode] + (int)bits.Read(LlExtra[llCode]);
            if (i + 1 < count)
            {
                llState = _ll.Base[llState] + (int)bits.Read(_ll.Count[llState]);
                mlState = _ml.Base[mlState] + (int)bits.Read(_ml.Count[mlState]);
                ofState = _of.Base[ofState] + (int)bits.Read(_of.Count[ofState]);
            }
            if (bits.Position < 0) throw Bad("列が途中で切れています");

            uint offset;
            if (offsetValue > 3)
            {
                offset = offsetValue - 3;
                _rep[2] = _rep[1];
                _rep[1] = _rep[0];
                _rep[0] = offset;
            }
            else
            {
                // 直前に使った 3 つの距離の使い回し。文字が 0 個の時は 1 つずれる
                var index = (int)offsetValue - (literalLength == 0 ? 0 : 1);
                offset = index < 3 ? _rep[index] : _rep[0] - 1;
                if (index > 0)
                {
                    if (index > 1) _rep[2] = _rep[1];
                    _rep[1] = _rep[0];
                    _rep[0] = offset;
                }
            }
            if (literalLength > literalCount - literal || (long)literalLength + matchLength > limit - w) throw Bad("列がはみ出しています");
            Buffer.BlockCopy(_literals, literal, output, w, literalLength);
            literal += literalLength;
            w += literalLength;
            if (offset == 0 || offset > (uint)(w - _frameStart)) throw Bad("距離が正しくありません");
            var from = w - (int)offset;
            if (offset >= matchLength)
            {
                output.AsSpan(from, matchLength).CopyTo(output.AsSpan(w));
            }
            else
            {
                // 重なる写しは前から 1 つずつ（繰り返しになる）
                for (var k = 0; k < matchLength; k++) output[w + k] = output[from + k];
            }
            w += matchLength;
        }
        if (bits.Position != 0) throw Bad("列の終わりが合いません");
        var rest = literalCount - literal;
        if (rest > limit - w) throw Bad("ブロックが大きすぎます");
        Buffer.BlockCopy(_literals, literal, output, w, rest);
        _written = w + rest;
    }

    // ── 文字（literals）──

    private int ReadLiterals(int size, out int next)
    {
        var src = _block;
        if (size < 1) throw Bad("ブロックが空です");
        var type = src[0] & 3;
        var format = src[0] >> 2 & 3;
        if (type < 2)
        {
            int header, count;
            if ((format & 1) == 0)
            {
                header = 1;
                count = src[0] >> 3;
            }
            else if (format == 1)
            {
                header = 2;
                count = (src[0] | src[1] << 8) >> 4;
            }
            else
            {
                header = 3;
                count = (src[0] | src[1] << 8 | src[2] << 16) >> 4;
            }
            var stored = type == 0 ? count : 1;
            if (count > _blockMax || header + stored > size) throw Bad("文字の数が正しくありません");
            if (type == 0) Buffer.BlockCopy(src, header, _literals, 0, count);
            else _literals.AsSpan(0, count).Fill(src[header]);
            next = header + stored;
            return count;
        }
        var headerBytes = format switch { 0 or 1 => 3, 2 => 4, _ => 5 };
        var sizeBits = format switch { 0 or 1 => 10, 2 => 14, _ => 18 };
        var head = BinaryPrimitives.ReadUInt64LittleEndian(src) >> 4;
        var mask = (1 << sizeBits) - 1;
        var regenerated = (int)head & mask;
        var compressed = (int)(head >> sizeBits) & mask;
        if (regenerated > _blockMax || headerBytes + compressed > size) throw Bad("文字の数が正しくありません");
        var p = headerBytes;
        next = headerBytes + compressed;
        if (type == 2) p = ReadHuffmanTree(p, next);
        else if (_huffmanBits == 0) throw Bad("文字の表がありません");
        if (format == 0)
        {
            DecodeHuffman(p, next - p, 0, regenerated);
            return regenerated;
        }
        if (next - p < 6) throw Bad("文字の列が短すぎます");
        int s1 = src[p] | src[p + 1] << 8, s2 = src[p + 2] | src[p + 3] << 8, s3 = src[p + 4] | src[p + 5] << 8;
        p += 6;
        var s4 = next - p - s1 - s2 - s3;
        var each = (regenerated + 3) / 4;
        if (s4 < 1 || each * 3 > regenerated) throw Bad("文字の列が正しくありません");
        DecodeHuffman(p, s1, 0, each);
        DecodeHuffman(p + s1, s2, each, each);
        DecodeHuffman(p + s1 + s2, s3, each * 2, each);
        DecodeHuffman(p + s1 + s2 + s3, s4, each * 3, regenerated - each * 3);
        return regenerated;
    }

    private const int HuffmanMaxBits = 11;

    private int ReadHuffmanTree(int p, int end)
    {
        var src = _block;
        if (p >= end) throw Bad("文字の表がありません");
        Span<byte> weights = stackalloc byte[256];
        int count;
        int head = src[p++];
        if (head >= 128)
        {
            count = head - 127;
            var bytes = (count + 1) / 2;
            if (p + bytes > end) throw Bad("文字の表が途中で切れています");
            for (var i = 0; i < count; i++) weights[i] = (byte)((i & 1) == 0 ? src[p + i / 2] >> 4 : src[p + i / 2] & 15);
            p += bytes;
        }
        else
        {
            var stop = p + head;
            if (stop > end) throw Bad("文字の表が途中で切れています");
            p = _weightsTable.Read(src, p, stop, 255);
            var bits = new BackBits(src, p, stop - p);
            var a = (int)bits.Read(_weightsTable.Bits);
            var b = (int)bits.Read(_weightsTable.Bits);
            if (bits.Position < 0) throw Bad("文字の表が途中で切れています");
            count = 0;
            while (true)
            {
                if (count > 253) throw Bad("文字の表が大きすぎます");
                weights[count++] = _weightsTable.Symbol[a];
                a = _weightsTable.Base[a] + (int)bits.Read(_weightsTable.Count[a]);
                if (bits.Position < 0)
                {
                    weights[count++] = _weightsTable.Symbol[b];
                    break;
                }
                weights[count++] = _weightsTable.Symbol[b];
                b = _weightsTable.Base[b] + (int)bits.Read(_weightsTable.Count[b]);
                if (bits.Position < 0)
                {
                    weights[count++] = _weightsTable.Symbol[a];
                    break;
                }
            }
            p = stop;
        }

        // 最後の記号の重みは書かれていない（合計が 2 の累乗になるように決まる）
        var sum = 0;
        for (var i = 0; i < count; i++)
        {
            if (weights[i] > HuffmanMaxBits) throw Bad("文字の表が正しくありません");
            if (weights[i] > 0) sum += 1 << weights[i] - 1;
        }
        if (sum == 0) throw Bad("文字の表が正しくありません");
        var maxBits = BitOperations.Log2((uint)sum) + 1;
        if (maxBits > HuffmanMaxBits) throw Bad("文字の表が正しくありません");
        var left = (1 << maxBits) - sum;
        if (!BitOperations.IsPow2(left)) throw Bad("文字の表が正しくありません");
        weights[count++] = (byte)(BitOperations.Log2((uint)left) + 1);

        var at = 0;
        for (var w = 1; w <= maxBits; w++)
        {
            for (var s = 0; s < count; s++)
            {
                if (weights[s] != w) continue;
                var n = 1 << w - 1;
                _huffman.AsSpan(at, n).Fill((ushort)(s << 8 | maxBits + 1 - w));
                at += n;
            }
        }
        _huffmanBits = maxBits;
        return p;
    }

    private void DecodeHuffman(int start, int length, int to, int count)
    {
        var bits = new BackBits(_block, start, length);
        var max = _huffmanBits;
        var table = _huffman;
        var output = _literals.AsSpan(to, count);
        for (var i = 0; i < output.Length; i++)
        {
            var e = table[bits.Peek(max)];
            output[i] = (byte)(e >> 8);
            bits.Position -= e & 0xFF;
        }
        if (bits.Position != 0) throw Bad("文字の列の終わりが合いません");
    }

    // ── 列（sequences）の表 ──

    private int ReadTable(FseTable table, int mode, int p, int end, int maxSymbol, short[] defaults, int defaultBits)
    {
        switch (mode)
        {
            case 0:
                table.Build(defaults, defaults.Length, defaultBits);
                return p;
            case 1:
                if (p >= end || _block[p] > maxSymbol) throw Bad("列の表が正しくありません");
                table.Single(_block[p]);
                return p + 1;
            case 2:
                return table.Read(_block, p, end, maxSymbol);
            default:
                if (!table.Ready) throw Bad("列の表がありません");
                return p;
        }
    }

    /// <summary>後ろから前へ読むビット列。最後のバイトの一番上の 1 が終わりの印。</summary>
    private ref struct BackBits
    {
        private readonly byte[] _data;
        private readonly int _start;

        /// <summary>残りのビット数。読みすぎると負（足りない分は 0 とみなす）。</summary>
        public int Position;

        public BackBits(byte[] data, int start, int length)
        {
            if (length < 1 || data[start + length - 1] == 0) throw Bad("ビット列の終わりの印がありません");
            _data = data;
            _start = start;
            Position = length * 8 - 8 + BitOperations.Log2(data[start + length - 1]);
        }

        public uint Read(int count)
        {
            var v = Peek(count);
            Position -= count;
            return v;
        }

        public readonly uint Peek(int count)
        {
            var at = Position - count;
            if (at >= 0)
            {
                var v = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_start + (at >> 3), 8)) >> (at & 7);
                return (uint)(v & (1UL << count) - 1);
            }
            if (Position <= 0) return 0;
            var part = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_start, 8)) & (1UL << Position) - 1;
            return (uint)(part << -at);
        }
    }

    private sealed class FseTable(int maxBits)
    {
        public readonly byte[] Symbol = new byte[1 << maxBits];
        public readonly byte[] Count = new byte[1 << maxBits];
        public readonly ushort[] Base = new ushort[1 << maxBits];
        public int Bits;
        public bool Ready;

        public void Clear() => Ready = false;

        public void Single(byte symbol)
        {
            Symbol[0] = symbol;
            Count[0] = 0;
            Base[0] = 0;
            Bits = 0;
            Ready = true;
        }

        public int Read(byte[] src, int p, int end, int maxSymbol)
        {
            var bit = p * 8;
            var endBit = end * 8;
            int Take(int n)
            {
                var v = (int)(BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(bit >> 3, 4)) >> (bit & 7)) & (1 << n) - 1;
                bit += n;
                if (bit > endBit) throw Bad("表が途中で切れています");
                return v;
            }
            if (p >= end) throw Bad("表が途中で切れています");
            var accuracy = Take(4) + 5;
            if (accuracy > maxBits) throw Bad("表が大きすぎます");
            Span<short> norm = stackalloc short[256];
            norm.Clear();
            var remaining = 1 << accuracy;
            var symbol = 0;
            while (remaining > 0 && symbol <= maxSymbol)
            {
                var bits = BitOperations.Log2((uint)remaining + 1) + 1;
                // 値の範囲が 2 の累乗でないので、小さい値は 1 ビット短く書かれている
                var low = (1 << bits - 1) - 1;
                var threshold = (1 << bits) - 1 - (remaining + 1);
                var peek = (int)(BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(bit >> 3, 4)) >> (bit & 7)) & (1 << bits) - 1;
                int value;
                if ((peek & low) < threshold)
                {
                    value = peek & low;
                    bit += bits - 1;
                }
                else
                {
                    value = peek > low ? peek - threshold : peek;
                    bit += bits;
                }
                if (bit > endBit) throw Bad("表が途中で切れています");
                var probability = value - 1;
                remaining -= Math.Abs(probability);
                norm[symbol++] = (short)probability;
                if (probability != 0) continue;
                int repeat;
                do
                {
                    repeat = Take(2);
                    symbol += repeat;
                } while (repeat == 3 && symbol <= maxSymbol);
            }
            if (remaining != 0 || symbol > maxSymbol + 1) throw Bad("表が正しくありません");
            Build(norm, symbol, accuracy);
            return bit + 7 >> 3;
        }

        public void Build(ReadOnlySpan<short> norm, int symbols, int accuracy)
        {
            var size = 1 << accuracy;
            var high = size;
            Span<ushort> next = stackalloc ushort[256];
            for (var s = 0; s < symbols; s++)
            {
                if (norm[s] == -1)
                {
                    Symbol[--high] = (byte)s;
                    next[s] = 1;
                }
                else
                {
                    next[s] = (ushort)norm[s];
                }
            }
            var step = (size >> 1) + (size >> 3) + 3;
            var at = 0;
            for (var s = 0; s < symbols; s++)
            {
                for (var i = 0; i < norm[s]; i++)
                {
                    Symbol[at] = (byte)s;
                    do at = at + step & size - 1;
                    while (at >= high);
                }
            }
            for (var i = 0; i < size; i++)
            {
                int n = next[Symbol[i]]++;
                var bits = accuracy - BitOperations.Log2((uint)n);
                Count[i] = (byte)bits;
                Base[i] = (ushort)((n << bits) - size);
            }
            Bits = accuracy;
            Ready = true;
        }
    }

    private static readonly int[] LlBase =
        [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536];

    private static readonly byte[] LlExtra =
        [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    private static readonly int[] MlBase =
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34,
         35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539];

    private static readonly byte[] MlExtra =
        [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
         1, 1, 1, 1, 2, 2, 3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    private static readonly short[] DefaultLl =
        [4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1];

    private static readonly short[] DefaultMl =
        [1, 4, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
         -1, -1, -1, -1, -1, -1, -1];

    private static readonly short[] DefaultOf =
        [1, 1, 1, 1, 1, 1, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1];
}
