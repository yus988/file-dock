using FileDock.Core.Settings;

namespace FileDock.App.Services;

/// <summary>右クリックメニューに出たシェルの項目（設定画面の「最近のメニューに出た項目」用）。保存はせずメモリだけ。</summary>
public sealed record ObservedMenuEntry(string Text, string Verb);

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
    public void Record(IEnumerable<(string Text, string Verb)> items)
    {
        var batch = new List<ObservedMenuEntry>();
        foreach (var (text, verb) in items)
        {
            var name = ContextMenuCurator.NormalizeText(text);
            var v = verb?.Trim() ?? string.Empty;
            if (name.Length == 0 && v.Length == 0) continue;
            var e = new ObservedMenuEntry(name, v);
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

    /// <summary>規則を作るときの Match。表示名があれば表示名、無ければ "verb:動詞"。</summary>
    public static string MatchFor(ObservedMenuEntry e) =>
        e.Text.Length > 0 ? e.Text : ContextMenuCurator.VerbPrefix + e.Verb;
}
