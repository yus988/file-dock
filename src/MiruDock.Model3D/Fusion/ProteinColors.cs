using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using MiruDock.Model3D.Geometry;

namespace MiruDock.Model3D.Fusion;

/// <summary>
/// Fusion の材質・外観のデータ（.protein。zip の中の InstanceProperties.bin）から、外観ごとの代表の色を取り出す。
/// 中身は大きさの決まったページの連なり: 次のページの番号（4 バイト、無ければ -1）・長さ（2）・先頭のページの印（2）・中身。
/// 連なりごとに「種類・識別子・名前・識別子」の文字列、続けて値が並ぶ。色は RGBA の実数 4 つで、最初に出てくるものが地の色。
/// </summary>
internal static class ProteinColors
{
    /// <summary>識別子・名前のどちらからも引ける表に足す（先に見つけたものを優先）。</summary>
    public static void AddTo(Dictionary<string, ModelColor> colors, byte[] protein)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(protein, writable: false), ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith("/InstanceProperties.bin", StringComparison.OrdinalIgnoreCase) || entry.Length > 64 << 20) continue;
                using var stream = entry.Open();
                var data = new byte[entry.Length];
                stream.ReadExactly(data);
                Read(colors, data);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            // 色が分からないだけなので、形はそのまま出す
        }
    }

    private static void Read(Dictionary<string, ModelColor> colors, byte[] data)
    {
        if (data.Length < 16) return;
        var size = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (size is < 16 or > 1 << 20) return;
        var pages = (data.Length - 16) / size;
        for (var p = 0; p < pages; p++)
        {
            var head = 16 + p * size;
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(head + 6)) != 1) continue;
            using var record = new MemoryStream();
            var seen = 0;
            for (var q = p; q >= 0 && q < pages && seen++ <= pages;)
            {
                var at = 16 + q * size;
                var length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 4)), size - 8);
                record.Write(data, at + 8, length);
                q = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
            }
            ReadRecord(colors, record.ToArray());
        }
    }

    private static void ReadRecord(Dictionary<string, ModelColor> colors, byte[] record)
    {
        var position = 0;
        var texts = new string[4];
        for (var i = 0; i < 4; i++)
        {
            if (position + 4 > record.Length) return;
            var n = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(position));
            if (n < 0 || n > 4096 || position + 4 + n > record.Length) return;
            texts[i] = Encoding.UTF8.GetString(record, position + 4, n);
            position += 4 + n;
        }
        // 物理の材質（強さ・熱など）は色を持たない
        if (texts[0].StartsWith("PhysMat", StringComparison.Ordinal) || texts[0].StartsWith("Structural", StringComparison.Ordinal)
            || texts[0].StartsWith("Thermal", StringComparison.Ordinal)) return;
        for (var i = position; i + 32 <= record.Length; i++)
        {
            // 不透明度 1（00 00 00 00 00 00 F0 3F）で終わる 4 つ組を探す
            if (record[i + 31] != 0x3F || record[i + 30] != 0xF0 || BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(i + 24)) != 0x3FF0000000000000) continue;
            var r = BinaryPrimitives.ReadDoubleLittleEndian(record.AsSpan(i));
            var g = BinaryPrimitives.ReadDoubleLittleEndian(record.AsSpan(i + 8));
            var b = BinaryPrimitives.ReadDoubleLittleEndian(record.AsSpan(i + 16));
            if (!Valid(r) || !Valid(g) || !Valid(b)) continue;
            var color = new ModelColor((float)r, (float)g, (float)b);
            if (texts[1].Length > 0) colors.TryAdd(texts[1], color);
            // 名前は同じものが何度も出ることがある（作った時の名前のまま）。識別子で引けないときだけ使う
            if (texts[2].Length > 0) colors.TryAdd(texts[2], color);
            return;
        }
    }

    private static bool Valid(double v) => v is >= 0 and <= 1 && (v == 0 || v > 1e-6);
}
