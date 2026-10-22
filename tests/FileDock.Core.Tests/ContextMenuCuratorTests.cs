using FileDock.Core.Settings;

namespace FileDock.Core.Tests;

public class ContextMenuCuratorTests
{
    private static string Default(string text, string verb = "", bool isDefault = false) =>
        ContextMenuCurator.Classify(ContextMenuCurator.DefaultRules, text, verb, isDefault);

    [Theory]
    [InlineData("プログラムから開く(&H)", "プログラムから開く")]
    [InlineData("Open w&ith Z&ed", "Open with Zed")]
    [InlineData("Tom && Jerry", "Tom & Jerry")]
    [InlineData("コピー(&C)\tCtrl+C", "コピー")]
    [InlineData("  &TortoiseGit  ", "TortoiseGit")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeText(string? input, string expected) => Assert.Equal(expected, ContextMenuCurator.NormalizeText(input));

    [Theory]
    [InlineData("開く(&O)", "open", ContextMenuCurator.Top)]
    [InlineData("切り取り(&T)", "cut", ContextMenuCurator.Top)]
    [InlineData("コピー(&C)", "copy", ContextMenuCurator.Top)]
    [InlineData("ショートカットの作成(&S)", "link", ContextMenuCurator.Top)]
    [InlineData("削除(&D)", "delete", ContextMenuCurator.Top)]
    [InlineData("名前の変更(&M)", "rename", ContextMenuCurator.Top)]
    [InlineData("プロパティ(&R)", "properties", ContextMenuCurator.Top)]
    [InlineData("編集(&E)", "Edit", ContextMenuCurator.Top)]
    [InlineData("印刷(&P)", "print", ContextMenuCurator.Top)]
    [InlineData("新規作成(&W)", "New", ContextMenuCurator.Top)]
    [InlineData("プログラムから開く(&H)", "openas", "開く")]
    [InlineData("Code で開く", "", "開く")]
    [InlineData("ターミナルで開く(&T)", "", "開く")]
    [InlineData("Open Git Ba&sh here", "git_shell", "開く")]
    [InlineData("Open Git &GUI here", "git_gui", "開く")]
    [InlineData("Open w&ith Z&ed", "", "開く")]
    [InlineData("メモ帳で編集", "", "開く")]
    [InlineData("Open Warp in new tab", "WarpTab", "開く")]
    [InlineData("Git &Commit -> \"master\"...", "Git Commit...", "Git")]
    [InlineData("&TortoiseGit", "", "Git")]
    [InlineData("Dropbox リンクをコピー（&L）", "", "Dropbox")]
    [InlineData("Dropbox.com で表示（&D）", "", "Dropbox")]
    [InlineData("共有…", "{7F4C5B83-2680-40AF-9AE9-2161AA759EF2}", "Dropbox")]
    [InlineData("ファイル情報...", "{96120edd-b791-4ff1-a6c8-7f88878f209e}", "Dropbox")]
    [InlineData("コピーを転送...", "{8BAA20BD-6EE8-40B6-A512-8B2C8A1B2935}", "Dropbox")]
    [InlineData("コピーを転送...", "{73961F92-4E9C-11EE-BE56-0242AC120002}", "Dropbox")]
    [InlineData("オンラインのみにする", "{0430E2DE-632B-4AD1-8F62-A53D61AE9C63}", "Dropbox")]
    [InlineData("フォルダへのアクセスを管理", "{2828BABC-4936-4609-9F99-9AE9D9B33BBC}", "Dropbox")]
    [InlineData("CRC SHA", "SevenZip.Checksum", ContextMenuCurator.Hidden)]
    [InlineData("アクセスを許可する(&G)", "Windows.Share", ContextMenuCurator.Hidden)]
    [InlineData("以前のバージョンの復元(&V)", "PreviousVersions", ContextMenuCurator.Hidden)]
    [InlineData("ライブラリに追加(&I)", "", ContextMenuCurator.Hidden)]
    [InlineData("送る(&N)", "", ContextMenuCurator.Other)]
    [InlineData("7-Zip", "SevenZip", ContextMenuCurator.Other)]
    [InlineData("パスのコピー(&A)", "copyaspath", ContextMenuCurator.Other)]
    public void DefaultRules(string text, string verb, string expected) => Assert.Equal(expected, Default(text, verb));

    [Fact]
    public void DefaultItemIsAlwaysTop()
    {
        Assert.Equal(ContextMenuCurator.Top, Default("タブを開く(&B)", "QTTabBar.openNewTab", isDefault: true));
        Assert.Equal(ContextMenuCurator.Top, ContextMenuCurator.Classify([new("タブ", ContextMenuCurator.Hidden)], "タブを開く", "x", isDefault: true));
    }

    [Fact]
    public void FirstMatchingRuleWins()
    {
        List<ContextMenuRule> rules = [new("Git Bash", "開く"), new("Git", "Git")];
        Assert.Equal("開く", ContextMenuCurator.Classify(rules, "Open Git Ba&sh here", ""));
        Assert.Equal("Git", ContextMenuCurator.Classify(rules, "Git Sync...", ""));
    }

    [Fact]
    public void PartialMatchIgnoresCaseAndAccelerators()
    {
        List<ContextMenuRule> rules = [new("open WITH", "開く"), new("tortoise&git", "Git")];
        Assert.Equal("開く", ContextMenuCurator.Classify(rules, "Open w&ith Z&ed", ""));
        Assert.Equal("Git", ContextMenuCurator.Classify(rules, "&TortoiseGit", ""));
    }

    [Fact]
    public void VerbMatchIsExactIgnoringCase()
    {
        List<ContextMenuRule> rules = [new("verb:Open", ContextMenuCurator.Top)];
        Assert.Equal(ContextMenuCurator.Top, ContextMenuCurator.Classify(rules, "x", "open"));
        Assert.Equal(ContextMenuCurator.Other, ContextMenuCurator.Classify(rules, "x", "openas"));
        Assert.Equal(ContextMenuCurator.Other, ContextMenuCurator.Classify(rules, "verb:open", ""));
        Assert.False(ContextMenuCurator.Matches("verb:", "x", ""));
    }

    [Fact]
    public void RegexMatchesNormalizedText()
    {
        List<ContextMenuRule> rules = [new("re:^git (sync|commit)", "Git"), new("re:[", "壊れた")];
        Assert.Equal("Git", ContextMenuCurator.Classify(rules, "Git &Commit -> \"master\"...", ""));
        Assert.Equal(ContextMenuCurator.Other, ContextMenuCurator.Classify(rules, "Git Clone...", "")); // 不正な正規表現は当たらない
    }

    [Fact]
    public void EmptyMatchNeverMatchesAndTargetsAreNormalized()
    {
        List<ContextMenuRule> rules = [new("", "Git"), new("  ", "Git"), new("Dropbox", " TOP "), new("x", "")];
        Assert.Equal(ContextMenuCurator.Top, ContextMenuCurator.Classify(rules, "Dropbox", ""));
        Assert.Equal(ContextMenuCurator.Other, ContextMenuCurator.Classify(rules, "x", ""));
        Assert.Equal(ContextMenuCurator.Hidden, ContextMenuCurator.NormalizeTarget("Hidden"));
    }

    [Fact]
    public void GroupOrderKeepsDefaultsThenRuleNamesWithOtherLast()
    {
        Assert.Equal(["開く", "Git", "Dropbox", ContextMenuCurator.Other], ContextMenuCurator.DefaultGroupOrder);
        Assert.Equal(ContextMenuCurator.DefaultGroupOrder, ContextMenuCurator.GroupOrder(ContextMenuCurator.DefaultRules));
        List<ContextMenuRule> rules = [new("a", "B"), new("b", ContextMenuCurator.Other), new("c", "A"), new("d", "b"), new("e", ContextMenuCurator.Hidden)];
        Assert.Equal(["開く", "Git", "Dropbox", "B", "A", ContextMenuCurator.Other], ContextMenuCurator.GroupOrder(rules));
    }

    [Fact]
    public void RuleInsertedAtTopDoesNotReorderGroups()
    {
        List<ContextMenuRule> rules = [new("VLCメディアプレイヤーで再生", ContextMenuCurator.Other), .. ContextMenuCurator.DefaultRules];
        Assert.Equal(ContextMenuCurator.DefaultGroupOrder, ContextMenuCurator.GroupOrder(rules));
    }

    [Fact]
    public void DefaultHandlerRulesDeferTortoiseGitAndSkipDropboxExt()
    {
        var resolved = ContextMenuCurator.ResolveHandlerRules(ContextMenuCurator.DefaultHandlerRules);
        Assert.Equal(
            [(new Guid("10A0FDD2-B0C0-4CD4-A7AE-E594CE3B91C8"), (string?)"Git"), (new Guid("ECD97DE5-3C8F-4ACB-AEEE-CCAB78F7711C"), null)],
            resolved);
    }

    [Fact]
    public void HandlerRulesSkipLoadBrokenAndDuplicates()
    {
        List<ContextMenuHandlerRule> rules =
        [
            new("{11111111-1111-1111-1111-111111111111}", "a", " Skip "),
            new("not a guid", "b", "Git"),
            new("22222222-2222-2222-2222-222222222222", "c", ContextMenuCurator.LoadHandler),
            new("{11111111-1111-1111-1111-111111111111}", "a again", "Git"),
            new("{33333333-3333-3333-3333-333333333333}", "d", " 開く "),
            new("{44444444-4444-4444-4444-444444444444}", "e", ""),
        ];
        Assert.Equal(
            [(new Guid("11111111-1111-1111-1111-111111111111"), (string?)null), (new Guid("33333333-3333-3333-3333-333333333333"), "開く")],
            ContextMenuCurator.ResolveHandlerRules(rules));
    }
}
