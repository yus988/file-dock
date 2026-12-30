namespace MiruDock.Documents.Sheets;

/// <summary>
/// 開いたブック。シートの中身は ReadSheet で頼まれた時に読む（大きなブックでも最初の表示を速くするため）。
/// ファイルは開いたままにしない。どのスレッドから呼んでもよい（読み取りは 1 つずつ）。
/// </summary>
public sealed class Workbook
{
    // 行き来するシートを読み直さないための持ち置き。セルの数の合計がこれを超えたら古いものから捨てる
    private const int MaxCachedCells = 3_000_000;

    private readonly Func<int, CancellationToken, Sheet> _read;
    private readonly List<(int Index, Sheet Sheet, int Cells)> _cache = [];
    private readonly object _lock = new();

    internal Workbook(IReadOnlyList<string> sheetNames, Func<int, CancellationToken, Sheet> read)
    {
        SheetNames = sheetNames;
        _read = read;
    }

    /// <summary>シートの名前（ブックの順。非表示のシートは含まない）。</summary>
    public IReadOnlyList<string> SheetNames { get; }

    /// <summary>index 番目（SheetNames の添字）のシートを読む。読めなければ DocumentReadException。</summary>
    public Sheet ReadSheet(int index, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, SheetNames.Count);
        lock (_lock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var at = _cache.FindIndex(c => c.Index == index);
            if (at >= 0)
            {
                var hit = _cache[at];
                _cache.RemoveAt(at);
                _cache.Add(hit);
                return hit.Sheet;
            }
            var sheet = _read(index, cancellationToken);
            var cells = 0;
            foreach (var row in sheet.Rows) cells += row?.CellArray.Length ?? 0;
            _cache.Add((index, sheet, cells));
            while (_cache.Count > 1 && _cache.Sum(c => (long)c.Cells) > MaxCachedCells) _cache.RemoveAt(0);
            return sheet;
        }
    }
}
