using FileDock.Core.Settings;

namespace FileDock.Core.Tests;

public class MouseGesturesTests
{
    [Theory]
    [InlineData("ud", "UD")]
    [InlineData("↑↓", "UD")]
    [InlineData("U U D", "UD")]
    [InlineData("LLR", "LR")]
    [InlineData("U-L", "UL")]
    [InlineData("X", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalize(string? input, string expected) => Assert.Equal(expected, MouseGestures.Normalize(input));

    [Fact]
    public void ToArrows() => Assert.Equal("←→↑↓", MouseGestures.ToArrows("LRUD"));

    [Theory]
    [InlineData("L", MouseGestureAction.Back)]
    [InlineData("R", MouseGestureAction.Forward)]
    [InlineData("U", MouseGestureAction.NewTab)]
    [InlineData("D", MouseGestureAction.CloseTab)]
    [InlineData("UD", MouseGestureAction.Refresh)]
    [InlineData("DU", MouseGestureAction.ReopenClosedTab)]
    [InlineData("LR", MouseGestureAction.None)]
    public void DefaultBindings(string gesture, MouseGestureAction expected)
        => Assert.Equal(expected, MouseGestures.Resolve(null, gesture));

    [Fact]
    public void LaterBindingWinsAndUnknownActionIsIgnored()
    {
        var bindings = new List<MouseGestureBinding>
        {
            new("L", "Back"),
            new("←", "up"),
            new("R", "NoSuchAction"),
        };
        Assert.Equal(MouseGestureAction.Up, MouseGestures.Resolve(bindings, "L"));
        Assert.Equal(MouseGestureAction.None, MouseGestures.Resolve(bindings, "R"));
    }

    [Fact]
    public void RecognizerIgnoresSmallMovesAndMergesSameDirection()
    {
        var r = new MouseGestureRecognizer(24);
        r.Start(100, 100);
        Assert.False(r.Move(110, 105)); // しきい値未満
        Assert.False(r.HasStrokes);
        Assert.True(r.Move(100, 70)); // 上
        Assert.False(r.Move(102, 40)); // 上が続く
        Assert.True(r.Move(100, 80)); // 下
        Assert.Equal("UD", r.Strokes);
    }

    [Fact]
    public void RecognizerUsesDominantAxis()
    {
        var r = new MouseGestureRecognizer(24);
        r.Start(0, 0);
        r.Move(-30, 20); // 横の方が大きい → 左
        Assert.Equal("L", r.Strokes);
        r.Start(0, 0);
        Assert.Equal(string.Empty, r.Strokes);
    }

    [Fact]
    public void SettingsRoundTripKeepsBindings()
    {
        using var dir = new TempDir();
        var store = new JsonSettingsStore(dir.Path);
        var s = store.Load();
        s.MouseGestureBindings = [new("UD", "Refresh"), new("DR", "ReopenClosedTab")];
        store.Save(s);
        var loaded = new JsonSettingsStore(dir.Path).Load();
        Assert.True(loaded.MouseGesturesEnabled);
        Assert.Equal(2, loaded.MouseGestureBindings!.Count);
        Assert.Equal(MouseGestureAction.ReopenClosedTab, MouseGestures.Resolve(loaded.MouseGestureBindings, "↓→"));
    }
}
