using FileDock.Core.Models;
using FileDock.Core.Text;

namespace FileDock.App.ViewModels;

public enum SortColumn { Name, Date, Type, Size, Tags, Location, Created, Extension }

/// <summary>
/// 並べ替えのキー（行の状態のスナップショット）。UI スレッドで取り出し、比較はバックグラウンドでもできる。
/// Text は列ごとの文字列（種類名・タグ名・場所・拡張子。それ以外の列では null）。
/// </summary>
public readonly record struct SortKey(FileEntry Entry, string? Text);

/// <summary>フォルダを常に先頭にし、その中で列ごとに並べる。同値は名前 → パスで決める（全順序にして二分探索を使えるようにする）。</summary>
public sealed class ItemComparer(SortColumn column, bool descending) : IComparer<FileItemViewModel>, IComparer<SortKey>
{
    private static readonly NaturalStringComparer Natural = NaturalStringComparer.Instance;

    public SortColumn Column { get; } = column;
    public bool Descending { get; } = descending;

    /// <summary>この列で比べるためのキー（UI スレッドで呼ぶ。種類名・タグ名は行が持つ表示用の値を使う）。</summary>
    public SortKey KeyOf(FileItemViewModel item) => new(item.Entry, Column switch
    {
        SortColumn.Type => item.TypeName,
        SortColumn.Tags => item.TagText,
        SortColumn.Location => item.Location,
        SortColumn.Extension => item.Entry.Extension,
        _ => null,
    });

    public int Compare(FileItemViewModel? x, FileItemViewModel? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        return Compare(KeyOf(x), KeyOf(y));
    }

    public int Compare(SortKey x, SortKey y)
    {
        var a = x.Entry;
        var b = y.Entry;
        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;

        var c = Column switch
        {
            SortColumn.Date => a.LastWriteTime.CompareTo(b.LastWriteTime),
            SortColumn.Type => string.Compare(x.Text, y.Text, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => a.Size.CompareTo(b.Size),
            SortColumn.Tags => CompareTags(x.Text, y.Text),
            SortColumn.Location => Natural.Compare(x.Text, y.Text),
            SortColumn.Created => a.CreationTime.CompareTo(b.CreationTime),
            SortColumn.Extension => string.Compare(x.Text, y.Text, StringComparison.OrdinalIgnoreCase),
            _ => 0,
        };
        if (c == 0) c = Natural.Compare(a.Name, b.Name);
        if (c == 0) c = string.CompareOrdinal(a.FullPath, b.FullPath);
        return Descending ? -c : c;
    }

    private static int CompareTags(string? xt, string? yt)
    {
        // タグ付きを先に、その中はタグ名の並びで
        xt ??= string.Empty;
        yt ??= string.Empty;
        if (xt.Length == 0 && yt.Length == 0) return 0;
        if (xt.Length == 0) return 1;
        if (yt.Length == 0) return -1;
        return string.Compare(xt, yt, StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>キーを取り出してから並べた新しい一覧（取り出しは呼んだスレッドで、比較は sort の中で行う）。</summary>
    public List<FileItemViewModel> SortCopy(IReadOnlyList<FileItemViewModel> items) => SortKeys(ExtractKeys(items));

    /// <summary>行ごとのキー（UI スレッドで呼ぶ）。</summary>
    public (SortKey Key, FileItemViewModel Item)[] ExtractKeys(IReadOnlyList<FileItemViewModel> items)
    {
        var keys = new (SortKey Key, FileItemViewModel Item)[items.Count];
        for (var i = 0; i < keys.Length; i++) keys[i] = (KeyOf(items[i]), items[i]);
        return keys;
    }

    /// <summary>キーだけで並べる（行の状態に触れないので、バックグラウンドで呼んでよい）。渡した配列を並べ替える。</summary>
    public List<FileItemViewModel> SortKeys((SortKey Key, FileItemViewModel Item)[] keys)
    {
        Array.Sort(keys, (p, q) => Compare(p.Key, q.Key));
        var result = new List<FileItemViewModel>(keys.Length);
        foreach (var (_, item) in keys) result.Add(item);
        return result;
    }
}
