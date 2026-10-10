using FileDock.Core.Settings;

namespace FileDock.Core.Tests;

public sealed class TablacusFavoritesTests
{
    // 合成のサンプル（実際の menus.xml と同じ形: 1 行、Favorites 以外のメニューも並ぶ）
    private const string SampleXml =
        "<TablacusExplorer><Default Base=\"1\" Pos=\"-1\"><Item Name=\"Folder\" Filter=\"*.folder\" Type=\"Selected Items\" Icon=\"\">Open</Item></Default>"
        + "<Tabs Base=\"0\" Pos=\"0\"><Item Name=\"&amp;Close Tab\\t$2011\" Filter=\"*\" Type=\"Tabs\" Icon=\"\">Close Tab</Item></Tabs>"
        + "<Favorites Base=\"8\" Pos=\"-1\">"
        + "<Item Name=\"PC\" Filter=\"\" Type=\"Open\" Icon=\"\">17</Item>"
        + "<Item Name=\"Data (Q:)\" Filter=\"\" Type=\"Open\" Icon=\"\">Q:\\</Item>"
        + "<Item Name=\"Cloud\" Filter=\"\" Type=\"Open\" Icon=\"\">Dropbox</Item>"
        + "<Item Name=\"ダウンロード\" Filter=\"\" Type=\"Open\" Icon=\"\">ダウンロード</Item>"
        + "<Item Name=\"\" Filter=\"\" Type=\"Menus\" Icon=\"\">Separator</Item>"
        + "<Item Name=\"作業 &amp;&amp; 資料\" Filter=\"\" Type=\"Open\" Icon=\"\" Org=\"1\">{ROOT}\\work</Item>"
        + "<Item Name=\"消えた\" Filter=\"\" Type=\"Open\" Icon=\"\">{ROOT}\\gone</Item>"
        + "<Item Name=\"既存\" Filter=\"\" Type=\"Open\">{ROOT}\\existing\\</Item>"
        + "<Item Name=\"重複\" Filter=\"\" Type=\"Open in New Tab\">{ROOT}\\WORK</Item>"
        + "<Item Name=\"謎\" Filter=\"\" Type=\"Open\">nowhere-name</Item>"
        + "<Item Name=\"\" Filter=\"\" Type=\"Open\">{ROOT}\\noname</Item>"
        + "</Favorites><Tools Base=\"0\" Pos=\"0\"><Item Name=\"&amp;Options...\" Filter=\"\" Type=\"Options\" Icon=\"\">General</Item></Tools></TablacusExplorer>";

    [Fact]
    public void Parse_ReadsOnlyOpenItemsOfFavoritesInOrder()
    {
        var items = TablacusFavorites.Parse(SampleXml.Replace("{ROOT}", @"C:\r"));
        Assert.Equal(
            ["PC", "Data (Q:)", "Cloud", "ダウンロード", "作業 & 資料", "消えた", "既存", "重複", "謎", ""],
            items.Select(i => i.Name).ToArray());
        Assert.Equal("17", items[0].Target);
        Assert.Equal(@"C:\r\work", items[4].Target);
    }

    [Fact]
    public void Parse_NoFavoritesSection_ReturnsEmpty()
    {
        Assert.Empty(TablacusFavorites.Parse("<TablacusExplorer><Tools /></TablacusExplorer>"));
    }

    [Fact]
    public void Parse_InvalidXml_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => TablacusFavorites.Parse("<TablacusExplorer><Favorites>"));
    }

    [Theory]
    [InlineData("&Close Tab\\t$2011", "Close Tab")]
    [InlineData("Cl&ose Other Tabs", "Close Other Tabs")]
    [InlineData("A && B", "A & B")]
    [InlineData("映像素材", "映像素材")]
    public void CleanName_RemovesAccessKeysAndShortcut(string raw, string expected)
    {
        Assert.Equal(expected, TablacusFavorites.CleanName(raw));
    }

    [Fact]
    public void ShellNameFor_MapsJapaneseAndEnglishNames()
    {
        Assert.Equal("shell:Downloads", TablacusFavorites.ShellNameFor("ダウンロード"));
        Assert.Equal("shell:Desktop", TablacusFavorites.ShellNameFor("desktop"));
        Assert.Null(TablacusFavorites.ShellNameFor("Dropbox"));
    }

    [Fact]
    public void Plan_ResolvesSkipsAndKeepsOrder()
    {
        using var temp = new TempDir();
        var work = temp.Dir("work");
        var existing = temp.Dir("existing");
        var noname = temp.Dir("noname");
        var cloud = temp.Dir("cloud");
        var downloads = temp.Dir("dl");
        var items = TablacusFavorites.Parse(SampleXml.Replace("{ROOT}", temp.Path));

        var resolverCalls = new List<string>();
        string? Resolve(string name)
        {
            resolverCalls.Add(name);
            return name switch
            {
                "Dropbox" => cloud,
                "shell:Downloads" => downloads,
                _ => null,
            };
        }

        var plan = TablacusFavorites.Plan(items, [new FavoriteFolder("既存", existing)], Resolve, Directory.Exists);

        Assert.Equal(
            [("Cloud", cloud), ("ダウンロード", downloads), ("作業 & 資料", work), ("noname", noname)],
            plan.ToAdd.Select(f => (f.Name, f.Path)).ToArray());

        Assert.Equal(FavoriteImportSkipReason.SpecialItem, plan.Skipped.Single(s => s.Item.Name == "PC").Reason);
        Assert.Equal(FavoriteImportSkipReason.Duplicate, plan.Skipped.Single(s => s.Item.Name == "既存").Reason);
        Assert.Equal(FavoriteImportSkipReason.Duplicate, plan.Skipped.Single(s => s.Item.Name == "重複").Reason);
        Assert.Equal(FavoriteImportSkipReason.Unresolved, plan.Skipped.Single(s => s.Item.Name == "謎").Reason);
        var gone = plan.Skipped.Single(s => s.Item.Name == "消えた");
        Assert.Equal(FavoriteImportSkipReason.NotFound, gone.Reason);
        Assert.Equal(Path.Combine(temp.Path, "gone"), gone.ResolvedPath);
        // Q:\ はテスト環境に無い前提（あれば追加される）
        if (!Directory.Exists(@"Q:\"))
            Assert.Equal(FavoriteImportSkipReason.NotFound, plan.Skipped.Single(s => s.Item.Name == "Data (Q:)").Reason);

        // 名前だけの項目は、そのまま → shell: 形式の順に解決を試す
        Assert.Contains("ダウンロード", resolverCalls);
        Assert.Contains("shell:Downloads", resolverCalls);
        Assert.Equal(2, plan.Count(FavoriteImportSkipReason.Duplicate));
    }

    [Fact]
    public void Plan_DriveRootIsKeptAsRoot()
    {
        var items = new[] { new TablacusFavorite("OS (C:)", @"C:\"), new TablacusFavorite("C again", "C:") };
        var plan = TablacusFavorites.Plan(items, [], _ => null, _ => true);
        Assert.Equal(@"C:\", Assert.Single(plan.ToAdd).Path);
        Assert.Equal(FavoriteImportSkipReason.Duplicate, Assert.Single(plan.Skipped).Reason);
    }
}
