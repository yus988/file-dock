using FileDock.App.Views;

namespace FileDock.App.Tests;

/// <summary>クイックルック（DESIGN 4.15）の表示と Space の判定。</summary>
public sealed class QuickLookTests
{
    [Theory]
    [InlineData(0, 4, "1 / 4")]
    [InlineData(3, 4, "4 / 4")]
    [InlineData(1233, 12000, "1,234 / 12,000")]
    [InlineData(-1, 4, "")]
    [InlineData(4, 4, "")]
    [InlineData(0, 0, "")]
    public void FormatPosition(int index, int count, string expected)
        => Assert.Equal(expected, QuickLookView.FormatPosition(index, count));

    // 先頭文字の入力でのジャンプが続いている間（1 秒）の Space は名前の続き（クイックルックを開かない）
    [Theory]
    [InlineData("", 0, false)]
    [InlineData("a", 200, true)]
    [InlineData("ab", 1000, true)]
    [InlineData("a", 1001, false)]
    public void IsTypeAheadActive(string typed, int elapsedMs, bool expected)
    {
        var at = new DateTime(2026, 10, 11, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, FolderView.IsTypeAheadActive(typed, at, at.AddMilliseconds(elapsedMs)));
    }
}
