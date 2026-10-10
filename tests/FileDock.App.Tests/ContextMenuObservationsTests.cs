using FileDock.App.Services;
using FileDock.Core.Settings;

namespace FileDock.App.Tests;

public class ContextMenuObservationsTests
{
    [Fact]
    public void RecordsNewestFirstWithoutDuplicates()
    {
        var o = new ContextMenuObservations();
        o.Record([("開く(&O)", "open"), ("7-Zip", "SevenZip")]);
        o.Record([("&TortoiseGit", ""), ("開く(&O)", "open")]);
        Assert.Equal(
            [new ObservedMenuEntry("TortoiseGit", ""), new ObservedMenuEntry("開く", "open"), new ObservedMenuEntry("7-Zip", "SevenZip")],
            o.Snapshot());
    }

    [Fact]
    public void SkipsEmptyEntriesAndKeepsCapacity()
    {
        var o = new ContextMenuObservations(3);
        o.Record([("", ""), ("a", ""), ("b", ""), ("A", "")]);
        o.Record([("c", ""), ("d", "")]);
        Assert.Equal(["c", "d", "a"], o.Snapshot().Select(e => e.Text));
    }

    [Fact]
    public void MatchForIsExactToTheChosenItem()
    {
        Assert.Equal("verb:SevenZip", ContextMenuObservations.MatchFor(new("7-Zip", "SevenZip")));
        Assert.Equal("verb:openas", ContextMenuObservations.MatchFor(new("", "openas")));
        // 動詞が無ければ表示名の完全一致（部分一致で「Code で開く」などを巻き込まない）
        var match = ContextMenuObservations.MatchFor(new("開く", ""));
        Assert.True(ContextMenuCurator.Matches(match, "開く", ""));
        Assert.False(ContextMenuCurator.Matches(match, "Code で開く", ""));
        Assert.False(ContextMenuCurator.Matches(match, "プログラムから開く", ""));
        var dotted = ContextMenuObservations.MatchFor(new("Git Sync...", ""));
        Assert.True(ContextMenuCurator.Matches(dotted, "Git Sync...", ""));
        Assert.False(ContextMenuCurator.Matches(dotted, "Git Sync..x", ""));
    }

    [Fact]
    public void RecordsDefaultFlag()
    {
        var o = new ContextMenuObservations();
        o.Record([("タブを開く(&B)", "QTTabBar.openNewTab", true), ("7-Zip", "SevenZip", false)]);
        Assert.Equal([true, false], o.Snapshot().Select(e => e.IsDefault));
    }
}
