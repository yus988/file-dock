using MiruDock.App.Views;
using MiruDock.Shell;

namespace MiruDock.App.Tests;

/// <summary>クイックアクセスのドライブの行（DESIGN 4.8）。</summary>
public class QuickAccessDriveTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public void LetterFirst_CompactUsedOfTotal_FullTextInToolTip()
    {
        var entry = new LocationEntry("ローカル ディスク (C:)", @"C:\", LocationKind.Drive, Space: new DriveSpace(143 * Gb, 931 * Gb, "NTFS"));
        var item = QuickAccessPanel.DriveItem(entry);
        Assert.Equal("C: ローカル ディスク", item.Name);
        Assert.Equal("788/931 GB", item.Detail);
        Assert.Equal("C: ローカル ディスク\n使用 788 GB / 全体 931 GB（空き 143 GB）\nファイル システム: NTFS\nC:\\", item.ToolTipText);
    }

    [Fact]
    public void NoSpace_NoDetail_ToolTipIsPath()
    {
        var item = QuickAccessPanel.DriveItem(new LocationEntry(@"backup (\\nas) (Y:)", @"Y:\", LocationKind.Drive));
        Assert.Equal("Y: backup", item.Name);
        Assert.Null(item.Detail);
        Assert.Equal(@"Y:\", item.ToolTipText);
    }
}
