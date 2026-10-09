namespace FileDock.Core.Text;

/// <summary>エクスプローラーと同じ並び（StrCmpLogicalW）。file2 &lt; file10。</summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer Instance { get; } = new();

    public int Compare(string? x, string? y) => throw new NotImplementedException();
}
