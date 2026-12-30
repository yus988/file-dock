using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using MiruDock.Documents;

namespace MiruDock.App.Views.Extras;

/// <summary>フォントのファイル（ttf otf ttc otc）の中の書体を読む。</summary>
internal static class FontFaces
{
    public const long MaxFileBytes = 100L * 1024 * 1024;
    private const int MaxFaces = 64;
    private static readonly TimeSpan KeepCopies = TimeSpan.FromDays(1);

    public sealed record Face(string Family, string Style, GlyphTypeface Typeface)
    {
        public string Title => $"{Family} {Style}";
    }

    public static string CopyRoot => Path.Combine(Path.GetTempPath(), "MiruDock", "fonts");

    /// <summary>
    /// 書体を読む。WPF はフォントのファイルを掴んだままにするので、元は読んで閉じ、%TEMP% の写しを開く。
    /// </summary>
    public static IReadOnlyList<Face> Load(string path, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxFileBytes) throw new DocumentReadException("フォントが大きすぎるため表示しません");
            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("フォントを読み込めません", ex);
        }

        var count = FaceCount(bytes);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var copy = Copy(bytes, Path.GetExtension(path));
            var faces = new List<Face>(count);
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // ttc の中の書体は URI の "#番号" で選ぶ
                var uri = new UriBuilder(new Uri(copy));
                if (count > 1) uri.Fragment = i.ToString(CultureInfo.InvariantCulture);
                var typeface = new GlyphTypeface(uri.Uri);
                // 表の読み取りは使う時まで遅れるので、壊れていればここで分かるようにする
                _ = typeface.CharacterToGlyphMap.Count + typeface.AdvanceWidths.Count + typeface.GlyphCount + typeface.Height + typeface.Baseline;
                faces.Add(new Face(Name(typeface.FamilyNames), Name(typeface.FaceNames), typeface));
            }
            return faces;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Broken(ex);
        }
    }

    private static DocumentReadException Broken(Exception? inner = null) => new("フォントを開けません（壊れているか、対応していない形式です）", inner);

    /// <summary>先頭の印と表の場所を確かめて、書体の数を返す（明らかに壊れたものは WPF に渡さない）。</summary>
    internal static int FaceCount(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) throw Broken();
        if (!data.StartsWith("ttcf"u8))
        {
            CheckTables(data, 0);
            return 1;
        }
        var count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        if (count is 0 or > MaxFaces || 12 + 4 * count > (uint)data.Length) throw Broken();
        for (var i = 0; i < count; i++) CheckTables(data, BinaryPrimitives.ReadUInt32BigEndian(data[(12 + 4 * i)..]));
        return (int)count;
    }

    private static void CheckTables(ReadOnlySpan<byte> data, uint offset)
    {
        if (offset > data.Length - 12) throw Broken();
        var font = data[(int)offset..];
        var version = BinaryPrimitives.ReadUInt32BigEndian(font);
        // TrueType・"OTTO"・"true"
        if (version is not (0x00010000 or 0x4F54544F or 0x74727565)) throw Broken();
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
        if (tables == 0 || 12 + 16 * tables > font.Length) throw Broken();
        for (var i = 0; i < tables; i++)
        {
            var record = font[(12 + 16 * i)..];
            var start = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if ((long)start + length > data.Length) throw Broken();
        }
    }

    /// <summary>中身のハッシュの名前のフォルダに写す（同じ中身は使い回す）。古い写しはこの時に消す。</summary>
    private static string Copy(byte[] bytes, string extension)
    {
        var folder = Path.Combine(CopyRoot, Convert.ToHexString(SHA256.HashData(bytes), 0, 16));
        var copy = Path.Combine(folder, "font" + extension.ToLowerInvariant());
        DeleteOld(CopyRoot, folder, DateTime.UtcNow - KeepCopies);
        Directory.CreateDirectory(folder);
        var info = new FileInfo(copy);
        if (!info.Exists || info.Length != bytes.Length)
        {
            var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, copy, overwrite: true);
        }
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
        return copy;
    }

    internal static void DeleteOld(string root, string keep, DateTime before)
    {
        if (!Directory.Exists(root)) return;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (folder.Equals(keep, StringComparison.OrdinalIgnoreCase) || Directory.GetLastWriteTimeUtc(folder) >= before) continue;
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 使用中なら次の機会に消す
            }
        }
    }

    private static string Name(IDictionary<CultureInfo, string> names)
    {
        foreach (var culture in new[] { "ja-JP", "en-US" })
        {
            if (names.TryGetValue(CultureInfo.GetCultureInfo(culture), out var value)) return value;
        }
        return names.Values.FirstOrDefault() ?? string.Empty;
    }
}
