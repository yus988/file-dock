using FileDock.Core.Settings;

namespace FileDock.App.ViewModels;

/// <summary>
/// 詳細表示の列の並び・表示・幅（AppSettings.ListColumns、DESIGN 4.3「列の追加・切替」）の純粋なロジック。
/// 正規化の約束:
/// - 未知のキー・重複（2 つ目以降）・空のキーは捨てる。キーは小文字にそろえる。
/// - 欠けたキーは末尾に非表示・既定幅で足す（名前だけは欠けていたら先頭に足す）。
/// - 名前は常に表示（Visible を true にする）。位置は動かしてよい（見出しのドラッグで先頭以外にも置ける）。
/// - 幅が 0 以下・非数なら既定幅、極端な値は MinWidth〜MaxWidth に収める。
/// - 場所（location）はタグのタブでだけ出す。フォルダのタブでは表示でも出さない（位置と幅は保つ）。
/// </summary>
public static class ListColumnLayout
{
    public const string Name = "name";
    public const string Modified = "modified";
    public const string Created = "created";
    public const string Type = "type";
    public const string Size = "size";
    public const string Tags = "tags";
    public const string Extension = "extension";
    public const string Location = "location";

    public const double MinWidth = 24;
    public const double MaxWidth = 4000;

    /// <summary>列の定義（列の一覧メニューの並び順）。</summary>
    public static IReadOnlyList<ListColumnDefinition> Definitions { get; } =
    [
        new(Name, "名前", SortColumn.Name, 340),
        new(Modified, "更新日時", SortColumn.Date, 128),
        new(Created, "作成日時", SortColumn.Created, 128),
        new(Type, "種類", SortColumn.Type, 160),
        new(Size, "サイズ", SortColumn.Size, 90),
        new(Tags, "タグ", SortColumn.Tags, 140),
        new(Extension, "拡張子", SortColumn.Extension, 80),
        new(Location, "場所", SortColumn.Location, 260),
    ];

    /// <summary>既定（ListColumns が null）: 名前 / （タグのタブでは 場所）/ 更新日時 / 種類 / サイズ / タグ。作成日時・拡張子は非表示。</summary>
    public static IReadOnlyList<ListColumnSetting> Default { get; } =
    [
        new(Name, true, 340),
        new(Location, true, 260),
        new(Modified, true, 128),
        new(Type, true, 160),
        new(Size, true, 90),
        new(Tags, true, 140),
        new(Created, false, 128),
        new(Extension, false, 80),
    ];

    public static ListColumnDefinition? Find(string? key)
        => key is null ? null : Definitions.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    public static ListColumnDefinition? FindBySort(SortColumn column) => Definitions.FirstOrDefault(d => d.Sort == column);

    /// <summary>保存値を正規化する（クラスの説明の約束どおり）。null なら既定。</summary>
    public static List<ListColumnSetting> Normalize(IEnumerable<ListColumnSetting?>? saved)
    {
        if (saved is null) return [.. Default];
        var result = new List<ListColumnSetting>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in saved)
        {
            if (s is null || Find(s.Key) is not { } def || !seen.Add(def.Key)) continue;
            var visible = def.Key == Name || s.Visible;
            result.Add(new ListColumnSetting(def.Key, visible, NormalizeWidth(s.Width, def.DefaultWidth)));
        }
        foreach (var def in Definitions)
        {
            if (seen.Contains(def.Key)) continue;
            var setting = new ListColumnSetting(def.Key, def.Key == Name, def.DefaultWidth);
            if (def.Key == Name) result.Insert(0, setting);
            else result.Add(setting);
        }
        return result;
    }

    private static double NormalizeWidth(double width, double fallback)
        => double.IsNaN(width) || double.IsInfinity(width) || width <= 0 ? fallback : Math.Clamp(width, MinWidth, MaxWidth);

    /// <summary>実際に一覧に出す列（並び順）。場所はタグのタブでだけ。</summary>
    public static List<ListColumnSetting> Shown(IReadOnlyList<ListColumnSetting> layout, bool showLocation)
        => layout.Where(c => c.Visible && (showLocation || c.Key != Location)).ToList();

    /// <summary>その並べ替えの列が一覧に出ていない（非表示にした）か。名前は常に出ている。</summary>
    public static bool IsSortHidden(IReadOnlyList<ListColumnSetting> layout, SortColumn column)
    {
        if (FindBySort(column) is not { } def || def.Key == Name) return false;
        return layout.FirstOrDefault(c => c.Key == def.Key) is { Visible: false };
    }

    /// <summary>表示を切り替える（名前は切り替えない）。</summary>
    public static List<ListColumnSetting> Toggle(IReadOnlyList<ListColumnSetting> layout, string key)
        => layout.Select(c => c.Key == key && key != Name ? c with { Visible = !c.Visible } : c).ToList();

    /// <summary>幅を変える。</summary>
    public static List<ListColumnSetting> WithWidths(IReadOnlyList<ListColumnSetting> layout, IReadOnlyDictionary<string, double> widths)
        => layout.Select(c => widths.TryGetValue(c.Key, out var w) ? c with { Width = NormalizeWidth(w, c.Width) } : c).ToList();

    /// <summary>
    /// 見出しのドラッグで並べ替えた後の、一覧に出ている列の新しい順（shownOrder）を全体に反映する。
    /// 出ている列が占めていた位置に新しい順で入れ直し、出ていない列（非表示・フォルダのタブの場所）は位置を保つ。
    /// </summary>
    public static List<ListColumnSetting> ApplyShownOrder(IReadOnlyList<ListColumnSetting> layout, IReadOnlyList<string> shownOrder)
    {
        var shownSet = new HashSet<string>(shownOrder, StringComparer.Ordinal);
        // 一覧と設定が食い違っている（別のタブで変わった直後など）なら何もしない
        if (shownSet.Count != shownOrder.Count || layout.Count(c => c.Visible && shownSet.Contains(c.Key)) != shownSet.Count) return [.. layout];
        var byKey = layout.ToDictionary(c => c.Key);
        var result = new List<ListColumnSetting>(layout.Count);
        var next = 0;
        foreach (var c in layout)
            result.Add(shownSet.Contains(c.Key) ? byKey[shownOrder[next++]] : c);
        return result;
    }

    /// <summary>設定どうしが同じか（record の List は参照比較なので要素で比べる）。</summary>
    public static bool SameAs(IReadOnlyList<ListColumnSetting> a, IReadOnlyList<ListColumnSetting> b) => a.SequenceEqual(b);
}

/// <summary>列の定義。Label は見出しとメニューの表示名。</summary>
public sealed record ListColumnDefinition(string Key, string Label, SortColumn Sort, double DefaultWidth);
