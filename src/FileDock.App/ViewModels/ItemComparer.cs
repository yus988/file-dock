using FileDock.Core.Text;

namespace FileDock.App.ViewModels;

public enum SortColumn { Name, Date, Type, Size, Tags, Location, Created, Extension }

/// <summary>フォルダを常に先頭にし、その中で列ごとに並べる。同値は名前 → パスで決める（全順序にして二分探索を使えるようにする）。</summary>
public sealed class ItemComparer(SortColumn column, bool descending) : IComparer<FileItemViewModel>
{
    private static readonly NaturalStringComparer Natural = NaturalStringComparer.Instance;

    public SortColumn Column { get; } = column;
    public bool Descending { get; } = descending;

    public int Compare(FileItemViewModel? x, FileItemViewModel? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        if (x.IsDirectory != y.IsDirectory) return x.IsDirectory ? -1 : 1;

        var c = Column switch
        {
            SortColumn.Date => x.LastWriteTime.CompareTo(y.LastWriteTime),
            SortColumn.Type => string.Compare(x.TypeName, y.TypeName, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => x.Size.CompareTo(y.Size),
            SortColumn.Tags => CompareTags(x, y),
            SortColumn.Location => Natural.Compare(x.Location, y.Location),
            SortColumn.Created => x.Entry.CreationTime.CompareTo(y.Entry.CreationTime),
            SortColumn.Extension => string.Compare(x.Entry.Extension, y.Entry.Extension, StringComparison.OrdinalIgnoreCase),
            _ => 0,
        };
        if (c == 0) c = Natural.Compare(x.Name, y.Name);
        if (c == 0) c = string.CompareOrdinal(x.FullPath, y.FullPath);
        return Descending ? -c : c;
    }

    private static int CompareTags(FileItemViewModel x, FileItemViewModel y)
    {
        // タグ付きを先に、その中はタグ名の並びで
        var xt = x.TagText;
        var yt = y.TagText;
        if (xt.Length == 0 && yt.Length == 0) return 0;
        if (xt.Length == 0) return 1;
        if (yt.Length == 0) return -1;
        return string.Compare(xt, yt, StringComparison.CurrentCultureIgnoreCase);
    }
}
