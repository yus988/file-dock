using System.Text.RegularExpressions;
using FileDock.Core.Settings;

namespace FileDock.App.Services;

/// <summary>右クリックメニューに出たシェルの項目（設定画面の「最近のメニューに出た項目」用）。保存はせずメモリだけ。</summary>
/// <param name="IsDefault">既定の項目（太字）として出た。規則に関係なく上に表示される。</param>
public sealed record ObservedMenuEntry(string Text, string Verb, bool IsDefault = false);

/// <summary>直近に出た項目を、表示名と動詞で重複を除いて新しい順に保つ（最大 Capacity 件）。</summary>
public sealed class ContextMenuObservations
{
    public const int DefaultCapacity = 200;

    private readonly object _gate = new();
    private readonly List<ObservedMenuEntry> _entries = new();

    public ContextMenuObservations(int capacity = DefaultCapacity) => Capacity = Math.Max(1, capacity);

    /// <summary>アプリ全体で 1 つ。</summary>
    public static ContextMenuObservations Shared { get; } = new();

    public int Capacity { get; }

    /// <summary>1 回のメニューの項目（シェルの順）。表示名は NormalizeText 済みで持つ。表示名も動詞も無い項目は捨てる。</summary>
    public void Record(IEnumerable<(string Text, string Verb)> items) =>
        Record(items.Select(x => (x.Text, x.Verb, false)));

    /// <summary>既定の項目（太字）かどうか付きで記録する。</summary>
    public void Record(IEnumerable<(string Text, string Verb, bool IsDefault)> items)
    {
        var batch = new List<ObservedMenuEntry>();
        foreach (var (text, verb, isDefault) in items)
        {
            var name = ContextMenuCurator.NormalizeText(text);
            var v = verb?.Trim() ?? string.Empty;
            if (name.Length == 0 && v.Length == 0) continue;
            var e = new ObservedMenuEntry(name, v, isDefault);
            if (!batch.Any(b => SameEntry(b, e))) batch.Add(e);
        }
        if (batch.Count == 0) return;
        lock (_gate)
        {
            _entries.RemoveAll(x => batch.Any(b => SameEntry(b, x)));
            _entries.InsertRange(0, batch);
            if (_entries.Count > Capacity) _entries.RemoveRange(Capacity, _entries.Count - Capacity);
        }
    }

    /// <summary>新しい順。</summary>
    public IReadOnlyList<ObservedMenuEntry> Snapshot()
    {
        lock (_gate) return _entries.ToList();
    }

    private static bool SameEntry(ObservedMenuEntry a, ObservedMenuEntry b) =>
        string.Equals(a.Text, b.Text, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Verb, b.Verb, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 規則を作るときの Match。選んだ 1 項目だけに当たるように、動詞があれば "verb:動詞"、
    /// 無ければ表示名の完全一致（"re:^…$"）。部分一致の表示名だと「開く」が「Code で開く」なども拾ってしまう。
    /// </summary>
    public static string MatchFor(ObservedMenuEntry e) =>
        e.Verb.Length > 0
            ? ContextMenuCurator.VerbPrefix + e.Verb
            : ContextMenuCurator.RegexPrefix + "^" + Regex.Escape(e.Text) + "$";
}
