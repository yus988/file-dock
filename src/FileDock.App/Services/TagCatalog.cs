using System.Windows.Media;
using System.Windows.Threading;
using FileDock.Core.Tags;

namespace FileDock.App.Services;

/// <summary>表示用のタグ定義（ブラシ付き）。</summary>
public sealed record TagInfo(long Id, string Name, TagColor Color, int SortOrder, Brush Brush, Color MediaColor);

/// <summary>DESIGN 4.7 の色。</summary>
public static class TagPalette
{
    public static Color ToColor(TagColor color) => color switch
    {
        TagColor.Red => Color.FromRgb(0xFF, 0x5F, 0x57),
        TagColor.Orange => Color.FromRgb(0xFF, 0x9F, 0x0A),
        TagColor.Yellow => Color.FromRgb(0xFF, 0xD6, 0x0A),
        TagColor.Green => Color.FromRgb(0x32, 0xD7, 0x4B),
        TagColor.Blue => Color.FromRgb(0x0A, 0x84, 0xFF),
        TagColor.Purple => Color.FromRgb(0xBF, 0x5A, 0xF2),
        TagColor.Gray => Color.FromRgb(0x8E, 0x8E, 0x93),
        _ => Color.FromRgb(0xB0, 0xB0, 0xB0),
    };

    public static string ToJapanese(TagColor color) => color switch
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

    private static readonly Dictionary<TagColor, Brush> Brushes = new();

    public static Brush ToBrush(TagColor color)
    {
        lock (Brushes)
        {
            if (!Brushes.TryGetValue(color, out var b))
            {
                b = new SolidColorBrush(ToColor(color));
                b.Freeze();
                Brushes[color] = b;
            }
            return b;
        }
    }
}

public sealed class TagCatalogChangedEventArgs(bool definitionsChanged, IReadOnlyList<string> affectedPaths) : EventArgs
{
    public bool DefinitionsChanged { get; } = definitionsChanged;

    /// <summary>付与が変わったパス（正規化済みフルパス）。</summary>
    public IReadOnlyList<string> AffectedPaths { get; } = affectedPaths;

    /// <summary>
    /// 他のプロセスが DB を書き換えた。購読側はタグの付与もすべて読み直す（AffectedPaths は空）。
    /// DefinitionsChanged は、読み直した定義が前と違うときだけ true（付与だけの変更で全タブの表示を作り直さない）。
    /// </summary>
    public bool ReloadAll { get; }

    public TagCatalogChangedEventArgs(bool definitionsChanged, IReadOnlyList<string> affectedPaths, bool reloadAll)
        : this(definitionsChanged, reloadAll ? [] : affectedPaths)
    {
        ReloadAll = reloadAll;
    }
}

/// <summary>
/// ITagStore の定義を UI スレッドでキャッシュし、TagsChanged を UI スレッドへ戻して再通知する。
/// 一覧・タグパネル・メニューはこれを使う（定義の読み直しを各所でしない）。
/// </summary>
public sealed class TagCatalog : IDisposable
{
    private readonly ITagStore _store;
    private readonly Dispatcher _dispatcher;
    private Dictionary<long, TagInfo> _byId = new();

    public TagCatalog(ITagStore store, Dispatcher dispatcher)
    {
        _store = store;
        _dispatcher = dispatcher;
        Reload();
        _store.TagsChanged += OnStoreTagsChanged;
    }

    public ITagStore Store => _store;

    /// <summary>並び順（SortOrder）の定義。Ctrl+1〜7 はこの先頭 7 件。</summary>
    public IReadOnlyList<TagInfo> Tags { get; private set; } = [];

    /// <summary>UI スレッドで発火する。</summary>
    public event EventHandler<TagCatalogChangedEventArgs>? Changed;

    public TagInfo? Find(long id) => _byId.GetValueOrDefault(id);

    private void Reload()
    {
        var list = _store.GetTags()
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new TagInfo(t.Id, t.Name, t.Color, t.SortOrder, TagPalette.ToBrush(t.Color), TagPalette.ToColor(t.Color)))
            .ToList();
        Tags = list;
        _byId = list.ToDictionary(t => t.Id);
    }

    private void OnStoreTagsChanged(object? sender, TagsChangedEventArgs e)
    {
        var defs = e.DefinitionsChanged;
        var paths = e.AffectedPaths;
        var reloadAll = e.ReloadAll;
        // ReloadAll は監視タイマーのスレッドから届く。ここで例外を出すとプロセスが落ちるので握って記録する
        try
        {
            _dispatcher.InvokeAsync(() => Raise(defs, paths, reloadAll));
        }
        catch (Exception ex)
        {
            AppLog.Error("タグ変更の通知に失敗", ex);
        }
    }

    private void Raise(bool defs, IReadOnlyList<string> paths, bool reloadAll)
    {
        if (defs)
        {
            var old = Tags;
            try
            {
                Reload();
                // 他プロセスの書き込みは定義を変えていないことが多い（付与だけ）。同じなら定義の変更として知らせない
                if (reloadAll) defs = !old.SequenceEqual(Tags);
            }
            catch (Exception ex)
            {
                AppLog.Error("タグ定義の再読み込みに失敗", ex);
            }
        }
        Changed?.Invoke(this, new TagCatalogChangedEventArgs(defs, paths, reloadAll));
    }

    public void Dispose() => _store.TagsChanged -= OnStoreTagsChanged;
}
