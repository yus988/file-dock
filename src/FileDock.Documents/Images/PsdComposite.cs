using System.Buffers.Binary;

namespace FileDock.Documents.Images;

/// <summary>PSD の統合画像。Bgra は Width × Height × 4 バイト（アルファは掛けていない）。Source* は元の大きさ。</summary>
public sealed record PsdImage(byte[] Bgra, int Width, int Height, int SourceWidth, int SourceHeight, bool HasAlpha);

/// <summary>
/// PSD・PSB の統合画像（レイヤーを重ねた結果。「互換性を優先」で保存したファイルにある）を読む。
/// 色の面ごとに 1 行ずつ読み、縮小しながら足し込むので、大きな画像も元の大きさのメモリを取らない。
/// </summary>
public static class PsdComposite
{
    /// <summary>1 辺の上限（PSB の仕様の上限）。</summary>
    private const int MaxDimension = 300_000;

    private const int MaxOutputSide = 8192;

    /// <summary>
    /// 長辺を maxLongSide 以下にして読む（拡大はしない）。統合画像が無い・対応していない色の形式は null
    /// （呼ぶ側がシェルのサムネイルにする）。壊れていれば DocumentReadException。
    /// </summary>
    public static PsdImage? Read(string path, int maxLongSide, CancellationToken cancellationToken)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            return Read(file, Math.Clamp(maxLongSide, 1, MaxOutputSide), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DocumentReadException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを開けません", ex);
        }
        catch (Exception ex)
        {
            throw Broken(ex);
        }
    }

    private static DocumentReadException Broken(Exception? inner = null) => new("PSD ファイルが壊れています", inner);

    private static PsdImage? Read(Stream file, int maxLongSide, CancellationToken cancellationToken)
    {
        Span<byte> header = stackalloc byte[26];
        file.ReadExactly(header);
        if (!header[..4].SequenceEqual("8BPS"u8)) throw Broken();
        var version = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
        if (version is not (1 or 2)) return null;
        var big = version == 2;
        int channels = BinaryPrimitives.ReadUInt16BigEndian(header[12..]);
        var height = (long)BinaryPrimitives.ReadUInt32BigEndian(header[14..]);
        var width = (long)BinaryPrimitives.ReadUInt32BigEndian(header[18..]);
        int depth = BinaryPrimitives.ReadUInt16BigEndian(header[22..]);
        int mode = BinaryPrimitives.ReadUInt16BigEndian(header[24..]);
        if (channels is < 1 or > 56 || width is < 1 or > MaxDimension || height is < 1 or > MaxDimension) throw Broken();
        // 1 = グレースケール、3 = RGB、4 = CMYK
        var colors = mode switch { 1 => 1, 3 => 3, 4 => 4, _ => 0 };
        if (colors == 0 || depth is not (8 or 16) || channels < colors) return null;

        Skip(file, ReadU32(file)); // 色の表
        if (!HasMergedImage(file, cancellationToken)) return null;
        var transparency = HasTransparency(file, big, cancellationToken);
        var alpha = transparency && channels > colors;

        if (file.Position + 2 > file.Length) return null; // 統合画像が無い
        var compression = ReadU16(file);
        if (compression is not (0 or 1)) return null;

        var scale = Math.Min(1.0, (double)maxLongSide / Math.Max(width, height));
        var outWidth = (int)Math.Max(1, Math.Round(width * scale));
        var outHeight = (int)Math.Max(1, Math.Round(height * scale));
        var bytesPerSample = depth / 8;
        var rowBytes = (int)(width * bytesPerSample);

        // RLE は面ごと・行ごとの長さの表が先にある。表が入らないほど短いファイルは、領域を取る前に断る
        int[]? lengths = null;
        if (compression == 1)
        {
            var rows = channels * height;
            var itemSize = big ? 4 : 2;
            if (rows * itemSize > file.Length - file.Position || rows > 4_000_000) throw Broken();
            var table = new byte[rows * itemSize];
            file.ReadExactly(table);
            lengths = new int[rows];
            for (var i = 0; i < rows; i++)
            {
                var length = big ? BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 4)) : BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(i * 2));
                // PackBits が 1 行を表すのに要る長さはこれを超えない
                if (length > rowBytes * 2L + 16) throw Broken();
                lengths[i] = (int)length;
            }
        }
        else if (width * height * bytesPerSample * channels > file.Length - file.Position) throw Broken();

        var used = colors + (alpha ? 1 : 0);
        var planes = new byte[used][];
        var row = new byte[rowBytes];
        var packed = new byte[rowBytes * 2 + 16];
        // 出力の各列・各行がまとめる元の範囲
        var columnOf = new int[width];
        var columnCount = new int[outWidth];
        for (var x = 0; x < width; x++)
        {
            columnOf[x] = (int)(x * (long)outWidth / width);
            columnCount[columnOf[x]]++;
        }
        var sum = new long[outWidth];
        for (var channel = 0; channel < used; channel++)
        {
            var plane = planes[channel] = new byte[outWidth * outHeight];
            var outRow = 0;
            var rowsInBlock = 0;
            for (var y = 0L; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (lengths is null) file.ReadExactly(row);
                else
                {
                    var length = lengths[channel * height + y];
                    file.ReadExactly(packed, 0, length);
                    Unpack(packed.AsSpan(0, length), row);
                }
                // 16 ビットは上の 1 バイト
                for (int x = 0, i = 0; x < width; x++, i += bytesPerSample) sum[columnOf[x]] += row[i];
                rowsInBlock++;
                var next = y + 1 < height ? (int)((y + 1) * outHeight / height) : outHeight;
                if (next == outRow) continue;
                for (var x = 0; x < outWidth; x++)
                {
                    var count = (long)columnCount[x] * rowsInBlock;
                    plane[outRow * outWidth + x] = (byte)((sum[x] + count / 2) / count);
                }
                Array.Clear(sum);
                rowsInBlock = 0;
                outRow = next;
            }
        }

        var bgra = new byte[outWidth * outHeight * 4];
        for (var i = 0; i < outWidth * outHeight; i++)
        {
            byte r, g, b;
            if (colors == 1) r = g = b = planes[0][i];
            else if (colors == 3) (r, g, b) = (planes[0][i], planes[1][i], planes[2][i]);
            else
            {
                // PSD の CMYK は反転して入っている（255 = インクなし）
                var k = planes[3][i];
                (r, g, b) = ((byte)(planes[0][i] * k / 255), (byte)(planes[1][i] * k / 255), (byte)(planes[2][i] * k / 255));
            }
            var a = alpha ? planes[colors][i] : (byte)255;
            if (a is > 0 and < 255)
            {
                // 統合画像の半透明は白い地と混ぜて保存されているので戻す
                (r, g, b) = (Unmatte(r, a), Unmatte(g, a), Unmatte(b, a));
            }
            bgra[i * 4] = b;
            bgra[i * 4 + 1] = g;
            bgra[i * 4 + 2] = r;
            bgra[i * 4 + 3] = a;
        }
        return new PsdImage(bgra, outWidth, outHeight, (int)width, (int)height, alpha);
    }

    private static byte Unmatte(byte value, byte alpha) => (byte)Math.Clamp((value - (255 - alpha)) * 255 / alpha, 0, 255);

    /// <summary>画像リソースの版の情報（1057）で、統合画像が無いと記されていないか。</summary>
    private static bool HasMergedImage(Stream file, CancellationToken cancellationToken)
    {
        var length = ReadU32(file);
        var end = file.Position + length;
        if (end > file.Length) throw Broken();
        var merged = true;
        var header = new byte[7];
        while (file.Position + 12 <= end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            file.ReadExactly(header, 0, 7); // 印 4・番号 2・名前の長さ 1
            var id = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            var name = header[6];
            Skip(file, name + (name % 2 == 0 ? 1 : 0)); // 名前は長さの 1 バイトを含めて偶数
            var size = ReadU32(file);
            var next = file.Position + size + (size & 1);
            if (next > end + 1) break;
            if (id == 1057 && size >= 5)
            {
                Skip(file, 4);
                merged = file.ReadByte() != 0;
            }
            file.Position = next;
        }
        file.Position = end;
        return merged;
    }

    /// <summary>レイヤーの数が負なら、色の次の面が統合画像の透明度。読んだ後はレイヤーの区画の終わりに進む。</summary>
    private static bool HasTransparency(Stream file, bool big, CancellationToken cancellationToken)
    {
        var length = ReadLength(file, big);
        var end = file.Position + length;
        if (length < 0 || end > file.Length) throw Broken();
        var result = false;
        if (length >= (big ? 8 : 4))
        {
            var layerInfo = ReadLength(file, big);
            if (layerInfo >= 2) result = (short)ReadU16(file) < 0;
            else if (layerInfo == 0 && file.Position + 4 <= end)
            {
                // 16 ビットの文書はレイヤーの情報が追加の区画（Lr16）にある
                Skip(file, ReadU32(file)); // 全体のマスク
                var head = new byte[8];
                while (file.Position + 12 <= end)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    file.ReadExactly(head);
                    if (!head.AsSpan(0, 2).SequenceEqual("8B"u8))
                    {
                        // 区画の長さは 4 の倍数に詰められるので、ずれを 1 バイトずつ合わせる
                        file.Position -= 7;
                        continue;
                    }
                    var key = System.Text.Encoding.ASCII.GetString(head, 4, 4);
                    var wide = big && key is "LMsk" or "Lr16" or "Lr32" or "Layr" or "Mt16" or "Mt32" or "Mtrn" or "Alph" or "FMsk" or "lnk2" or "FEid" or "FXid" or "PxSD";
                    var size = ReadLength(file, wide);
                    if (size < 0 || size > end - file.Position) break;
                    if (key is "Lr16" && size >= 2)
                    {
                        result = (short)ReadU16(file) < 0;
                        break;
                    }
                    file.Position += size;
                }
            }
        }
        file.Position = end;
        return result;
    }

    /// <summary>PackBits を 1 行ぶん戻す。</summary>
    private static void Unpack(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int i = 0, o = 0;
        while (i < input.Length && o < output.Length)
        {
            var n = (sbyte)input[i++];
            if (n >= 0)
            {
                var count = Math.Min(n + 1, Math.Min(input.Length - i, output.Length - o));
                input.Slice(i, count).CopyTo(output[o..]);
                i += n + 1;
                o += count;
            }
            else if (n != -128)
            {
                if (i >= input.Length) break;
                var count = Math.Min(1 - n, output.Length - o);
                output.Slice(o, count).Fill(input[i++]);
                o += count;
            }
        }
        if (o < output.Length) throw Broken();
    }

    private static void Skip(Stream file, long count)
    {
        if (count < 0 || count > file.Length - file.Position) throw Broken();
        file.Position += count;
    }

    private static ushort ReadU16(Stream file)
    {
        Span<byte> b = stackalloc byte[2];
        file.ReadExactly(b);
        return BinaryPrimitives.ReadUInt16BigEndian(b);
    }

    private static uint ReadU32(Stream file)
    {
        Span<byte> b = stackalloc byte[4];
        file.ReadExactly(b);
        return BinaryPrimitives.ReadUInt32BigEndian(b);
    }

    private static long ReadLength(Stream file, bool wide)
    {
        if (!wide) return ReadU32(file);
        Span<byte> b = stackalloc byte[8];
        file.ReadExactly(b);
        return BinaryPrimitives.ReadInt64BigEndian(b);
    }
}
