namespace FileDock.Core.Tags;

/// <summary>Finder と同じ 7 色 + 色なし。</summary>
public enum TagColor { None = 0, Red, Orange, Yellow, Green, Blue, Purple, Gray }

public sealed record TagDefinition(long Id, string Name, TagColor Color, int SortOrder);

/// <summary>タグが付いたパス。Exists=false は実体が見つからず、ファイル ID でも再発見できなかったもの。</summary>
public sealed record TaggedPath(string Path, bool Exists);

public sealed class TagsChangedEventArgs(bool definitionsChanged, IReadOnlyList<string> affectedPaths) : EventArgs
{
    /// <summary>タグの追加・名前変更・色変更・削除・並べ替えが起きた。</summary>
    public bool DefinitionsChanged { get; } = definitionsChanged;

    /// <summary>付与状態が変わったパス（正規化済みフルパス）。定義だけの変更なら空。</summary>
    public IReadOnlyList<string> AffectedPaths { get; } = affectedPaths;
}
