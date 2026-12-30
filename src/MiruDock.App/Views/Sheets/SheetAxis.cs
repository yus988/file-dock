namespace MiruDock.App.Views.Sheets;

/// <summary>
/// 行（または列）の並び: 番号と位置の変換（単位は拡大率 1 の DIP）。
/// 指定のある所までは積み上げた位置を持ち、その先は既定の大きさが続くとみなす。
/// </summary>
internal sealed class SheetAxis
{
    private readonly double[] _offsets;
    private readonly double _defaultSize;

    /// <param name="sizes">先頭からの大きさ（非表示は 0）。</param>
    /// <param name="defaultSize">その先の 1 つの大きさ。</param>
    /// <param name="count">全体の数（Excel の上限）。</param>
    public SheetAxis(IReadOnlyList<double> sizes, double defaultSize, int count)
    {
        _offsets = new double[sizes.Count + 1];
        for (var i = 0; i < sizes.Count; i++) _offsets[i + 1] = _offsets[i] + Math.Max(0, sizes[i]);
        _defaultSize = Math.Max(0, defaultSize);
        Count = Math.Max(count, sizes.Count);
    }

    public int Count { get; }

    public double DefaultSize => _defaultSize;

    /// <summary>index の手前の端の位置（index = Count なら終わり）。</summary>
    public double PositionOf(int index)
    {
        index = Math.Clamp(index, 0, Count);
        var known = _offsets.Length - 1;
        return index <= known ? _offsets[index] : _offsets[known] + (index - known) * _defaultSize;
    }

    public double SizeOf(int index) => PositionOf(index + 1) - PositionOf(index);

    public bool IsHidden(int index) => SizeOf(index) <= 0;

    /// <summary>position にある番号（非表示のものは返さない。範囲の外は端の番号）。</summary>
    public int IndexAt(double position)
    {
        var known = _offsets.Length - 1;
        if (position >= _offsets[known])
        {
            if (_defaultSize > 0 && known < Count) return (int)Math.Min(Count - 1, known + Math.Floor((position - _offsets[known]) / _defaultSize));
            return LastVisible(known - 1);
        }
        if (position < 0) position = 0;
        // _offsets[i] <= position < _offsets[i + 1] となる i
        int lo = 0, hi = known;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (_offsets[mid] <= position) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    private int LastVisible(int index)
    {
        while (index > 0 && IsHidden(index)) index--;
        return Math.Max(0, index);
    }
}
