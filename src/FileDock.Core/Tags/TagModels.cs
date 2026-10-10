namespace FileDock.Core.Tags;

/// <summary>Finder と同じ 7 色 + 色なし。</summary>
public enum TagColor { None = 0, Red, Orange, Yellow, Green, Blue, Purple, Gray }

public sealed record TagDefinition(long Id, string Name, TagColor Color, int SortOrder);

/// <summary>タグが付いたパスの状態。</summary>
public enum TaggedPathState
{
    /// <summary>実体がある（移動先を再発見したものを含む）。</summary>
    Ok,

    /// <summary>場所（ドライブ・共有）には届くのに見つからない。整理（PruneMissing）の対象。</summary>
    Missing,

    /// <summary>外したドライブ・つながらない NAS など、今は確かめられない。整理で消さない。</summary>
    Offline,
}

/// <summary>
/// タグが付いたパス。Exists=false は実体が見つからず、ファイル ID でも再発見できなかったもの。
/// State で「無くなった（Missing）」と「今は確かめられない（Offline）」を区別する。
/// </summary>
public sealed record TaggedPath(string Path, bool Exists)
{
    public TaggedPathState State { get; init; } = Exists ? TaggedPathState.Ok : TaggedPathState.Missing;
}

public sealed class TagsChangedEventArgs(bool definitionsChanged, IReadOnlyList<string> affectedPaths) : EventArgs
{
    /// <summary>タグの追加・名前変更・色変更・削除・並べ替えが起きた。</summary>
    public bool DefinitionsChanged { get; } = definitionsChanged;

    /// <summary>付与状態が変わったパス（正規化済みフルパス）。定義だけの変更なら空。</summary>
    public IReadOnlyList<string> AffectedPaths { get; } = affectedPaths;

    /// <summary>
    /// 他のプロセス（filedock-tag.exe 等）が DB を書き換えた。何が変わったかは分からないので、購読側はタグ定義・付与をすべて読み直す。
    /// true のとき DefinitionsChanged も true、AffectedPaths は空。
    /// </summary>
    public bool ReloadAll { get; }

    public TagsChangedEventArgs(bool definitionsChanged, IReadOnlyList<string> affectedPaths, bool reloadAll)
        : this(definitionsChanged || reloadAll, reloadAll ? [] : affectedPaths)
    {
        ReloadAll = reloadAll;
    }
}
