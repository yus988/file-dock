using FileDock.App.Docking;
using FileDock.App.Workspace;

namespace FileDock.App.Tests;

public class TabLockTests
{
    private static DockItem Item(string id, bool locked = false) => new(id, DockItemKind.Folder) { IsLocked = locked };

    [Fact]
    public void BulkCloseSkipsLockedTabsAndSelf()
    {
        var a = Item("a", locked: true);
        var b = Item("b");
        var c = Item("c");
        var d = Item("d", locked: true);
        var e = Item("e");
        var (others, rightOf) = TabManager.BulkCloseTargets([a, b, c, d, e], c);
        Assert.Equal(["b", "e"], others.Select(i => i.Id));
        Assert.Equal(["e"], rightOf.Select(i => i.Id));
    }

    [Fact]
    public void BulkCloseFromLockedTabStillClosesUnlockedOnes()
    {
        var a = Item("a");
        var b = Item("b", locked: true);
        var c = Item("c");
        var (others, rightOf) = TabManager.BulkCloseTargets([a, b, c], b);
        Assert.Equal(["a", "c"], others.Select(i => i.Id));
        Assert.Equal(["c"], rightOf.Select(i => i.Id));
    }

    [Fact]
    public void PanelsCannotBeLocked()
    {
        var panel = new DockItem("qa", DockItemKind.Panel) { IsLocked = true };
        Assert.False(panel.IsLocked);
        Assert.True(new DockItem("t", DockItemKind.Tag) { IsLocked = true }.IsLocked);
    }

    [Fact]
    public void LockedFlagRoundTripsThroughWorkspaceJson()
    {
        var data = new WorkspaceData
        {
            Items =
            [
                new DockItemData { Id = "a", Kind = DockItemData.FolderKind, Path = @"C:\a", Locked = true },
                new DockItemData { Id = "b", Kind = DockItemData.FolderKind, Path = @"C:\b" },
            ],
        };
        var json = DockLayoutSerializer.ToJson(data);
        // ロックしていないタブには書かない（旧版のファイルと同じ形）
        Assert.Equal(1, json.Split("\"locked\"").Length - 1);
        var back = DockLayoutSerializer.FromJson(json)!;
        Assert.True(back.Items[0].Locked);
        Assert.Null(back.Items[1].Locked);
    }
}
