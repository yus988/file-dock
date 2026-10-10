using FileDock.App.Services;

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
    public void MatchForPrefersText()
    {
        Assert.Equal("7-Zip", ContextMenuObservations.MatchFor(new("7-Zip", "SevenZip")));
        Assert.Equal("verb:openas", ContextMenuObservations.MatchFor(new("", "openas")));
    }
}
