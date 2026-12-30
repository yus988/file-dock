using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using MiruDock.Documents.Archives;

namespace MiruDock.Documents.Tests;

public sealed class ArchiveListingTests : TempDirTest
{
    private static ArchiveContents Read(string path) => ArchiveListing.Read(path, CancellationToken.None);

    [Fact]
    public void Zip_ListsFilesAndFoldersWithoutLockingTheFile()
    {
        var path = Path.Combine(Dir, "a.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("資料/");
            using (var w = new StreamWriter(zip.CreateEntry("資料/メモ.txt").Open())) w.Write("hello");
        }

        var contents = Read(path);

        Assert.Equal(1, contents.FileCount);
        Assert.Equal(5, contents.TotalSize);
        Assert.Equal(new FileInfo(path).Length, contents.CompressedSize);
        Assert.Contains(contents.Entries, e => e is { Path: "資料", IsFolder: true });
        Assert.Contains(contents.Entries, e => e is { Path: "資料/メモ.txt", IsFolder: false, Size: 5 });
        File.Delete(path);
    }

    [Theory]
    [InlineData(true)] // 印の無い Shift_JIS
    [InlineData(false)] // 印の無い UTF-8
    public void Zip_NamesWithoutUtf8Flag(bool shiftJis)
    {
        var name = (shiftJis ? ShiftJis : Encoding.UTF8).GetBytes("表/報告①.txt");
        var path = Write("n.zip", StoredZip(name));
        Assert.Equal("表/報告①.txt", Assert.Single(Read(path).Entries).Path);
    }

    [Theory]
    [InlineData("a.tar", false)]
    [InlineData("a.tgz", true)]
    [InlineData("a.unitypackage", true)]
    public void Tar_Lists(string file, bool gzip)
    {
        var memory = new MemoryStream();
        using (var tar = new TarWriter(memory, leaveOpen: true))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "dir/"));
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./dir/日本語.bin") { DataStream = new MemoryStream(new byte[3000]) });
        }
        var bytes = memory.ToArray();
        var contents = Read(Write(file, gzip ? Gzip(bytes) : bytes));

        Assert.Equal(["dir", "dir/日本語.bin"], contents.Entries.Select(e => e.Path));
        Assert.Equal(3000, contents.TotalSize);
        Assert.Equal(gzip, contents.CompressedSize is not null);
    }

    [Fact]
    public void DeepPathsAreCappedAndDotEntriesSkipped()
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("./");
            zip.CreateEntry(string.Join('/', Enumerable.Repeat("a", 100)));
        }
        var entry = Assert.Single(Read(Write("deep.zip", memory.ToArray())).Entries);
        Assert.Equal(32, entry.Path.Split('/').Length);
    }

    [Fact]
    public void Gzip_SingleFileShowsNameAndSize()
    {
        var contents = Read(Write("log.txt.gz", Gzip(new byte[12345])));
        var entry = Assert.Single(contents.Entries);
        Assert.Equal("log.txt", entry.Path);
        Assert.Equal(12345, entry.Size);
    }

    [Theory]
    [InlineData("a.7z")]
    [InlineData("a.tar.xz")]
    [InlineData("a.tar.bz2")]
    [InlineData("a.tar.zst")]
    [InlineData("a.cab")]
    [InlineData("a.iso")]
    public void ExternalTar_Lists(string name)
    {
        var source = Directory.CreateDirectory(Path.Combine(Dir, "src")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "資料"));
        File.WriteAllBytes(Path.Combine(source, "資料", "報告 書.txt"), new byte[1234]);
        var path = Path.Combine(Dir, name);
        // cab はフォルダを持てない形式があるので、ファイルだけを入れる
        if (name.EndsWith(".cab", StringComparison.Ordinal)) MakeArchive(Path.Combine(source, "資料"), path, "報告 書.txt");
        else MakeArchive(source, path, "資料");

        var contents = Read(path);

        var file = Assert.Single(contents.Entries, e => !e.IsFolder);
        Assert.EndsWith("報告 書.txt", file.Path);
        Assert.Equal(1234, file.Size);
        Assert.Equal(1234, contents.TotalSize);
        Assert.NotNull(file.Modified);
        Assert.False(contents.Truncated);
    }

    [Theory]
    [InlineData("x.7z")]
    [InlineData("x.rar")]
    [InlineData("x.zip")]
    [InlineData("x.tar.gz")]
    [InlineData("x.bz2")]
    [InlineData("x.iso")]
    public void Broken_GivesOneLineReason(string name)
    {
        var ex = Assert.Throws<DocumentReadException>(() => Read(Write(name, Encoding.ASCII.GetBytes("this is not an archive at all"))));
        Assert.DoesNotContain("\n", ex.Message);
    }

    [Fact]
    public void RandomBytesAfterSignatures_DoNotLeakOtherExceptions()
    {
        var random = new Random(1);
        byte[][] signatures = [[0x50, 0x4B, 3, 4], [0x1F, 0x8B, 8, 0], [(byte)'7', (byte)'z', 0xBC, 0xAF]];
        foreach (var signature in signatures)
        {
            for (var n = 0; n < 5; n++)
            {
                var bytes = new byte[600];
                random.NextBytes(bytes);
                signature.CopyTo(bytes, 0);
                try
                {
                    Read(Write("r.bin", bytes));
                }
                catch (DocumentReadException)
                {
                }
            }
        }
    }

    [Fact]
    public void Cancellation_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveListing.Read(Write("a.gz", Gzip([1])), cts.Token));
    }

    [Theory]
    [InlineData(@"back\\slash", @"back\slash")]
    [InlineData(@"a\343\201\202b", "aあb")]
    [InlineData("そのまま.txt", "そのまま.txt")]
    public void Unescape_TarNames(string input, string expected) => Assert.Equal(expected, ExternalTar.Unescape(input, Encoding.UTF8));

    private static void MakeArchive(string folder, string archive, string item)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"))
        {
            WorkingDirectory = folder,
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "-a", "-cf", archive, item }) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        process.WaitForExit(30_000);
        Assert.Equal(0, process.ExitCode);
    }

    private static byte[] Gzip(byte[] bytes)
    {
        var memory = new MemoryStream();
        using (var gzip = new GZipStream(memory, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(bytes);
        return memory.ToArray();
    }

    /// <summary>中身が空の項目を 1 つ持つ zip（汎用フラグは 0）。</summary>
    private static byte[] StoredZip(byte[] name)
    {
        var memory = new MemoryStream();
        var w = new BinaryWriter(memory);
        w.Write(0x04034B50);
        w.Write((short)20);
        w.Write(new byte[2 + 2 + 4 + 4 + 4 + 4]);
        w.Write((short)name.Length);
        w.Write((short)0);
        w.Write(name);
        var central = (int)memory.Position;
        w.Write(0x02014B50);
        w.Write((short)20);
        w.Write((short)20);
        w.Write(new byte[2 + 2 + 4 + 4 + 4 + 4]);
        w.Write((short)name.Length);
        w.Write(new byte[2 + 2 + 2 + 2 + 4 + 4]);
        w.Write(name);
        var size = (int)memory.Position - central;
        w.Write(0x06054B50);
        w.Write(0);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(size);
        w.Write(central);
        w.Write((short)0);
        return memory.ToArray();
    }
}
