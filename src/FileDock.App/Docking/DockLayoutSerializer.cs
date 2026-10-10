using System.Text.Json;
using System.Text.Json.Serialization;
using FileDock.App.ViewModels;

namespace FileDock.App.Docking;

/// <summary>workspace.json の中身（DESIGN 4.1 / 5）。</summary>
public sealed class WorkspaceData
{
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>アクティブなタブの Id（そのグループがアクティブなグループ）。</summary>
    public string? ActiveItemId { get; set; }

    public DockNodeData? Main { get; set; }

    public List<FloatingWindowData> Floating { get; set; } = [];

    /// <summary>メインウィンドウの位置・大きさ（元に戻したときの値）と最大化。旧版のファイルには無い（null）。</summary>
    public MainWindowData? MainWindow { get; set; }

    /// <summary>各タブの状態（種類・パス or タグ ID・並べ替え）。木の中では Id で参照する。</summary>
    public List<DockItemData> Items { get; set; } = [];
}

/// <summary>木のノード。Split があれば分割（Children・Ratios）、無ければグループ（Tabs・Active）。</summary>
public sealed class DockNodeData
{
    public DockOrientation? Split { get; set; }
    public List<DockNodeData>? Children { get; set; }
    public List<double>? Ratios { get; set; }
    public List<string>? Tabs { get; set; }
    public string? Active { get; set; }
}

public sealed class MainWindowData
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class FloatingWindowData
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public DockNodeData? Root { get; set; }
}

public sealed class DockItemData
{
    public const string FolderKind = "folder";
    public const string TagKind = "tag";
    public const string PanelKind = "panel";

    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = FolderKind;
    public string? Path { get; set; }
    public long? TagId { get; set; }
    public SortColumn SortColumn { get; set; } = SortColumn.Name;
    public bool SortDescending { get; set; }

    /// <summary>タグのタブの表示モード（DESIGN 4.3.1）。無ければ詳細。フォルダのタブはフォルダごとの記憶（folderviews.json）を使う。</summary>
    public FileDock.Core.Settings.ViewMode? ViewMode { get; set; }

    /// <summary>タブのロック（DESIGN 4.1）。無ければロックしない。ロック中だけ true を書く。</summary>
    public bool? Locked { get; set; }
}

/// <summary>DockLayout ⇔ DockNodeData / JSON の変換（UI に依存しない）。</summary>
public static class DockLayoutSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static DockNodeData ToData(DockNode node)
    {
        if (node is DockSplit split)
        {
            return new DockNodeData
            {
                Split = split.Orientation,
                Children = split.Children.Select(ToData).ToList(),
                Ratios = split.Ratios.Select(r => Math.Round(r, 5)).ToList(),
            };
        }
        var group = (DockGroup)node;
        return new DockNodeData
        {
            Tabs = group.Items.Select(i => i.Id).ToList(),
            Active = group.ActiveItem?.Id,
        };
    }

    /// <summary>
    /// 木を組み立てる。resolve が null を返したタブ（消えたタグなど）と、2 回目以降に出てきた Id は捨てる。
    /// 空になったグループ・分割は畳む。何も残らなければ null。
    /// </summary>
    public static DockNode? FromData(DockNodeData? data, Func<string, DockItem?> resolve)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var built = Build(data, resolve, used, 0);
        return built is null ? null : DockOperations.Prune(built);
    }

    private static DockNode? Build(DockNodeData? data, Func<string, DockItem?> resolve, HashSet<string> used, int depth)
    {
        if (data is null || depth > 32) return null;
        if (data.Split is { } orientation)
        {
            var split = new DockSplit(orientation);
            var children = data.Children ?? [];
            var ratios = data.Ratios is { } r && r.Count == children.Count ? r : null;
            for (var i = 0; i < children.Count; i++)
            {
                if (Build(children[i], resolve, used, depth + 1) is not { } child) continue;
                split.Add(child, ratios?[i] ?? 1);
            }
            return split;
        }
        var group = new DockGroup();
        foreach (var id in data.Tabs ?? [])
        {
            if (string.IsNullOrEmpty(id) || !used.Add(id)) continue;
            if (resolve(id) is not { } item || item.Group is not null) continue;
            DockOperations.AddTab(group, item, activate: false);
        }
        var active = group.Items.FirstOrDefault(i => i.Id == data.Active);
        if (active is not null) group.ActiveItem = active;
        return group;
    }

    public static string ToJson(WorkspaceData data) => JsonSerializer.Serialize(data, JsonOptions);

    /// <summary>読めなければ null（呼び出し側は既定レイアウトにする）。</summary>
    public static WorkspaceData? FromJson(string json)
    {
        try
        {
            var data = JsonSerializer.Deserialize<WorkspaceData>(json, JsonOptions);
            return data is { Version: >= 2 } ? data : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
