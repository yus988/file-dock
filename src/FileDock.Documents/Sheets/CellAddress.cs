namespace FileDock.Documents.Sheets;

/// <summary>セルの番地（A1 形式）と行・列の番号（0 始まり）の変換。</summary>
public static class CellAddress
{
    public const int MaxRows = 1_048_576;
    public const int MaxColumns = 16_384;

    /// <summary>列の名前（0 → A、26 → AA）。</summary>
    public static string ColumnName(int column)
    {
        Span<char> buffer = stackalloc char[8];
        var i = buffer.Length;
        for (var n = column + 1; n > 0; n = (n - 1) / 26) buffer[--i] = (char)('A' + (n - 1) % 26);
        return new string(buffer[i..]);
    }

    public static string Of(int row, int column) => ColumnName(column) + (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>「B12」「$B$12」を読む。範囲の外（XFD1048576 を超える）は false。</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out int row, out int column)
    {
        row = column = 0;
        var i = 0;
        if (i < text.Length && text[i] == '$') i++;
        var letters = 0;
        for (; i < text.Length && char.IsAsciiLetter(text[i]) && letters < 4; i++, letters++) column = column * 26 + (text[i] & 0x1F);
        if (letters is 0 or > 3) return false;
        if (i < text.Length && text[i] == '$') i++;
        var digits = 0;
        for (; i < text.Length && char.IsAsciiDigit(text[i]) && digits < 8; i++, digits++) row = row * 10 + (text[i] - '0');
        if (digits == 0 || i != text.Length) return false;
        row--;
        column--;
        return row is >= 0 and < MaxRows && column < MaxColumns;
    }

    /// <summary>「A1:C3」か「A1」を読む。</summary>
    public static bool TryParseRange(ReadOnlySpan<char> text, out CellRange range)
    {
        range = default;
        var colon = text.IndexOf(':');
        if (!TryParse(colon < 0 ? text : text[..colon], out var r1, out var c1)) return false;
        int r2 = r1, c2 = c1;
        if (colon >= 0 && !TryParse(text[(colon + 1)..], out r2, out c2)) return false;
        range = CellRange.Between(r1, c1, r2, c2);
        return true;
    }
}

/// <summary>セルの範囲（0 始まり、両端を含む）。</summary>
public readonly record struct CellRange(int Top, int Left, int Bottom, int Right)
{
    public static CellRange Between(int row1, int column1, int row2, int column2) =>
        new(Math.Min(row1, row2), Math.Min(column1, column2), Math.Max(row1, row2), Math.Max(column1, column2));

    public bool IsSingle => Top == Bottom && Left == Right;

    public bool Contains(int row, int column) => row >= Top && row <= Bottom && column >= Left && column <= Right;

    public bool Intersects(in CellRange other) => Top <= other.Bottom && Bottom >= other.Top && Left <= other.Right && Right >= other.Left;

    public CellRange Union(in CellRange other) =>
        new(Math.Min(Top, other.Top), Math.Min(Left, other.Left), Math.Max(Bottom, other.Bottom), Math.Max(Right, other.Right));
}
