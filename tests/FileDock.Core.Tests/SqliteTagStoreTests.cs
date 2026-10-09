using FileDock.Core.Tags;

namespace FileDock.Core.Tests;

public class SqliteTagStoreTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string _dbPath;

    public SqliteTagStoreTests()
    {
        _dbPath = _temp.Combine("data", "nested", "tags.db");
    }

    public void Dispose() => _temp.Dispose();

    private SqliteTagStore Open() => new(_dbPath);

    /// <summary>NTFS なら ID が取れることを確かめる。FAT 等ではファイル ID 系の検証を省く。</summary>
    private static bool IdsAvailable(string path)
    {
        var ntfs = new DriveInfo(Path.GetPathRoot(path)!).DriveFormat == "NTFS";
        if (ntfs) Assert.NotNull(FileIdentity.TryGet(path));
        return ntfs;
    }

    [Fact]
    public void SeedsDefaultTagsOnlyOnce()
    {
        using (var store = Open())
        {
            var tags = store.GetTags();
            Assert.Equal(["レッド", "オレンジ", "イエロー", "グリーン", "ブルー", "パープル", "グレイ"], tags.Select(t => t.Name));
            Assert.Equal([TagColor.Red, TagColor.Orange, TagColor.Yellow, TagColor.Green, TagColor.Blue, TagColor.Purple, TagColor.Gray],
                tags.Select(t => t.Color));
            Assert.Equal(_dbPath, store.DatabasePath);
            foreach (var t in tags.Take(3)) store.DeleteTag(t.Id);
        }
        using (var store = Open())
        {
            Assert.Equal(4, store.GetTags().Count);
        }
    }

    [Fact]
    public void CreateUpdateFindReorder()
    {
        using var store = Open();
        var t = store.CreateTag("仕事", TagColor.Blue);
        Assert.Equal(t, store.FindTag(t.Id));
        Assert.Equal(t.Id, store.FindTagByName("仕事")!.Id);
        Assert.Equal(t.Id, store.GetTags()[^1].Id);

        Assert.Throws<ArgumentException>(() => store.CreateTag("レッド", TagColor.Red));
        store.CreateTag("work", TagColor.Red);
        Assert.Throws<ArgumentException>(() => store.CreateTag("WORK", TagColor.Red));
        Assert.Throws<ArgumentException>(() => store.CreateTag("  ", TagColor.Red));
        Assert.Throws<ArgumentException>(() => store.UpdateTag(t.Id, "ブルー", TagColor.Blue));

        store.UpdateTag(t.Id, "仕事2", TagColor.Green);
        Assert.Equal(("仕事2", TagColor.Green), (store.FindTag(t.Id)!.Name, store.FindTag(t.Id)!.Color));
        Assert.Equal(t.Id, store.FindTagByName("仕事2")!.Id);

        var ids = store.GetTags().Select(x => x.Id).ToList();
        store.ReorderTags([t.Id, ids[0]]);
        var reordered = store.GetTags().Select(x => x.Id).ToList();
        Assert.Equal(t.Id, reordered[0]);
        Assert.Equal(ids[0], reordered[1]);
        Assert.Equal(ids.Count, reordered.Count);
    }

    [Fact]
    public void AddRemoveClearAndCounts()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var blue = store.FindTagByName("ブルー")!.Id;
        var a = _temp.File(@"files\a.txt");
        var b = _temp.File(@"files\b.txt");

        store.AddTag([a, b], red);
        store.AddTag([a.ToUpperInvariant()], blue);
        Assert.Equal([red, blue], store.GetTagIds(a));
        Assert.Equal([red], store.GetTagIds(b));
        Assert.Equal(2, store.GetTagCounts()[red]);
        Assert.Equal(1, store.GetTagCounts()[blue]);
        Assert.Equal(0, store.GetTagCounts()[store.FindTagByName("グレイ")!.Id]);

        store.RemoveTag([b], red);
        Assert.Empty(store.GetTagIds(b));

        store.ClearTags([a]);
        Assert.Empty(store.GetTagIds(a));
        Assert.Equal(0, store.GetTagCounts()[red]);

        Assert.Throws<ArgumentException>(() => store.AddTag([a], 99999));
    }

    [Fact]
    public void GetTagIdsInFolderReturnsDirectChildrenOnly()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var folder = _temp.Dir("f");
        var child = _temp.File(@"f\child.txt");
        var deep = _temp.File(@"f\sub\deep.txt");
        var sub = _temp.Combine("f", "sub");
        store.AddTag([child, deep, sub, folder], red);

        var map = store.GetTagIdsInFolder(folder + "\\");
        Assert.Equal(2, map.Count);
        Assert.True(map.ContainsKey(child.ToUpperInvariant()));
        Assert.True(map.ContainsKey(sub));
        Assert.Equal([red], map[child]);
    }

    [Fact]
    public void NotifyMovedRewritesDescendantsButNotPrefixSibling()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var dir = _temp.Dir("proj");
        var inner = _temp.File(@"proj\a\inner.txt");
        var sibling = _temp.File(@"proj2\x.txt");
        store.AddTag([dir, inner, sibling], red);

        var newDir = _temp.Combine("renamed");
        Directory.Move(dir, newDir);
        store.NotifyMoved(dir, newDir);

        Assert.Empty(store.GetTagIds(dir));
        Assert.Empty(store.GetTagIds(inner));
        Assert.Equal([red], store.GetTagIds(newDir));
        Assert.Equal([red], store.GetTagIds(Path.Combine(newDir, "a", "inner.txt")));
        Assert.Equal([red], store.GetTagIds(sibling));
        Assert.Single(store.GetTagIdsInFolder(Path.Combine(newDir, "a")));
    }

    [Fact]
    public void NotifyCopiedDuplicatesAssignments()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var src = _temp.Dir("src");
        var file = _temp.File(@"src\f.txt");
        store.AddTag([src, file], red);

        var dst = _temp.Dir("dst");
        _temp.File(@"dst\f.txt");
        store.NotifyCopied(src, dst);

        Assert.Equal([red], store.GetTagIds(src));
        Assert.Equal([red], store.GetTagIds(file));
        Assert.Equal([red], store.GetTagIds(dst));
        Assert.Equal([red], store.GetTagIds(Path.Combine(dst, "f.txt")));
        Assert.Equal(4, store.GetTagCounts()[red]);
    }

    [Fact]
    public void DeleteTagRemovesAssignments()
    {
        using var store = Open();
        var tag = store.CreateTag("temp", TagColor.None);
        var f = _temp.File("x.txt");
        store.AddTag([f], tag.Id);
        store.DeleteTag(tag.Id);
        Assert.Null(store.FindTag(tag.Id));
        Assert.Empty(store.GetTagIds(f));
        Assert.False(store.GetTagCounts().ContainsKey(tag.Id));
    }

    [Fact]
    public void RaisesTagsChanged()
    {
        using var store = Open();
        var events = new List<TagsChangedEventArgs>();
        store.TagsChanged += (_, e) => events.Add(e);

        var tag = store.CreateTag("ev", TagColor.Red);
        Assert.True(events[^1].DefinitionsChanged);
        Assert.Empty(events[^1].AffectedPaths);

        var f = _temp.File("e.txt");
        store.AddTag([f], tag.Id);
        Assert.False(events[^1].DefinitionsChanged);
        Assert.Equal([f], events[^1].AffectedPaths);

        // コールバックの中から読める（ロックの外で発火している）
        IReadOnlyList<long>? inside = null;
        store.TagsChanged += (_, _) => inside = store.GetTagIds(f);
        store.RemoveTag([f], tag.Id);
        Assert.NotNull(inside);
        Assert.Empty(inside);
        Assert.Equal(3, events.Count);
    }

    [Fact]
    public void RelocatesFileMovedOutsideTheApp()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var original = _temp.File(@"a\doc.txt");
        store.AddTag([original], red);

        var moved = _temp.Combine("b", "renamed-doc.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(original, moved);

        if (!IdsAvailable(moved)) return;

        var paths = store.GetPathsWithTag(red);
        Assert.Equal([new TaggedPath(moved, true)], paths);
        Assert.Equal([red], store.GetTagIds(moved));
        Assert.Empty(store.GetTagIds(original));
    }

    [Fact]
    public void RelocatesDirectoryMovedOutsideTheApp()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var dir = _temp.Dir("folderA");
        var inner = _temp.File(@"folderA\in.txt");
        store.AddTag([dir, inner], red);

        var movedDir = _temp.Combine("folderB");
        Directory.Move(dir, movedDir);
        if (!IdsAvailable(movedDir)) return;

        var paths = store.GetPathsWithTag(red);
        Assert.Equal([new TaggedPath(movedDir, true), new TaggedPath(Path.Combine(movedDir, "in.txt"), true)], paths);
    }

    [Fact]
    public void FileIdentityIsStableAcrossRename()
    {
        var f = _temp.File("id.txt");
        if (!IdsAvailable(f)) return;
        var id1 = FileIdentity.TryGet(f)!;
        var g = _temp.Combine("id2.txt");
        File.Move(f, g);
        var id2 = FileIdentity.TryGet(g)!;
        Assert.Equal(id1.VolumeSerial, id2.VolumeSerial);
        Assert.Equal(id1.FileId, id2.FileId);
        Assert.Equal(g, FileIdentity.TryResolve(id1.VolumeSerial, id1.FileId), StringComparer.OrdinalIgnoreCase);
        Assert.NotNull(FileIdentity.TryGet(_temp.Path)); // フォルダも取れる
    }

    [Fact]
    public void PruneMissingRemovesUnresolvable()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var blue = store.FindTagByName("ブルー")!.Id;
        var keep = _temp.File("keep.txt");
        var gone = _temp.File("gone.txt");
        store.AddTag([keep, gone], red);
        store.AddTag([gone], blue);
        File.Delete(gone);

        var withTag = store.GetPathsWithTag(red);
        Assert.Contains(new TaggedPath(gone, false), withTag);
        Assert.Contains(new TaggedPath(keep, true), withTag);

        Assert.Equal(2, store.PruneMissing());
        Assert.Equal([new TaggedPath(keep, true)], store.GetPathsWithTag(red));
        Assert.Equal(0, store.PruneMissing());
    }

    [Fact]
    public void PruneMissingForOneTagKeepsOtherTags()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var blue = store.FindTagByName("ブルー")!.Id;
        var gone = _temp.File("gone.txt");
        store.AddTag([gone], red);
        store.AddTag([gone], blue);
        File.Delete(gone);

        Assert.Equal(1, store.CountMissing(red));
        Assert.Equal(1, store.CountMissing(red)); // 数えるだけでは消さない
        Assert.Equal(1, store.PruneMissing(red));
        Assert.Empty(store.GetPathsWithTag(red));
        Assert.Equal([new TaggedPath(gone, false)], store.GetPathsWithTag(blue));
    }

    [Fact]
    public void PruneMissingKeepsOfflineLocations()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        // 割り当てられていないドライブ文字（外した USB ディスク）と、届かない共有（オフラインの NAS）
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var letter = Enumerable.Range('G', 'Z' - 'G' + 1).Select(c => (char)c).First(c => !used.Contains(c));
        var unplugged = $@"{letter}:\photos\a.jpg";
        var offlineShare = @"\\localhost\FileDockNoSuchShare\b.jpg";
        var gone = _temp.File("gone.txt");
        store.AddTag([unplugged, offlineShare, gone], red);
        File.Delete(gone);

        var listed = store.GetPathsWithTag(red);
        Assert.All(listed, t => Assert.False(t.Exists)); // 表示上はどれも見つからない
        Assert.Equal(1, store.CountMissing(red));
        Assert.Equal(1, store.PruneMissing());
        Assert.Equal(new[] { offlineShare, unplugged }.Order(StringComparer.OrdinalIgnoreCase),
            store.GetPathsWithTag(red).Select(t => t.Path).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ReplacingMoveDropsTagsOfReplacedFile()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var blue = store.FindTagByName("ブルー")!.Id;
        var src = _temp.File(@"A\r.txt");
        var dst = _temp.File(@"B\r.txt");
        store.AddTag([src], red);
        store.AddTag([dst], blue);

        File.Move(src, dst, overwrite: true);
        store.NotifyMoved(src, dst, replacesDestination: true);
        Assert.Equal([red], store.GetTagIds(dst));
        Assert.Empty(store.GetTagIds(src));
    }

    [Fact]
    public void ReplacingCopyOfUntaggedFileClearsDestinationTags()
    {
        using var store = Open();
        var blue = store.FindTagByName("ブルー")!.Id;
        var src = _temp.File(@"A\r.txt");
        var dst = _temp.File(@"B\r.txt");
        store.AddTag([dst], blue);

        File.Copy(src, dst, overwrite: true);
        store.NotifyCopied(src, dst, replacesDestination: true);
        Assert.Empty(store.GetTagIds(dst));
    }

    [Fact]
    public void NonReplacingMoveAndCaseOnlyRenameKeepDestinationTags()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var blue = store.FindTagByName("ブルー")!.Id;
        var a = _temp.File("doc.txt");
        store.AddTag([a], red);

        // 大文字小文字だけの名前変更は「置き換え」ではない
        var upper = _temp.Combine("DOC.txt");
        File.Move(a, upper);
        store.NotifyMoved(a, upper, replacesDestination: true);
        Assert.Equal([red], store.GetTagIds(upper));

        // 監視からの通知（replacesDestination=false）は移動先の付与を消さない
        var other = _temp.File("other.txt");
        store.AddTag([other], blue);
        var tmp = _temp.File("doc.tmp");
        store.NotifyMoved(tmp, other);
        Assert.Equal([blue], store.GetTagIds(other));
    }

    [Fact]
    public void ConcurrentAccessIsSafe()
    {
        using var store = Open();
        var red = store.FindTagByName("レッド")!.Id;
        var files = Enumerable.Range(0, 40).Select(i => _temp.File($"c{i}.txt")).ToList();
        Parallel.ForEach(files, f =>
        {
            store.AddTag([f], red);
            store.GetTagIds(f);
            store.GetTagCounts();
        });
        Assert.Equal(40, store.GetTagCounts()[red]);
    }
}
