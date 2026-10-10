using System.Text.Encodings.Web;
using System.Text.Json;
using FileDock.Core.Paths;
using FileDock.Core.Settings;
using FileDock.Core.Tags;
using Microsoft.Data.Sqlite;

namespace FileDock.Cli;

/// <summary>
/// filedock-tag の本体。エージェント（Claude Code / Codex）がシェルからタグを操作するためのコマンド（DESIGN 4.13）。
/// Console を直接触らないので、テストからプロセス内で呼べる。
/// </summary>
public static class TagCli
{
    public const int ExitOk = 0;
    public const int ExitUsage = 1;
    public const int ExitNotFound = 2;
    public const int ExitDatabase = 3;

    private sealed class CliException(int exitCode, string message) : Exception(message)
    {
        public int ExitCode { get; } = exitCode;
    }

    private sealed class Options
    {
        public string? Command;
        public readonly List<string> Positionals = [];
        public readonly HashSet<string> Given = new(StringComparer.Ordinal);
        public bool Json, Create, AllowMissing, Stdin, Yes, Help;
        public string? Color, Under, DataDir;
    }

    private static readonly string[] ValueOptions = ["color", "under", "data-dir"];
    private static readonly string[] FlagOptions = ["json", "create", "allow-missing", "stdin", "yes", "help"];

    // コマンドごとに使えるオプション（--json --data-dir --help は全コマンド共通）
    private static readonly Dictionary<string, string[]> CommandOptions = new(StringComparer.Ordinal)
    {
        ["list"] = [],
        ["add"] = ["create", "color", "allow-missing", "stdin"],
        ["remove"] = ["stdin"],
        ["clear"] = ["stdin"],
        ["show"] = ["stdin"],
        ["find"] = ["under"],
        ["create"] = ["color"],
        ["rename"] = [],
        ["color"] = [],
        ["delete"] = ["yes"],
        ["prune"] = ["yes"],
    };

    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = true,
        // 日本語をエスケープせずに出す（読みやすさのため。JSON としては同値）
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly (string[] Names, TagColor Color)[] ColorNames =
    [
        (["red", "レッド", "赤"], TagColor.Red),
        (["orange", "オレンジ", "橙"], TagColor.Orange),
        (["yellow", "イエロー", "黄"], TagColor.Yellow),
        (["green", "グリーン", "緑"], TagColor.Green),
        (["blue", "ブルー", "青"], TagColor.Blue),
        (["purple", "パープル", "紫"], TagColor.Purple),
        (["gray", "grey", "グレイ", "グレー", "灰"], TagColor.Gray),
        (["none", "なし", "無し"], TagColor.None),
    ];

    /// <summary>エントリポイント。戻り値は終了コード（0 成功 / 1 使い方の誤り / 2 タグ・パスが見つからない / 3 DB エラー）。</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin, string currentDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(stdin);
        ArgumentException.ThrowIfNullOrEmpty(currentDirectory);

        var json = args.Contains("--json");
        try
        {
            var options = Parse(args);
            json = options.Json;
            if (options.Help || options.Command is null || options.Command == "help")
            {
                if (options.Command is null && !options.Help)
                {
                    if (json) return Fail(ExitUsage, "コマンドを指定してください（--help で使い方を表示）", json, stdout, stderr);
                    stderr.Write(Usage);
                    return ExitUsage;
                }
                stdout.Write(Usage);
                return ExitOk;
            }
            ValidateOptions(options);
            return Execute(options, stdout, stderr, stdin, currentDirectory);
        }
        catch (CliException ex)
        {
            return Fail(ex.ExitCode, ex.Message, json, stdout, stderr);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Fail(ExitDatabase, $"タグ DB のエラー: {ex.Message}", json, stdout, stderr);
        }
        catch (Exception ex)
        {
            // 想定外の失敗でも終了コード・JSON の約束（0〜3、--json なら {ok:false}）を守る
            return Fail(ExitDatabase, $"予期しないエラー: {ex.Message}", json, stdout, stderr);
        }
    }

    // ---- 引数 ----

    private static Options Parse(string[] args)
    {
        var o = new Options();
        var onlyPositionals = false;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (onlyPositionals || a.Length < 2 || a[0] != '-')
            {
                if (o.Command is null && !onlyPositionals) o.Command = a;
                else o.Positionals.Add(a);
                continue;
            }
            if (a == "--")
            {
                onlyPositionals = true;
                continue;
            }
            if (a is "-h" or "-?" or "/?")
            {
                o.Help = true;
                continue;
            }
            if (!a.StartsWith("--", StringComparison.Ordinal))
                throw new CliException(ExitUsage, $"不明なオプション: {a}（--help で使い方を表示）");

            var body = a[2..];
            string? inline = null;
            var eq = body.IndexOf('=');
            if (eq >= 0)
            {
                inline = body[(eq + 1)..];
                body = body[..eq];
            }
            var name = body.ToLowerInvariant();
            if (ValueOptions.Contains(name))
            {
                var value = inline;
                if (value is null)
                {
                    if (i + 1 >= args.Length) throw new CliException(ExitUsage, $"--{name} に値がありません。");
                    value = args[++i];
                }
                switch (name)
                {
                    case "color": o.Color = value; break;
                    case "under": o.Under = value; break;
                    case "data-dir": o.DataDir = value; break;
                }
            }
            else if (FlagOptions.Contains(name))
            {
                if (inline is not null) throw new CliException(ExitUsage, $"--{name} は値を取りません。");
                switch (name)
                {
                    case "json": o.Json = true; break;
                    case "create": o.Create = true; break;
                    case "allow-missing": o.AllowMissing = true; break;
                    case "stdin": o.Stdin = true; break;
                    case "yes": o.Yes = true; break;
                    case "help": o.Help = true; break;
                }
            }
            else
            {
                throw new CliException(ExitUsage, $"不明なオプション: {a}（--help で使い方を表示）");
            }
            o.Given.Add(name);
        }
        return o;
    }

    private static void ValidateOptions(Options o)
    {
        if (!CommandOptions.TryGetValue(o.Command!, out var allowed))
            throw new CliException(ExitUsage, $"不明なコマンド: {o.Command}（--help で使い方を表示）");
        foreach (var name in o.Given)
        {
            if (name is "json" or "data-dir" or "help") continue;
            if (!allowed.Contains(name))
                throw new CliException(ExitUsage, $"{o.Command} では --{name} を使えません。");
        }
        if (o.Command == "add" && o.Color is not null && !o.Create)
            throw new CliException(ExitUsage, "add の --color は --create と一緒に指定します（作成するタグの色）。");
    }

    private static void ExpectPositionals(Options o, int count, string usage)
    {
        if (o.Positionals.Count != count)
            throw new CliException(ExitUsage, $"引数の数が違います。使い方: filedock-tag {usage}");
    }

    // ---- 実行 ----

    private static int Execute(Options o, TextWriter stdout, TextWriter stderr, TextReader stdin, string cwd)
    {
        // 引数の検査（DB を開く前に済ませる）
        switch (o.Command)
        {
            case "list": ExpectPositionals(o, 0, "list"); break;
            case "find": ExpectPositionals(o, 1, "find <タグ> [--under <フォルダ>]"); break;
            case "create": ExpectPositionals(o, 1, "create <名前> [--color <色>]"); break;
            case "rename": ExpectPositionals(o, 2, "rename <タグ> <新しい名前>"); break;
            case "color": ExpectPositionals(o, 2, "color <タグ> <色>"); break;
            case "delete": ExpectPositionals(o, 1, "delete <タグ> --yes"); break;
            case "prune": ExpectPositionals(o, 1, "prune <タグ> --yes"); break;
        }
        if (o.Command == "delete" && !o.Yes)
            throw new CliException(ExitUsage, "削除には --yes が必要です（タグとその付与がすべて消えます）。");
        if (o.Command == "prune" && !o.Yes)
            throw new CliException(ExitUsage, "整理には --yes が必要です（見つからない項目からタグを外します）。");
        var color = o.Color is null ? (TagColor?)null : ParseColor(o.Color);
        TagColor? colorArg = o.Command == "color" ? ParseColor(o.Positionals[1]) : null;

        IReadOnlyList<string> paths = [];
        if (o.Command is "add" or "remove" or "clear" or "show")
        {
            var raw = o.Command is "clear" or "show" ? o.Positionals : o.Positionals.Skip(1).ToList();
            if (o.Command is "add" or "remove" && o.Positionals.Count == 0)
                throw new CliException(ExitUsage, $"タグを指定してください。使い方: filedock-tag {o.Command} <タグ> <パス…>");
            paths = ResolvePaths(raw, o.Stdin ? stdin : null, cwd);
            if (paths.Count == 0)
                throw new CliException(ExitUsage, "パスを指定してください（引数か --stdin）。");
        }
        var under = o.Under is null ? null : ResolvePath(o.Under, cwd);

        using var store = OpenStore(o, cwd);
        var output = new Output(o.Json, o.Command!, stdout, stderr);
        switch (o.Command)
        {
            case "list": List(store, output); break;
            case "add": Add(store, output, o, paths, color); break;
            case "remove": Remove(store, output, o.Positionals[0], paths); break;
            case "clear": Clear(store, output, paths); break;
            case "show": Show(store, output, paths); break;
            case "find": Find(store, output, o.Positionals[0], under); break;
            case "create": Create(store, output, o.Positionals[0], color ?? TagColor.None); break;
            case "rename": Rename(store, output, o.Positionals[0], o.Positionals[1]); break;
            case "color": Recolor(store, output, o.Positionals[0], colorArg!.Value); break;
            case "delete": Delete(store, output, o.Positionals[0]); break;
            case "prune": Prune(store, output, o.Positionals[0]); break;
        }
        output.Flush();
        return ExitOk;
    }

    private static SqliteTagStore OpenStore(Options o, string cwd)
    {
        // アプリ（AppServices）と同じ解決: settings.json の TagDatabasePath、無ければ DataDirectory\tags.db
        var settings = new JsonSettingsStore(o.DataDir is null ? null : Path.GetFullPath(o.DataDir, cwd));
        // 読むだけ（壊れた settings.json を退避しない）。読めなければ既定の DB へ黙って切り替えず、エラーにする
        AppSettings? loaded = null;
        string? error = null;
        for (var attempt = 0; attempt < 3 && loaded is null; attempt++)
        {
            if (attempt > 0) Thread.Sleep(100); // アプリの保存（置き換え）と重なった場合
            if (settings.TryLoad(out var s, out error)) loaded = s;
        }
        if (loaded is null)
            throw new CliException(ExitDatabase, $"settings.json を読めません（{settings.SettingsFilePath}）: {error}");
        var configured = loaded.TagDatabasePath;
        var dbPath = string.IsNullOrWhiteSpace(configured) ? Path.Combine(settings.DataDirectory, "tags.db") : configured;
        return new SqliteTagStore(dbPath);
    }

    private static void List(SqliteTagStore store, Output output)
    {
        var counts = store.GetTagCounts();
        var tags = store.GetTags();
        output.Json(w =>
        {
            w.WriteStartArray("tags");
            foreach (var t in tags) WriteTag(w, t, counts.GetValueOrDefault(t.Id));
            w.WriteEndArray();
        });
        if (tags.Count == 0) output.Note("タグがありません。");
        foreach (var t in tags)
            output.Line($"#{t.Id}\t{t.Name}\t{ColorName(t.Color)}\t{counts.GetValueOrDefault(t.Id)} 件");
    }

    private static void Add(SqliteTagStore store, Output output, Options o, IReadOnlyList<string> paths, TagColor? color)
    {
        if (!o.AllowMissing)
        {
            var missing = paths.Where(p => !Exists(p)).ToList();
            if (missing.Count > 0)
            {
                throw new CliException(ExitNotFound,
                    "見つからないパスがあります（--allow-missing で付与できます）:" + Environment.NewLine
                    + string.Join(Environment.NewLine, missing.Select(p => "  " + p)));
            }
        }

        var reference = o.Positionals[0];
        var tag = FindTag(store, reference);
        var created = false;
        if (tag is null)
        {
            if (!o.Create) throw new CliException(ExitNotFound, $"タグが見つかりません: {reference}（--create で作成できます）");
            if (reference.StartsWith('#') && long.TryParse(reference.AsSpan(1), out _))
                throw new CliException(ExitNotFound, $"タグが見つかりません: {reference}（#ID のタグは作成できません）");
            // 確認と作成を 1 つのトランザクションで（並列に同じタグを --create しても重複エラーにしない）
            try
            {
                (tag, created) = store.FindOrCreateTag(reference, color ?? TagColor.None);
            }
            catch (ArgumentException ex)
            {
                throw new CliException(ExitUsage, StripParamName(ex));
            }
        }

        var added = paths.Where(p => !store.GetTagIds(p).Contains(tag.Id)).ToList();
        try
        {
            store.AddTag(paths.ToList(), tag.Id);
        }
        catch (ArgumentException) when (store.FindTag(tag.Id) is null)
        {
            // 付与の途中で別のプロセスがタグを削除した
            throw new CliException(ExitNotFound, $"タグが見つかりません: {reference}（付与の途中で削除されました）");
        }

        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, tag);
            w.WriteBoolean("created", created);
            WritePaths(w, "paths", paths);
            WritePaths(w, "added", added);
        });
        if (created) output.Line($"タグ「{tag.Name}」(#{tag.Id}, {ColorLabel(tag.Color)}) を作成しました。");
        output.Line($"タグ「{tag.Name}」を {paths.Count} 件に付けました（新たに付けたもの {added.Count} 件）。");
        if (output.IsJson) return;
        var addedSet = new HashSet<string>(added, StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths) output.Line((addedSet.Contains(p) ? "  + " : "  = ") + p);
    }

    private static void Remove(SqliteTagStore store, Output output, string reference, IReadOnlyList<string> paths)
    {
        var tag = RequireTag(store, reference);
        var tagIds = paths.ToDictionary(p => p, store.GetTagIds, StringComparer.OrdinalIgnoreCase);
        var removed = paths.Where(p => tagIds[p].Contains(tag.Id)).ToList();
        var unknown = paths.Where(p => tagIds[p].Count == 0 && !Exists(p)).ToList();
        store.RemoveTag(paths.ToList(), tag.Id);
        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, tag);
            WritePaths(w, "paths", paths);
            WritePaths(w, "removed", removed);
            WritePaths(w, "unknown", unknown);
        });
        output.Line($"タグ「{tag.Name}」を {removed.Count} 件から外しました（指定 {paths.Count} 件）。");
        foreach (var p in removed) output.Line("  - " + p);
        NoteUnknown(output, unknown);
    }

    private static void Clear(SqliteTagStore store, Output output, IReadOnlyList<string> paths)
    {
        var cleared = paths.Where(p => store.GetTagIds(p).Count > 0).ToList();
        var clearedSet = new HashSet<string>(cleared, StringComparer.OrdinalIgnoreCase);
        var unknown = paths.Where(p => !clearedSet.Contains(p) && !Exists(p)).ToList();
        store.ClearTags(paths.ToList());
        output.Json(w =>
        {
            WritePaths(w, "paths", paths);
            WritePaths(w, "cleared", cleared);
            WritePaths(w, "unknown", unknown);
        });
        output.Line($"{cleared.Count} 件のタグをすべて外しました（指定 {paths.Count} 件）。");
        foreach (var p in cleared) output.Line("  - " + p);
        NoteUnknown(output, unknown);
    }

    /// <summary>存在せずタグの記録も無いパス（パスの書き間違い・解釈の違いの可能性）を知らせる。</summary>
    private static void NoteUnknown(Output output, IReadOnlyList<string> unknown)
    {
        if (unknown.Count == 0) return;
        output.Note($"存在せず、タグの記録も無いパスが {unknown.Count} 件あります（パスを確かめてください）:");
        foreach (var p in unknown) output.Note("  ? " + p);
    }

    private static void Show(SqliteTagStore store, Output output, IReadOnlyList<string> paths)
    {
        var byId = store.GetTags().ToDictionary(t => t.Id);
        var items = paths
            .Select(p => (Path: p, State: StateOf(p),
                Tags: store.GetTagIds(p).Select(id => byId.GetValueOrDefault(id)).OfType<TagDefinition>().ToList()))
            .ToList();
        output.Json(w =>
        {
            w.WriteStartArray("items");
            foreach (var (path, state, tags) in items)
            {
                w.WriteStartObject();
                w.WriteString("path", path);
                w.WriteBoolean("exists", state == TaggedPathState.Ok);
                w.WriteString("state", StateName(state));
                w.WriteStartArray("tags");
                foreach (var t in tags) WriteTag(w, t);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        foreach (var (path, state, tags) in items)
        {
            var names = tags.Count == 0 ? "（タグなし）" : string.Join(", ", tags.Select(t => t.Name));
            output.Line($"{path}{StateLabel(state)}\t{names}");
        }
    }

    private static void Find(SqliteTagStore store, Output output, string reference, string? under)
    {
        var tag = RequireTag(store, reference);
        var items = store.GetPathsWithTag(tag.Id)
            .Where(p => under is null || PathUtil.IsSameOrDescendant(under, p.Path))
            .ToList();
        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, tag);
            if (under is null) w.WriteNull("under");
            else w.WriteString("under", under);
            w.WriteStartArray("items");
            foreach (var p in items)
            {
                w.WriteStartObject();
                w.WriteString("path", p.Path);
                w.WriteBoolean("exists", p.Exists);
                w.WriteString("state", StateName(p.State));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        if (items.Count == 0) output.Note($"タグ「{tag.Name}」の付いた項目はありません。");
        foreach (var p in items) output.Line(p.State == TaggedPathState.Ok ? p.Path : p.Path + "\t" + StateLabel(p.State).Trim());
    }

    private static void Prune(SqliteTagStore store, Output output, string reference)
    {
        var tag = RequireTag(store, reference);
        // オフライン（外したドライブ・NAS）の項目は消さない（SqliteTagStore.PruneMissing）
        var pruned = store.PruneMissing(tag.Id);
        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, tag);
            w.WriteNumber("pruned", pruned);
        });
        output.Line($"タグ「{tag.Name}」を、見つからない {pruned} 件から外しました（オフラインのドライブ・共有の項目は残します）。");
    }

    private static string StateName(TaggedPathState state) => state switch
    {
        TaggedPathState.Ok => "ok",
        TaggedPathState.Offline => "offline",
        _ => "missing",
    };

    private static string StateLabel(TaggedPathState state) => state switch
    {
        TaggedPathState.Ok => "",
        TaggedPathState.Offline => "  [オフライン]",
        _ => "  [見つかりません]",
    };

    /// <summary>show 用の状態。無い場合、ドライブ・共有のルートに届かなければオフライン。</summary>
    private static TaggedPathState StateOf(string path)
    {
        if (Exists(path)) return TaggedPathState.Ok;
        try
        {
            var root = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && Directory.Exists(root) ? TaggedPathState.Missing : TaggedPathState.Offline;
        }
        catch (Exception)
        {
            return TaggedPathState.Offline;
        }
    }

    private static void Create(SqliteTagStore store, Output output, string name, TagColor color)
    {
        var tag = CreateTagOrThrow(store, name, color);
        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, tag);
        });
        output.Line($"タグ「{tag.Name}」(#{tag.Id}, {ColorLabel(tag.Color)}) を作成しました。");
    }

    private static void Rename(SqliteTagStore store, Output output, string reference, string newName)
    {
        var tag = RequireTag(store, reference);
        UpdateOrThrow(store, tag.Id, newName, tag.Color);
        var updated = store.FindTag(tag.Id)!;
        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, updated);
        });
        output.Line($"タグ「{tag.Name}」の名前を「{updated.Name}」に変えました。");
    }

    private static void Recolor(SqliteTagStore store, Output output, string reference, TagColor color)
    {
        var tag = RequireTag(store, reference);
        UpdateOrThrow(store, tag.Id, tag.Name, color);
        var updated = store.FindTag(tag.Id)!;
        output.Json(w =>
        {
            w.WritePropertyName("tag");
            WriteTag(w, updated);
        });
        output.Line($"タグ「{updated.Name}」の色を {ColorLabel(updated.Color)} にしました。");
    }

    private static void Delete(SqliteTagStore store, Output output, string reference)
    {
        var tag = RequireTag(store, reference);
        var count = store.GetTagCounts().GetValueOrDefault(tag.Id);
        store.DeleteTag(tag.Id);
        output.Json(w =>
        {
            w.WritePropertyName("deleted");
            WriteTag(w, tag);
            w.WriteNumber("removedAssignments", count);
        });
        output.Line($"タグ「{tag.Name}」(#{tag.Id}) を削除しました（外れた付与 {count} 件）。");
    }

    // ---- タグ・色・パス ----

    private static TagDefinition? FindTag(SqliteTagStore store, string reference)
    {
        var r = reference.Trim();
        if (r.StartsWith('#') && long.TryParse(r.AsSpan(1), out var id))
            return store.FindTag(id) ?? store.FindTagByName(r);
        return r.Length == 0 ? null : store.FindTagByName(r);
    }

    private static TagDefinition RequireTag(SqliteTagStore store, string reference)
        => FindTag(store, reference) ?? throw new CliException(ExitNotFound, $"タグが見つかりません: {reference}");

    private static TagDefinition CreateTagOrThrow(SqliteTagStore store, string name, TagColor color)
    {
        try
        {
            return store.CreateTag(name, color);
        }
        catch (ArgumentException ex)
        {
            throw new CliException(ExitUsage, StripParamName(ex));
        }
    }

    private static void UpdateOrThrow(SqliteTagStore store, long id, string name, TagColor color)
    {
        try
        {
            store.UpdateTag(id, name, color);
        }
        catch (ArgumentException ex)
        {
            // 別のプロセスが先に削除した
            if (store.FindTag(id) is null) throw new CliException(ExitNotFound, $"タグが見つかりません: #{id}");
            throw new CliException(ExitUsage, StripParamName(ex));
        }
    }

    // ArgumentException.Message には " (Parameter 'name')" が付くので、日本語の本文だけ返す
    private static string StripParamName(ArgumentException ex)
    {
        var m = ex.Message;
        var i = ex.ParamName is null ? -1 : m.LastIndexOf(" (Parameter", StringComparison.Ordinal);
        return i > 0 ? m[..i] : m;
    }

    private static TagColor ParseColor(string raw)
    {
        var s = raw.Trim();
        foreach (var (names, color) in ColorNames)
        {
            if (names.Any(n => string.Equals(n, s, StringComparison.OrdinalIgnoreCase))) return color;
        }
        throw new CliException(ExitUsage,
            $"不明な色: {raw}（red orange yellow green blue purple gray none、またはレッド オレンジ イエロー グリーン ブルー パープル グレイ なし）");
    }

    private static string ColorName(TagColor color) => color.ToString().ToLowerInvariant();

    private static string ColorLabel(TagColor color) => color switch
    {
        TagColor.Red => "レッド",
        TagColor.Orange => "オレンジ",
        TagColor.Yellow => "イエロー",
        TagColor.Green => "グリーン",
        TagColor.Blue => "ブルー",
        TagColor.Purple => "パープル",
        TagColor.Gray => "グレイ",
        _ => "色なし",
    };

    private static List<string> ResolvePaths(IEnumerable<string> args, TextReader? stdin, string cwd)
    {
        var raw = new List<string>(args);
        if (stdin is not null)
        {
            var text = stdin.ReadToEnd();
            raw.AddRange(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        return raw.Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => ResolvePath(r, cwd))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>絶対パス・file:// URI・%ENV%・~ は PathInput で、相対パスはカレントフォルダ基準で解釈し、正規化したフルパスを返す。</summary>
    private static string ResolvePath(string raw, string cwd)
    {
        var s = raw.Trim();
        // Git Bash（MSYS）・WSL・Cygwin の書き方: /c/Users/… /mnt/c/… /cygdrive/c/…（標準入力は MSYS が変換しない）
        if (PosixDrivePath(StripQuotes(s)) is { } posix) s = posix;
        var absolute = PathInput.Normalize(s);
        if (absolute is not null) return absolute;

        var relative = StripQuotes(s).Replace('/', '\\');
        if (relative.Length == 0) throw new CliException(ExitUsage, $"パスを解釈できません: {raw}");
        // ドライブの無い絶対パス（\foo、/tmp/x）・ドライブ相対（C:foo）を、カレントフォルダのドライブで黙って解釈しない
        if (Path.IsPathRooted(relative) && !Path.IsPathFullyQualified(relative))
            throw new CliException(ExitUsage, $"パスを解釈できません: {raw}（ドライブ付きの絶対パスか相対パスを指定してください）");
        try
        {
            return PathUtil.NormalizeFullPath(Path.GetFullPath(relative, cwd));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliException(ExitUsage, $"パスを解釈できません: {raw}");
        }
    }

    /// <summary>/c/…・/mnt/c/…・/cygdrive/c/… を C:\… にする。該当しなければ null。</summary>
    public static string? PosixDrivePath(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^/(?:(?:mnt|cygdrive)/)?([A-Za-z])(?:/(.*))?$");
        if (!m.Success) return null;
        return char.ToUpperInvariant(m.Groups[1].Value[0]) + ":\\" + m.Groups[2].Value.Replace('/', '\\');
    }

    private static string StripQuotes(string s)
    {
        while (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            s = s[1..^1].Trim();
        return s.Trim('"');
    }

    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---- 出力 ----

    private static void WriteTag(Utf8JsonWriter w, TagDefinition t, int? count = null)
    {
        w.WriteStartObject();
        w.WriteNumber("id", t.Id);
        w.WriteString("name", t.Name);
        w.WriteString("color", ColorName(t.Color));
        w.WriteNumber("sortOrder", t.SortOrder);
        if (count is { } c) w.WriteNumber("count", c);
        w.WriteEndObject();
    }

    private static void WritePaths(Utf8JsonWriter w, string name, IEnumerable<string> paths)
    {
        w.WriteStartArray(name);
        foreach (var p in paths) w.WriteStringValue(p);
        w.WriteEndArray();
    }

    private static int Fail(int exitCode, string message, bool json, TextWriter stdout, TextWriter stderr)
    {
        stderr.WriteLine($"エラー: {message}");
        if (json)
        {
            stdout.WriteLine(BuildJson(w =>
            {
                w.WriteBoolean("ok", false);
                w.WriteNumber("exitCode", exitCode);
                w.WriteString("error", message);
            }));
        }
        return exitCode;
    }

    private static string BuildJson(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, JsonOptions))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>--json なら JSON 1 個だけを stdout へ、そうでなければ人向けの行を stdout（補足は stderr）へ。</summary>
    private sealed class Output(bool json, string command, TextWriter stdout, TextWriter stderr)
    {
        private Action<Utf8JsonWriter>? _json;

        public bool IsJson => json;

        public void Json(Action<Utf8JsonWriter> body) => _json = body;

        public void Line(string text)
        {
            if (!json) stdout.WriteLine(text);
        }

        public void Note(string text)
        {
            if (!json) stderr.WriteLine(text);
        }

        public void Flush()
        {
            if (!json) return;
            stdout.WriteLine(BuildJson(w =>
            {
                w.WriteBoolean("ok", true);
                w.WriteString("command", command);
                _json?.Invoke(w);
            }));
        }
    }

    // ---- 使い方 ----

    internal const string Usage = """
        filedock-tag — FileDock のタグを操作する（エージェント・スクリプト向け）

        使い方:
          filedock-tag list                                  タグ一覧（ID・名前・色・件数）
          filedock-tag add <タグ> <パス…> [--create [--color <色>]] [--allow-missing] [--stdin]
                                                             付与（--create: タグが無ければ作る）
          filedock-tag remove <タグ> <パス…> [--stdin]       外す
          filedock-tag clear <パス…> [--stdin]               すべてのタグを外す
          filedock-tag show <パス…> [--stdin]                各パスのタグ
          filedock-tag find <タグ> [--under <フォルダ>]      タグの付いたパス（見つからないものに印）
          filedock-tag create <名前> [--color <色>]          タグを作る
          filedock-tag rename <タグ> <新しい名前>            名前を変える
          filedock-tag color <タグ> <色>                     色を変える
          filedock-tag delete <タグ> --yes                   タグとその付与をすべて消す
          filedock-tag prune <タグ> --yes                    見つからない項目からタグを外す（オフラインの項目は残す）

        <タグ>  名前（大文字小文字無視）または #ID（例 #3）
        <色>    red orange yellow green blue purple gray none
                レッド オレンジ イエロー グリーン ブルー パープル グレイ なし
        <パス>  絶対パス・相対パス（カレントフォルダ基準）。引用符は外す。/c/… /mnt/c/… は C:\… として読む。
                ドライブの無い絶対パス（\foo、/tmp/x）・ドライブ相対（C:foo）はエラー。
                --stdin で改行区切りのパスを標準入力（UTF-8）から読む（引数のパスに追加）。
                add は存在しないパスをエラーにする（--allow-missing で許可）。

        共通オプション:
          --json             機械可読な JSON を標準出力へ 1 個だけ出す
          --data-dir <dir>   データフォルダ（既定 %APPDATA%\FileDock。環境変数 FILEDOCK_DATA_DIR と同じ）
          --help, -h         この説明
          --                 以降をすべてパスとして扱う

        終了コード: 0 成功 / 1 使い方の誤り（不明な色・重複したタグ名・--yes なしの delete を含む）
                    2 タグ・パスが見つからない / 3 DB エラー

        JSON（--json）:
          共通    {"ok": true, "command": "<コマンド>", ...}
          失敗    {"ok": false, "exitCode": <1|2|3>, "error": "<メッセージ>"}
          <tag>   {"id": 1, "name": "レッド", "color": "red", "sortOrder": 0}
          list    "tags": [<tag> + "count": <件数>]
          add     "tag": <tag>, "created": bool, "paths": [全パス], "added": [新たに付けたパス]
          remove  "tag": <tag>, "paths": [...], "removed": [実際に外れたパス], "unknown": [存在せず記録も無いパス]
          clear   "paths": [...], "cleared": [タグが付いていたパス], "unknown": [...]
          show    "items": [{"path": "...", "exists": bool, "state": "<状態>", "tags": [<tag>]}]
          find    "tag": <tag>, "under": "<フォルダ>" | null, "items": [{"path": "...", "exists": bool, "state": "<状態>"}]
          prune   "tag": <tag>, "pruned": <外した件数>
          <状態>  ok / missing（場所には届くのに無い）/ offline（外したドライブ・NAS。タグを外さない）
                  exists=false だけを根拠にタグを外さない。整理は prune を使う。
          create / rename / color   "tag": <tag>
          delete  "deleted": <tag>, "removedAssignments": <件数>
          パスはすべて正規化したフルパス。

        起動中の FileDock は約 1 秒で変更を反映する。

        """;
}
