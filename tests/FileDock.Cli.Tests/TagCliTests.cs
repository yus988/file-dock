using System.Text.Json;
using FileDock.Cli;
using FileDock.Core.Settings;
using FileDock.Core.Tags;

namespace FileDock.Cli.Tests;

/// <summary>TagCli.Run をプロセス内で呼ぶ。データは一時フォルダの --data-dir（本番の設定・タグには触れない）。</summary>
public sealed class TagCliTests : IDisposable
{
    private readonly string _root;
    private readonly string _dataDir;
    private readonly string _work;

    public TagCliTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "FileDockCliTests", Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_root, "データ");
        _work = Path.Combine(_root, "作業 フォルダ");
        Directory.CreateDirectory(_work);
    }

    public void Dispose()
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    private sealed record Result(int Code, string Out, string Err)
    {
        public JsonElement Json => JsonDocument.Parse(Out).RootElement;
    }

    private Result Run(params string[] args) => RunIn(_work, null, args);

    private Result RunIn(string cwd, string? stdin, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = TagCli.Run([.. args, "--data-dir", _dataDir], stdout, stderr, new StringReader(stdin ?? string.Empty), cwd);
        return new Result(code, stdout.ToString(), stderr.ToString());
    }

    private string File(string relative, string content = "x")
    {
        var p = Path.Combine(_work, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }

    private SqliteTagStore OpenStore() => new(Path.Combine(_dataDir, "tags.db"));

    private static string[] Paths(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public void ListShowsDefaultTags()
    {
        var r = Run("list");
        Assert.Equal(0, r.Code);
        Assert.Contains("レッド", r.Out);
        Assert.Contains("0 件", r.Out);

        var j = Run("list", "--json").Json;
        Assert.True(j.GetProperty("ok").GetBoolean());
        Assert.Equal("list", j.GetProperty("command").GetString());
        var tags = j.GetProperty("tags").EnumerateArray().ToList();
        Assert.Equal(7, tags.Count);
        Assert.Equal("レッド", tags[0].GetProperty("name").GetString());
        Assert.Equal("red", tags[0].GetProperty("color").GetString());
        Assert.Equal(0, tags[0].GetProperty("count").GetInt32());
        Assert.Equal(0, tags[0].GetProperty("sortOrder").GetInt32());
        Assert.True(tags[0].GetProperty("id").GetInt64() > 0);
        Assert.Equal("gray", tags[6].GetProperty("color").GetString());
    }

    [Fact]
    public void AddWithRelativeAndJapanesePaths()
    {
        var a = File(@"資料\見積.txt");
        var b = File("b.txt");

        var r = Run("add", "レッド", @"資料\見積.txt", "./b.txt", "--json");
        Assert.Equal(0, r.Code);
        var j = r.Json;
        Assert.False(j.GetProperty("created").GetBoolean());
        Assert.Equal("レッド", j.GetProperty("tag").GetProperty("name").GetString());
        Assert.Equal([a, b], Paths(j.GetProperty("paths")));
        Assert.Equal([a, b], Paths(j.GetProperty("added")));

        // "red" は色名でありタグ名ではない → タグが見つからない
        Assert.Equal(2, Run("add", "red", a).Code);
    }

    [Fact]
    public void AddIsIdempotentAndCaseInsensitiveTagName()
    {
        var a = File("a.txt");
        Assert.Equal(0, Run("create", "Work", "--color", "blue").Code);
        Assert.Equal(0, Run("add", "Work", a).Code);
        var j = Run("add", "WORK", "a.txt", "--json").Json;
        Assert.Empty(j.GetProperty("added").EnumerateArray());
        Assert.Equal([a], Paths(j.GetProperty("paths")));
    }

    [Fact]
    public void AddUnknownTagFailsWithoutCreate()
    {
        var a = File("a.txt");
        var r = Run("add", "案件A", a);
        Assert.Equal(2, r.Code);
        Assert.Contains("--create", r.Err);
        using var store = OpenStore();
        Assert.Null(store.FindTagByName("案件A"));
    }

    [Fact]
    public void AddCreateWithColor()
    {
        var a = File("a.txt");
        var j = Run("add", "案件A", a, "--create", "--color", "パープル", "--json").Json;
        Assert.True(j.GetProperty("created").GetBoolean());
        Assert.Equal("purple", j.GetProperty("tag").GetProperty("color").GetString());

        // 既にあれば作らず、色も変えない
        var b = File("b.txt");
        var j2 = Run("add", "案件A", b, "--create", "--color", "green", "--json").Json;
        Assert.False(j2.GetProperty("created").GetBoolean());
        Assert.Equal("purple", j2.GetProperty("tag").GetProperty("color").GetString());

        using var store = OpenStore();
        var tag = store.FindTagByName("案件A")!;
        Assert.Equal(2, store.GetTagCounts()[tag.Id]);

        // --color だけ（--create なし）は使い方の誤り
        Assert.Equal(1, Run("add", "案件A", a, "--color", "red").Code);
    }

    [Fact]
    public void AddMissingPathFailsUnlessAllowed()
    {
        var a = File("a.txt");
        var r = Run("add", "--create", "新規", a, "nothing.txt");
        Assert.Equal(2, r.Code);
        Assert.Contains("nothing.txt", r.Err);
        using (var store = OpenStore())
        {
            // 何も書かない（タグも作らない）
            Assert.Null(store.FindTagByName("新規"));
            Assert.Empty(store.GetTagIds(a));
        }

        var ok = Run("add", "--create", "新規", a, "nothing.txt", "--allow-missing", "--json");
        Assert.Equal(0, ok.Code);
        Assert.Equal(2, ok.Json.GetProperty("paths").GetArrayLength());
    }

    [Fact]
    public void AddByIdReference()
    {
        var a = File("a.txt");
        long id;
        using (var store = OpenStore()) id = store.FindTagByName("ブルー")!.Id;
        var j = Run("add", $"#{id}", a, "--json").Json;
        Assert.Equal("ブルー", j.GetProperty("tag").GetProperty("name").GetString());

        Assert.Equal(2, Run("add", "#99999", a).Code);
        Assert.Equal(2, Run("add", "#99999", a, "--create").Code); // #ID の新規作成はしない
    }

    [Fact]
    public void StdinPaths()
    {
        var a = File("一.txt");
        var b = File(@"sub\二.txt");
        var c = File("三.txt");
        var input = $"\"{a}\"\r\n\r\n  sub\\二.txt  \n'{c}'\n";
        var r = RunIn(_work, input, "add", "グリーン", "--stdin", "--json");
        Assert.Equal(0, r.Code);
        Assert.Equal([a, b, c], Paths(r.Json.GetProperty("paths")));

        var show = RunIn(_work, $"{a}\n{b}\n", "show", "--stdin", "--json");
        Assert.All(show.Json.GetProperty("items").EnumerateArray(),
            i => Assert.Equal("グリーン", i.GetProperty("tags")[0].GetProperty("name").GetString()));

        // --stdin 無しなら標準入力は読まない → パスが無いので使い方の誤り
        Assert.Equal(1, RunIn(_work, a, "show").Code);
        // 空の標準入力
        Assert.Equal(1, RunIn(_work, "\n\n", "clear", "--stdin").Code);
    }

    [Fact]
    public void RemoveAndClear()
    {
        var a = File("a.txt");
        var b = File("b.txt");
        Assert.Equal(0, Run("add", "レッド", a, b).Code);
        Assert.Equal(0, Run("add", "ブルー", a).Code);

        var rm = Run("remove", "レッド", a, b, "--json");
        Assert.Equal(0, rm.Code);
        Assert.Equal([a, b], Paths(rm.Json.GetProperty("removed")));
        var rm2 = Run("remove", "レッド", a, "--json").Json;
        Assert.Empty(rm2.GetProperty("removed").EnumerateArray());

        Assert.Equal(2, Run("remove", "無いタグ", a).Code);

        var clear = Run("clear", a, b, "--json");
        Assert.Equal(0, clear.Code);
        Assert.Equal([a], Paths(clear.Json.GetProperty("cleared")));
        using var store = OpenStore();
        Assert.Empty(store.GetTagIds(a));

        var human = Run("clear", "a.txt");
        Assert.Equal(0, human.Code);
        Assert.Contains("0 件", human.Out);
    }

    [Fact]
    public void ShowMarksMissingAndUntagged()
    {
        var a = File("a.txt");
        Run("add", "イエロー", a);
        Run("add", "グレイ", a);
        var j = Run("show", a, "gone.txt", "--json").Json;
        var items = j.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(a, items[0].GetProperty("path").GetString());
        Assert.True(items[0].GetProperty("exists").GetBoolean());
        Assert.Equal(["イエロー", "グレイ"], items[0].GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.False(items[1].GetProperty("exists").GetBoolean());
        Assert.Empty(items[1].GetProperty("tags").EnumerateArray());

        var human = Run("show", a, "gone.txt");
        Assert.Contains("イエロー, グレイ", human.Out);
        Assert.Contains("[見つかりません]", human.Out);
        Assert.Contains("（タグなし）", human.Out);
    }

    [Fact]
    public void FindWithUnderAndMissingMark()
    {
        var a = File(@"案件\a.txt");
        var b = File(@"案件\深い\b.txt");
        var c = File(@"他\c.txt");
        var gone = File(@"案件\消える.txt");
        Assert.Equal(0, Run("add", "オレンジ", a, b, c, gone).Code);
        System.IO.File.Delete(gone);

        var all = Run("find", "オレンジ", "--json").Json;
        Assert.Equal(4, all.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, all.GetProperty("under").ValueKind);

        var under = Run("find", "オレンジ", "--under", "案件", "--json").Json;
        Assert.Equal(Path.Combine(_work, "案件"), under.GetProperty("under").GetString());
        var items = under.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("path").GetString()!, i => i.GetProperty("exists").GetBoolean());
        Assert.Equal(3, items.Count);
        Assert.True(items[a]);
        Assert.True(items[b]);
        Assert.False(items[gone]);
        Assert.DoesNotContain(c, items.Keys);

        var human = Run("find", "オレンジ", "--under", "案件");
        Assert.Equal(0, human.Code);
        Assert.Contains(gone + "\t[見つかりません]", human.Out);
        Assert.Contains(a + Environment.NewLine, human.Out);

        // 該当なしでも成功
        var none = Run("find", "レッド");
        Assert.Equal(0, none.Code);
        Assert.Equal(string.Empty, none.Out);
        Assert.Equal(2, Run("find", "無いタグ").Code);
    }

    [Fact]
    public void CreateRenameColorDelete()
    {
        var created = Run("create", "請求書", "--color", "青", "--json");
        Assert.Equal(0, created.Code);
        var tag = created.Json.GetProperty("tag");
        Assert.Equal("blue", tag.GetProperty("color").GetString());
        var id = tag.GetProperty("id").GetInt64();

        Assert.Equal(1, Run("create", "請求書").Code); // 重複
        Assert.Equal(1, Run("create", "レッド").Code);
        Assert.Equal(0, Run("create", "色なし").Code);

        var renamed = Run("rename", $"#{id}", "請求書2026", "--json").Json;
        Assert.Equal("請求書2026", renamed.GetProperty("tag").GetProperty("name").GetString());
        Assert.Equal(1, Run("rename", "請求書2026", "レッド").Code);
        Assert.Equal(2, Run("rename", "無い", "x").Code);

        var recolored = Run("color", "請求書2026", "Orange", "--json").Json;
        Assert.Equal("orange", recolored.GetProperty("tag").GetProperty("color").GetString());
        Assert.Equal(0, Run("color", "請求書2026", "グレー").Code);
        Assert.Equal(0, Run("color", "請求書2026", "none").Code);
        Assert.Equal(1, Run("color", "請求書2026", "pink").Code);

        var a = File("a.txt");
        Run("add", "請求書2026", a);
        var noYes = Run("delete", "請求書2026");
        Assert.Equal(1, noYes.Code);
        Assert.Contains("--yes", noYes.Err);

        var deleted = Run("delete", "請求書2026", "--yes", "--json");
        Assert.Equal(0, deleted.Code);
        Assert.Equal(1, deleted.Json.GetProperty("removedAssignments").GetInt32());
        Assert.Equal(id, deleted.Json.GetProperty("deleted").GetProperty("id").GetInt64());
        using var store = OpenStore();
        Assert.Null(store.FindTag(id));
        Assert.Equal(TagColor.None, store.FindTagByName("色なし")!.Color);
    }

    [Theory]
    [InlineData("red", TagColor.Red)]
    [InlineData("ORANGE", TagColor.Orange)]
    [InlineData("イエロー", TagColor.Yellow)]
    [InlineData("グリーン", TagColor.Green)]
    [InlineData("ブルー", TagColor.Blue)]
    [InlineData("パープル", TagColor.Purple)]
    [InlineData("grey", TagColor.Gray)]
    [InlineData("グレイ", TagColor.Gray)]
    [InlineData("なし", TagColor.None)]
    [InlineData("レッド", TagColor.Red)]
    public void ColorNames(string name, TagColor expected)
    {
        Assert.Equal(0, Run("create", "t", "--color", name).Code);
        using var store = OpenStore();
        Assert.Equal(expected, store.FindTagByName("t")!.Color);
    }

    [Fact]
    public void UsageErrors()
    {
        Assert.Equal(1, Run().Code);
        Assert.Equal(1, Run("bogus").Code);
        Assert.Equal(1, Run("list", "extra").Code);
        Assert.Equal(1, Run("list", "--frobnicate").Code);
        Assert.Equal(1, Run("add").Code);
        Assert.Equal(1, Run("add", "レッド").Code);
        Assert.Equal(1, Run("find", "レッド", "--yes").Code); // このコマンドでは使えない
        Assert.Equal(1, Run("find", "レッド", "--under", "x", "y").Code);
        Assert.Equal(1, Run("rename", "レッド").Code);
        Assert.Equal(1, Run("create", "x", "--color", "magenta").Code);
        Assert.Equal(1, Run("list", "--json=1").Code);

        var j = Run("bogus", "--json");
        Assert.False(j.Json.GetProperty("ok").GetBoolean());
        Assert.Equal(1, j.Json.GetProperty("exitCode").GetInt32());
        Assert.Contains("bogus", j.Json.GetProperty("error").GetString());

        var nf = Run("find", "無いタグ", "--json");
        Assert.Equal(2, nf.Json.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void HelpExitsZero()
    {
        var r = Run("--help");
        Assert.Equal(0, r.Code);
        Assert.Contains("filedock-tag", r.Out);
        Assert.Contains("--json", r.Out);
        Assert.Equal(0, Run("help").Code);
        Assert.Equal(0, Run("add", "-h").Code);
    }

    [Fact]
    public void DatabaseErrorIsExitCode3()
    {
        // データフォルダの位置にファイルがあると DB を作れない
        var blocker = Path.Combine(_root, "blocked");
        System.IO.File.WriteAllText(blocker, "x");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = TagCli.Run(["list", "--json", "--data-dir", Path.Combine(blocker, "sub")], stdout, stderr, new StringReader(""), _work);
        Assert.Equal(3, code);
        Assert.Equal(3, JsonDocument.Parse(stdout.ToString()).RootElement.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void UsesTagDatabasePathFromSettings()
    {
        var custom = Path.Combine(_root, "別の場所", "my-tags.db");
        new JsonSettingsStore(_dataDir).Save(new AppSettings { TagDatabasePath = custom });
        Assert.Equal(0, Run("create", "設定のDB").Code);
        Assert.True(System.IO.File.Exists(custom));
        using var store = new SqliteTagStore(custom);
        Assert.NotNull(store.FindTagByName("設定のDB"));
        Assert.False(System.IO.File.Exists(Path.Combine(_dataDir, "tags.db")));
    }

    [Fact]
    public void RelativeDataDirAndDoubleDash()
    {
        var a = File("-dash.txt");
        var stdout = new StringWriter();
        var code = TagCli.Run(["add", "レッド", "--data-dir", "rel-data", "--json", "--", "-dash.txt"], stdout, new StringWriter(),
            new StringReader(""), _work);
        Assert.Equal(0, code);
        Assert.True(System.IO.File.Exists(Path.Combine(_work, "rel-data", "tags.db")));
        Assert.Equal([a], Paths(JsonDocument.Parse(stdout.ToString()).RootElement.GetProperty("paths")));
    }

    [Fact]
    public void ChangesAreSeenByMonitoringStore()
    {
        // 起動中のアプリ相当: 監視中のストアが CLI の書き込みを ReloadAll で受け取る
        Run("list");
        using var app = OpenStore();
        var reloads = 0;
        app.TagsChanged += (_, e) => { if (e.ReloadAll) Interlocked.Increment(ref reloads); };
        app.StartExternalChangeMonitoring(TimeSpan.FromMilliseconds(100));

        var a = File("a.txt");
        Assert.Equal(0, Run("add", "レッド", a).Code);
        var until = DateTime.UtcNow.AddSeconds(3);
        while (Volatile.Read(ref reloads) == 0 && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.True(Volatile.Read(ref reloads) > 0);
        Assert.Single(app.GetTagIds(a));
    }

    [Fact]
    public void PosixDrivePathsFromGitBashStdin()
    {
        var a = File("posix.txt");
        Assert.Equal(0, Run("add", "レッド", a).Code);
        // Git Bash は標準入力のパスを変換しない: /c/Users/... のまま届く
        var posix = "/" + char.ToLowerInvariant(a[0]) + a[2..].Replace('\\', '/');
        var shown = RunIn(_work, posix + "\n", "show", "--stdin", "--json").Json.GetProperty("items")[0];
        Assert.Equal(a, shown.GetProperty("path").GetString());
        Assert.True(shown.GetProperty("exists").GetBoolean());

        var removed = RunIn(_work, "/mnt" + posix + "\n", "remove", "レッド", "--stdin", "--json");
        Assert.Equal(0, removed.Code);
        Assert.Equal([a], Paths(removed.Json.GetProperty("removed")));

        Assert.Equal(@"C:\", TagCli.PosixDrivePath("/c"));
        Assert.Equal(@"D:\x\y", TagCli.PosixDrivePath("/cygdrive/d/x/y"));
        Assert.Null(TagCli.PosixDrivePath("/tmp/x"));
    }

    [Theory]
    [InlineData(@"\foo\bar.txt")]
    [InlineData("/tmp/x")]
    [InlineData("C:foo.txt")]
    public void DrivelessOrDriveRelativePathsAreRejected(string path)
    {
        var r = Run("show", path, "--json");
        Assert.Equal(1, r.Code);
        Assert.False(r.Json.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void RemoveReportsUnknownPaths()
    {
        var a = File("known.txt");
        Assert.Equal(0, Run("add", "レッド", a).Code);
        var typo = Path.Combine(_work, "typo.txt");
        var r = Run("remove", "レッド", a, typo, "--json");
        Assert.Equal(0, r.Code);
        Assert.Equal([typo], Paths(r.Json.GetProperty("unknown")));
        Assert.Contains("typo.txt", Run("clear", typo).Err);
    }

    [Fact]
    public void FindReportsStateAndPruneKeepsOffline()
    {
        var offlineDrive = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => $"{(char)c}:\\")
            .FirstOrDefault(root => !Directory.Exists(root));
        if (offlineDrive is null) return;
        var gone = File("gone.txt");
        var offline = Path.Combine(offlineDrive, "nas", "mitsumori.pdf");
        Assert.Equal(0, Run("add", "整理", gone, offline, "--create", "--allow-missing").Code);
        System.IO.File.Delete(gone);

        var items = Run("find", "整理", "--json").Json.GetProperty("items").EnumerateArray()
            .ToDictionary(e => e.GetProperty("path").GetString()!, e => e.GetProperty("state").GetString(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("missing", items[gone]);
        Assert.Equal("offline", items[offline]);

        Assert.Equal(1, Run("prune", "整理").Code); // --yes が必要
        var pruned = Run("prune", "整理", "--yes", "--json");
        Assert.Equal(0, pruned.Code);
        Assert.Equal(1, pruned.Json.GetProperty("pruned").GetInt32());
        Assert.Equal([offline], Run("find", "整理", "--json").Json.GetProperty("items").EnumerateArray()
            .Select(e => e.GetProperty("path").GetString()!));
    }

    [Fact]
    public void JsonWithoutCommandWritesJsonError()
    {
        var r = Run("--json");
        Assert.Equal(1, r.Code);
        Assert.False(r.Json.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void BrokenSettingsFailWithoutSwitchingDatabase()
    {
        var custom = Path.Combine(_root, "custom.db");
        Directory.CreateDirectory(_dataDir);
        var settingsPath = Path.Combine(_dataDir, "settings.json");
        System.IO.File.WriteAllText(settingsPath, "{ \"TagDatabasePath\": \"" + custom.Replace("\\", "\\\\") + "\" \"ShowHiddenFiles\": true }");

        var r = Run("list", "--json");
        Assert.Equal(3, r.Code);
        Assert.False(r.Json.GetProperty("ok").GetBoolean());
        Assert.True(System.IO.File.Exists(settingsPath)); // 退避（.bak への移動）をしない
        Assert.False(System.IO.File.Exists(settingsPath + ".bak"));
        Assert.False(System.IO.File.Exists(Path.Combine(_dataDir, "tags.db")));
    }

    [Fact]
    public void ParallelAddCreateOfSameNewTagAllSucceed()
    {
        Run("list");
        var files = Enumerable.Range(0, 8).Select(i => File($"p{i}.txt")).ToArray();
        var codes = new int[files.Length];
        Parallel.For(0, files.Length, i => codes[i] = Run("add", "並列", files[i], "--create", "--color", "green").Code);
        Assert.All(codes, c => Assert.Equal(0, c));
        var found = Run("find", "並列", "--json").Json.GetProperty("items").GetArrayLength();
        Assert.Equal(files.Length, found);
    }

    [Fact]
    public void LargeAddWithJsonListsAddedPaths()
    {
        var paths = Enumerable.Range(0, 3000).Select(i => Path.Combine(_work, "many", $"f{i:D5}.txt")).ToList();
        var r = RunIn(_work, string.Join("\n", paths), "add", "大量", "--create", "--stdin", "--allow-missing", "--json");
        Assert.Equal(0, r.Code);
        Assert.Equal(paths.Count, r.Json.GetProperty("added").GetArrayLength());
    }
}
