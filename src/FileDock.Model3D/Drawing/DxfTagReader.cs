using System.Buffers.Binary;
using System.Buffers.Text;
using System.IO;
using System.Text;
using FileDock.Model3D.IO;

namespace FileDock.Model3D.Drawing;

/// <summary>DXF の 1 組（グループコードと値）。数のグループコードなら Number、文字なら Text に入る。</summary>
internal readonly struct DxfTag(int code, double number, string? text)
{
    public readonly int Code = code;
    public readonly double Number = number;
    public readonly string? Text = text;

    public bool Is(int code, string text) => Code == code && string.Equals(Text, text, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// DXF の組を頭から順に読む（ASCII とバイナリの両方）。文字は必要な文字コードで読む:
/// AutoCAD 2007（AC1021）以降は UTF-8、それより前は $DWGCODEPAGE。宣言と違う文字コードで書くソフトがあるので、読めなければもう一方で読む。
/// </summary>
internal abstract class DxfTagReader : IDisposable
{
    private static readonly byte[] BinarySentinel = "AutoCAD Binary DXF\r\n\u001a\0"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    protected readonly Stream Source;
    private Encoding _codePage = Encoding.Latin1;
    private bool _utf8First;

    protected DxfTagReader(Stream source) => Source = source;

    public static DxfTagReader Open(Stream stream)
    {
        var head = new byte[4096];
        var n = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        DxfTagReader reader;
        if (head.AsSpan(0, n).StartsWith(BinarySentinel))
        {
            stream.Position = BinarySentinel.Length;
            // グループコードは 2 バイト。R12 以前は 1 バイト（最初の組は必ず 0 / SECTION なので、2 バイト目で分かる）
            reader = new BinaryTagReader(stream, wide: n > BinarySentinel.Length + 1 && head[BinarySentinel.Length + 1] == 0);
        }
        else
        {
            if (n > 0 && head.AsSpan(0, n).IndexOf((byte)0) >= 0) throw new ModelLoadException("DXF として読めません");
            if (head.AsSpan(0, n).StartsWith("\uFEFF"u8)) stream.Position = 3;
            reader = new AsciiTagReader(stream);
        }
        reader.SetEncoding(null, null);
        return reader;
    }

    /// <summary>HEADER の $ACADVER と $DWGCODEPAGE で、文字の読み方を決める。</summary>
    public void SetEncoding(string? version, string? codePage)
    {
        _utf8First = version is null || string.CompareOrdinal(version, "AC1021") >= 0;
        var number = 1252;
        if (codePage is not null)
        {
            var name = codePage.Trim();
            if (name.StartsWith("ANSI_", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(5), out var cp)) number = cp;
            else if (name.StartsWith("DOS932", StringComparison.OrdinalIgnoreCase)) number = 932;
        }
        try
        {
            _codePage = CodePagesEncodingProvider.Instance.GetEncoding(number, EncoderFallback.ReplacementFallback, DecoderFallback.ExceptionFallback)
                        ?? Encoding.Latin1;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            _codePage = Encoding.Latin1;
        }
        // 1252 は何でも読めてしまうので、UTF-8 として正しければそちらを取る
        if (number == 1252) _utf8First = true;
    }

    /// <summary>次の組。終わりなら false。</summary>
    public abstract bool Read(out DxfTag tag);

    protected string Decode(ReadOnlySpan<byte> bytes)
    {
        if (Ascii.IsValid(bytes)) return Encoding.ASCII.GetString(bytes);
        var (first, second) = _utf8First ? ((Encoding)StrictUtf8, _codePage) : (_codePage, StrictUtf8);
        foreach (var encoding in new[] { first, second })
        {
            try
            {
                return encoding.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // もう一方で読む
            }
        }
        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>値が数のグループコードか。</summary>
    protected static bool IsNumber(int code) => code switch
    {
        >= 10 and <= 99 => true,
        >= 110 and <= 179 => true,
        >= 210 and <= 239 => true,
        >= 270 and <= 299 => true,
        >= 370 and <= 389 => true,
        >= 400 and <= 409 => true,
        >= 420 and <= 429 => true,
        >= 440 and <= 469 => true,
        >= 1010 and <= 1071 => true,
        _ => false,
    };

    public void Dispose() => Source.Dispose();
}

internal sealed class AsciiTagReader(Stream source) : DxfTagReader(source)
{
    private byte[] _buffer = new byte[1 << 16];
    private int _start;
    private int _end;
    private int _line;

    public override bool Read(out DxfTag tag)
    {
        tag = default;
        while (true)
        {
            if (!ReadLine(out var codeLine)) return false;
            codeLine = Trim(codeLine);
            // 末尾の空行は終わり。途中の空行は 1 行ずれたファイルなので読めない
            if (codeLine.IsEmpty)
            {
                if (IsAtEnd()) return false;
                throw Broken();
            }
            if (!Utf8Parser.TryParse(codeLine, out int code, out var used) || used != codeLine.Length) throw Broken();
            if (!ReadLine(out var value)) return false;
            if (code == 999) continue;
            if (IsNumber(code))
            {
                value = Trim(value);
                if (value.Length > 0 && value[0] == (byte)'+') value = value[1..];
                if (!Utf8Parser.TryParse(value, out double number, out _)) number = 0;
                tag = new DxfTag(code, number, null);
            }
            else
            {
                // 文字は前後の空白も中身（名前・コマンドだけは空白を落とす）
                tag = new DxfTag(code, 0, Decode(code is 0 or 2 or 6 or 8 or 9 ? Trim(value) : value));
            }
            return true;
        }
    }

    private ModelLoadException Broken() => new($"DXF として読めません（{_line:N0} 行目）");

    private bool IsAtEnd()
    {
        while (ReadLine(out var line))
        {
            if (!Trim(line).IsEmpty) return false;
        }
        return true;
    }

    private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> s) => s.Trim(" \t"u8);

    /// <summary>改行（CRLF・LF・CR）までの 1 行。戻り値は次に読むまで有効。</summary>
    private bool ReadLine(out ReadOnlySpan<byte> line)
    {
        var scanned = 0;
        while (true)
        {
            var span = _buffer.AsSpan(_start, _end - _start);
            var i = span[scanned..].IndexOfAny((byte)'\n', (byte)'\r');
            // CR が末尾にあるときは、続きが LF かどうかを見るために読み足す
            if (i >= 0 && !(span[scanned + i] == (byte)'\r' && scanned + i + 1 == span.Length && Fill()))
            {
                i += scanned;
                span = _buffer.AsSpan(_start, _end - _start);
                line = span[..i];
                _start += i + (span[i] == (byte)'\r' && i + 1 < span.Length && span[i + 1] == (byte)'\n' ? 2 : 1);
                _line++;
                return true;
            }
            if (i >= 0) continue;
            scanned = span.Length;
            if (Fill()) continue;
            line = _buffer.AsSpan(_start, _end - _start);
            if (line.IsEmpty) return false;
            _start = _end;
            _line++;
            return true;
        }
    }

    private bool Fill()
    {
        if (_start > 0)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }
        if (_end == _buffer.Length)
        {
            // 1 行がこれより長い DXF は無い（画像を 1 行に書くような壊れたファイル）
            if (_buffer.Length >= 1 << 24) throw Broken();
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
        var n = Source.Read(_buffer, _end, _buffer.Length - _end);
        _end += n;
        return n > 0;
    }
}

internal sealed class BinaryTagReader(Stream source, bool wide) : DxfTagReader(source)
{
    private readonly BufferedStream _in = new(source, 1 << 16);
    private readonly byte[] _small = new byte[8];

    public override bool Read(out DxfTag tag)
    {
        tag = default;
        var first = _in.ReadByte();
        if (first < 0) return false;
        int code;
        if (wide || first == 255)
        {
            if (!wide) first = _in.ReadByte();
            var second = _in.ReadByte();
            if (first < 0 || second < 0) return false;
            code = first | (second << 8);
        }
        else
        {
            code = first;
        }
        try
        {
            tag = code switch
            {
                (>= 10 and <= 59) or (>= 110 and <= 149) or (>= 210 and <= 239) or (>= 460 and <= 469) or (>= 1010 and <= 1059)
                    => new DxfTag(code, BinaryPrimitives.ReadDoubleLittleEndian(Bytes(8)), null),
                (>= 60 and <= 79) or (>= 170 and <= 179) or (>= 270 and <= 289) or (>= 370 and <= 389) or (>= 400 and <= 409) or (>= 1060 and <= 1070)
                    => new DxfTag(code, BinaryPrimitives.ReadInt16LittleEndian(Bytes(2)), null),
                (>= 90 and <= 99) or (>= 420 and <= 429) or (>= 440 and <= 459) or 1071
                    => new DxfTag(code, BinaryPrimitives.ReadInt32LittleEndian(Bytes(4)), null),
                >= 160 and <= 169 => new DxfTag(code, BinaryPrimitives.ReadInt64LittleEndian(Bytes(8)), null),
                >= 290 and <= 299 => new DxfTag(code, Bytes(1)[0], null),
                (>= 310 and <= 319) or 1004 => SkipChunk(code),
                _ => new DxfTag(code, 0, ReadString()),
            };
        }
        catch (EndOfStreamException)
        {
            return false;
        }
        return true;
    }

    private ReadOnlySpan<byte> Bytes(int count)
    {
        _in.ReadExactly(_small, 0, count);
        return _small.AsSpan(0, count);
    }

    private DxfTag SkipChunk(int code)
    {
        var length = Bytes(1)[0];
        for (var i = 0; i < length; i++)
        {
            if (_in.ReadByte() < 0) throw new EndOfStreamException();
        }
        return new DxfTag(code, 0, string.Empty);
    }

    private string ReadString()
    {
        var bytes = new List<byte>(32);
        while (true)
        {
            var b = _in.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            if (b == 0) break;
            if (bytes.Count > 1 << 24) throw new ModelLoadException("DXF として読めません");
            bytes.Add((byte)b);
        }
        return Decode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes));
    }
}
