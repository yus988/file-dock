using System.Globalization;
using System.Text;

namespace MiruDock.Documents.Sheets;

/// <summary>
/// 共有の数式（ファイルには先頭のセルの式だけがあり、残りのセルは番号で指す）。
/// セルごとの式は、相対参照を先頭のセルからの差だけずらして作る（見る時に作り、メモリには持たない）。
/// </summary>
internal sealed class SharedFormula(string text, int row, int column)
{
    public string At(int targetRow, int targetColumn) => Shift(text, targetRow - row, targetColumn - column);

    internal static string Shift(string formula, int rows, int columns)
    {
        if (rows == 0 && columns == 0) return formula;
        var sb = new StringBuilder(formula.Length + 8);
        var i = 0;
        while (i < formula.Length)
        {
            var c = formula[i];
            if (c is '"' or '\'')
            {
                // 文字列とシート名の引用は動かさない（中の引用符は 2 つ重ね。2 つの引用が続くのと同じ結果になる）
                var end = formula.IndexOf(c, i + 1);
                end = end < 0 ? formula.Length : end + 1;
                sb.Append(formula, i, end - i);
                i = end;
            }
            else if (c == '[')
            {
                // 表の列名（テーブル[列]）と別のブックの番号
                var depth = 0;
                var start = i;
                do
                {
                    if (formula[i] == '[') depth++;
                    else if (formula[i] == ']') depth--;
                    i++;
                } while (i < formula.Length && depth > 0);
                sb.Append(formula, start, i - start);
            }
            else if (IsNamePart(c) || c == '$')
            {
                var start = i;
                while (i < formula.Length && (IsNamePart(formula[i]) || formula[i] == '$')) i++;
                var word = formula.AsSpan(start, i - start);
                // 関数名（LOG10( など）とシート名（Q1!）は番地と同じ形でも参照ではない
                var isReference = i >= formula.Length || formula[i] is not ('(' or '!');
                var inRange = (i < formula.Length && formula[i] == ':') || (start > 0 && formula[start - 1] == ':');
                if (!isReference || !(AppendShifted(sb, word, rows, columns) || (inRange && AppendShiftedLine(sb, word, rows, columns)))) sb.Append(word);
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '\\';

    private static bool AppendShifted(StringBuilder sb, ReadOnlySpan<char> word, int rows, int columns)
    {
        if (!CellAddress.TryParse(word, out var row, out var column)) return false;
        var columnFixed = word[0] == '$';
        var rowFixed = word.LastIndexOf('$') > 0;
        if (!rowFixed) row = Wrap(row + rows, CellAddress.MaxRows);
        if (!columnFixed) column = Wrap(column + columns, CellAddress.MaxColumns);
        if (columnFixed) sb.Append('$');
        sb.Append(CellAddress.ColumnName(column));
        if (rowFixed) sb.Append('$');
        sb.Append(row + 1);
        return true;
    }

    /// <summary>列全体・行全体の参照（A:C、2:5）の片側。</summary>
    private static bool AppendShiftedLine(StringBuilder sb, ReadOnlySpan<char> word, int rows, int columns)
    {
        var isFixed = word[0] == '$';
        var body = isFixed ? word[1..] : word;
        if (int.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out var row) && row >= 1)
        {
            sb.Append(isFixed ? "$" : "").Append(isFixed ? row : Wrap(row - 1 + rows, CellAddress.MaxRows) + 1);
            return true;
        }
        if (!CellAddress.TryParse(string.Concat(body, "1"), out _, out var column)) return false;
        sb.Append(isFixed ? "$" : "").Append(CellAddress.ColumnName(isFixed ? column : Wrap(column + columns, CellAddress.MaxColumns)));
        return true;
    }

    private static int Wrap(int value, int count) => (value % count + count) % count;
}
