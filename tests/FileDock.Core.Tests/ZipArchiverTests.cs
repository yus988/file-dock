using System.IO.Compression;
using FileDock.Core.FileSystem;
using FileDock.Core.Settings;

namespace FileDock.Core.Tests;

public class ZipArchiverTests
{
    [Fact]
    public void NameFollowsFirstItemLikeExplorer()
    {
        using var dir = new TempDir();
        var file = dir.File("report.pdf");
        var folder = dir.Dir("photos");

        Assert.Equal(dir.Combine("report.zip"), ZipArchiver.ChooseName(dir.Path, [file, folder]));
        Assert.Equal(dir.Combine("photos.zip"), ZipArchiver.ChooseName(dir.Path, [folder, file]));

        dir.File("report.zip");
        dir.File("report (2).zip");
        Assert.Equal(dir.Combine("report (3).zip"), ZipArchiver.ChooseName(dir.Path, [file]));
    }

    [Fact]
    public void CreateIncludesFoldersFilesAndEmptyFolders()
    {
        using var dir = new TempDir();
        var file = dir.File("a.txt", "hello");
        dir.File(@"sub\b.txt", "world");
        dir.Dir(@"sub\empty");
        var zip = dir.Combine("out.zip");

        ZipArchiver.Create(zip, [file, dir.Combine("sub")]);

        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(["a.txt", "sub/b.txt", "sub/empty/"], names);
        using var reader = new StreamReader(archive.GetEntry("sub/b.txt")!.Open());
        Assert.Equal("world", reader.ReadToEnd());
    }

    [Fact]
    public void CreateNeverOverwritesAndRemovesPartialZipOnFailure()
    {
        using var dir = new TempDir();
        var file = dir.File("a.txt");
        var existing = dir.File("taken.zip", "keep");
        Assert.Throws<IOException>(() => ZipArchiver.Create(existing, [file]));
        Assert.Equal("keep", File.ReadAllText(existing));

        var zip = dir.Combine("partial.zip");
        Assert.Throws<FileNotFoundException>(() => ZipArchiver.Create(zip, [file, dir.Combine("missing.txt")]));
        Assert.False(File.Exists(zip));
    }

    [Fact]
    public void DropboxItemsAreInsideTheRootButNotTheRootItself()
    {
        string[] roots = [@"C:\Dropbox"];
        Assert.True(DropboxCommands.IsInside(@"C:\Dropbox\work\a.txt", roots));
        Assert.True(DropboxCommands.IsInside(@"c:\dropbox\work", roots));
        Assert.False(DropboxCommands.IsInside(@"C:\Dropbox", roots));
        Assert.False(DropboxCommands.IsInside(@"C:\DropboxOther\a.txt", roots));
        Assert.False(DropboxCommands.IsInside(@"C:\Dropbox\a.txt", []));
    }
}
