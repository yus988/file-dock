using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AvalonDock;
using AvalonDock.Layout;
using AvalonDock.Serializer.Xml;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Workspace;

/// <summary>
/// layout.xml（AvalonDock のレイアウト）と session.json（タブごとの状態）の保存・復元（DESIGN 5）。
/// 復元のどこで失敗しても例外は外に出さず、既定レイアウトへ戻せるよう false を返す。
/// </summary>
internal static class SessionStore
{
    public const string LayoutFileName = "layout.xml";
    public const string SessionFileName = "session.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public sealed class SessionData
    {
        public int Version { get; set; } = 1;
        public string? ActiveTabId { get; set; }
        public List<SessionTab> Tabs { get; set; } = [];
    }

    public sealed class SessionTab
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = TabState.FolderKind;
        public string? Path { get; set; }
        public long? TagId { get; set; }
        public SortColumn SortColumn { get; set; } = SortColumn.Name;
        public bool SortDescending { get; set; }

        public TabState ToState() => new(Kind, Path, TagId, SortColumn, SortDescending);
    }

    // ---- 保存 ----

    public static void Save(string dataDirectory, DockingManager dock, TabManager tabs)
    {
        Directory.CreateDirectory(dataDirectory);
        var session = new SessionData { ActiveTabId = tabs.ActiveFolderView?.TabId };
        foreach (var view in tabs.AllFolderViews)
        {
            if (TabManager.CaptureState(view) is not { } s) continue;
            session.Tabs.Add(new SessionTab
            {
                Id = view.TabId,
                Kind = s.Kind,
                Path = s.Path,
                TagId = s.TagId,
                SortColumn = s.SortColumn,
                SortDescending = s.SortDescending,
            });
        }
        WriteAtomic(Path.Combine(dataDirectory, SessionFileName), stream => JsonSerializer.Serialize(stream, session, JsonOptions));

        try
        {
            var serializer = new XmlLayoutSerializer(dock);
            WriteAtomic(Path.Combine(dataDirectory, LayoutFileName), serializer.Serialize);
        }
        catch (Exception ex)
        {
            // レイアウトだけ保存できなくても、タブは session.json から既定レイアウトで復元できる
            AppLog.Error("レイアウトの保存に失敗", ex);
        }
    }

    private static void WriteAtomic(string path, Action<Stream> write)
    {
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp)) write(stream);
        File.Move(tmp, path, overwrite: true);
    }

    // ---- 復元 ----

    public static SessionData? LoadSession(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, SessionFileName);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var data = JsonSerializer.Deserialize<SessionData>(stream, JsonOptions);
            return data is { Tabs.Count: > 0 } ? data : null;
        }
        catch (Exception ex)
        {
            AppLog.Error("session.json を読めません", ex);
            return null;
        }
    }

    /// <summary>
    /// layout.xml をパネルとタブの中身つきで読み込む。成功したら DockingManager.Layout は置き換わり、
    /// タブは TabManager に登録済み（中身の読み込みは NavigateRestoredTabs で行う）。
    /// </summary>
    public static bool TryRestoreLayout(string dataDirectory, DockingManager dock, TabManager tabs, SessionData session,
        Func<string, object?> panelContent)
    {
        var path = Path.Combine(dataDirectory, LayoutFileName);
        if (!File.Exists(path)) return false;
        var ids = session.Tabs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var created = new List<FolderView>();
        try
        {
            var serializer = new XmlLayoutSerializer(dock);
            serializer.LayoutSerializationCallback += (_, e) =>
            {
                var id = (e.Model as LayoutContent)?.ContentId;
                if (e.Model is LayoutAnchorable)
                {
                    var content = id is null ? null : panelContent(id);
                    if (content is null) e.Cancel = true;
                    else e.Content = content;
                }
                else if (id is not null && ids.Contains(id))
                {
                    var view = tabs.CreateDetachedView(id);
                    created.Add(view);
                    e.Content = view;
                }
                else
                {
                    e.Cancel = true;
                }
            };
            using (var stream = File.OpenRead(path)) serializer.Deserialize(stream);
            tabs.AdoptFromLayout(created);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("layout.xml を復元できません（既定レイアウトに戻します）", ex);
            foreach (var v in created.Where(v => !tabs.AllFolderViews.Contains(v))) v.Dispose();
            return false;
        }
    }

    /// <summary>登録済みのタブに保存した場所を読み込ませる。タグが消えたタブは閉じる。</summary>
    public static void NavigateRestoredTabs(TabManager tabs, SessionData session, AppServices services)
    {
        var byId = session.Tabs.ToDictionary(t => t.Id, StringComparer.Ordinal);
        foreach (var view in tabs.AllFolderViews.ToList())
        {
            if (!byId.TryGetValue(view.TabId, out var tab))
            {
                tabs.CloseTab(view);
                continue;
            }
            view.ViewModel.SetSort(tab.SortColumn, tab.SortDescending);
            if (tab.Kind == TabState.TagKind)
            {
                if (tab.TagId is { } id && services.TagStore.FindTag(id) is not null) _ = view.ViewModel.ShowSource(tabs.CreateTagSource(id));
                else tabs.CloseTab(view);
            }
            else if (!string.IsNullOrEmpty(tab.Path))
            {
                _ = view.ViewModel.NavigateTo(NearestExistingFolder(tab.Path));
            }
            else
            {
                tabs.CloseTab(view);
            }
        }
    }

    /// <summary>
    /// 存在する最も近い祖先（自身を含む）。どれも無ければユーザーフォルダ。
    /// ネットワークのパスは確認で長く止まりうるのでそのまま返す（開けなければ一覧の場所に表示される）。
    /// </summary>
    public static string NearestExistingFolder(string path)
    {
        try
        {
            if (Core.Paths.PathUtil.IsNetworkPath(path)) return path;
            var p = Core.Paths.PathUtil.NormalizeFullPath(path);
            while (!string.IsNullOrEmpty(p))
            {
                if (Directory.Exists(p)) return p;
                p = Path.GetDirectoryName(p);
            }
        }
        catch (Exception)
        {
            // 解釈できないパスはユーザーフォルダで代用
        }
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
}
