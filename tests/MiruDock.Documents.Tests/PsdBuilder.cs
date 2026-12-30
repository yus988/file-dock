using System.Buffers.Binary;

namespace MiruDock.Documents.Tests;

/// <summary>試験用の PSD・PSB。sample(面, x, y) は 0～255（16 ビットは上下に同じ値）。</summary>
internal static class PsdBuilder
{
    public static byte[] Build(int version, int channels, int width, int height, int depth, int mode, bool rle,
        Func<int, int, int, int> sample, int layerCount = 0, bool merged = true)
    {
        var big = version == 2;
        var file = new MemoryStream();
        void U8(int v) => file.WriteByte((byte)v);
        void U16(int v)
        {
            U8(v >> 8);
            U8(v);
        }
        void U32(long v)
        {
            U16((int)(v >> 16));
            U16((int)v);
        }
        void Length(long v)
        {
            if (big) U32(0);
            U32(v);
        }

        file.Write("8BPS"u8);
        U16(version);
        file.Write(new byte[6]);
        U16(channels);
        U32(height);
        U32(width);
        U16(depth);
        U16(mode);
        U32(0); // 色の表

        // 画像リソース: 版の情報
        U32(18);
        file.Write("8BIM"u8);
        U16(1057);
        U16(0);
        U32(5);
        U32(1);
        U8(merged ? 1 : 0);
        U8(0);

        if (layerCount == 0) Length(0);
        else if (depth == 8)
        {
            Length((big ? 8 : 4) + 2 + 4);
            Length(2);
            U16(layerCount);
            U32(0);
        }
        else
        {
            // 16 ビットはレイヤーの情報が Lr16 の区画
            Length((big ? 8 : 4) + 4 + 8 + (big ? 8 : 4) + 2 + 2);
            Length(0);
            U32(0);
            file.Write("8BIMLr16"u8);
            Length(2);
            U16(layerCount);
            U16(0);
        }

        var rows = new List<byte[]>();
        for (var c = 0; c < channels; c++)
        {
            for (var y = 0; y < height; y++)
            {
                var row = new byte[width * depth / 8];
                for (var x = 0; x < width; x++)
                {
                    var value = (byte)sample(c, x, y);
                    for (var i = 0; i < depth / 8; i++) row[x * (depth / 8) + i] = value;
                }
                rows.Add(row);
            }
        }
        U16(rle ? 1 : 0);
        if (!rle)
        {
            foreach (var row in rows) file.Write(row);
            return file.ToArray();
        }
        var packed = rows.Select(Pack).ToList();
        foreach (var row in packed)
        {
            if (big) U32(row.Length);
            else U16(row.Length);
        }
        foreach (var row in packed) file.Write(row);
        return file.ToArray();
    }

    private static byte[] Pack(byte[] row)
    {
        var result = new List<byte>();
        for (var i = 0; i < row.Length;)
        {
            var run = 1;
            while (i + run < row.Length && run < 128 && row[i + run] == row[i]) run++;
            if (run > 1)
            {
                result.Add((byte)(1 - run));
                result.Add(row[i]);
            }
            else
            {
                result.Add(0);
                result.Add(row[i]);
            }
            i += run;
        }
        return [.. result];
    }
}
