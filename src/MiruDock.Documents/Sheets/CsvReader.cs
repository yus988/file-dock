using System.Globalization;
using System.Text;

namespace MiruDock.Documents.Sheets;

/// <summary>区切りのテキスト（CSV・TSV）を 1 枚のシートとして読む。値は書かれているままの文字で出す（数値は右寄せ・集計の対象）。</summary>
internal static class CsvReader
{
    // 列の幅: 中身に合わせる。長い文章の列で表が横に伸び切らないように上限を置く（Excel の単位 = 半角の文字数）
    private const int MinColumnWidth = 5;
    private const int MaxTextColumnWidth = 60;
    private const int MaxNumberColumnWidth = 40;

    private static readonly Lazy<Encoding> ShiftJis = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    });

    public static Workbook Open(string path, bool tabSeparated, SheetLimits limits, CancellationToken cancellationToken)
    {
        using var stream = SheetReader.OpenShared(path);
        var encoding = DetectEncoding(stream, limits.MaxCsvBytes, cancellationToken);
        stream.Position = 0;
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true, 64 * 1024);
        var sheet = new Parser(reader, limits, cancellationToken).Read(Path.GetFileNameWithoutExtension(path), tabSeparated);
        return new Workbook([sheet.Name], (_, _) => sheet);
    }

    /// <summary>UTF-8 として正しければ UTF-8、そうでなければ Shift_JIS（BOM があれば StreamReader がそちらを使う）。</summary>
    private static Encoding DetectEncoding(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        var decoder = utf8.GetDecoder();
        var buffer = new byte[64 * 1024];
        var sink = new char[buffer.Length + 8];
        var total = 0L;
        int read;
        try
        {
            while (total < maxBytes && (read = stream.Read(buffer)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (total == 0 && read >= 2 && (buffer[0], buffer[1]) is (0xFF, 0xFE) or (0xFE, 0xFF)) return utf8;
                total += read;
                decoder.Convert(buffer, 0, read, sink, 0, sink.Length, flush: false, out _, out _, out _);
            }
            // 最後まで読んだ時だけ、末尾で切れた文字も誤りとみなす
            if (total < maxBytes) decoder.Convert([], 0, 0, sink, 0, sink.Length, flush: true, out _, out _, out _);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            return ShiftJis.Value;
        }
    }

    private sealed class Parser(TextReader reader, SheetLimits limits, CancellationToken cancellationToken)
    {
        private readonly char[] _buffer = new char[64 * 1024];
        private readonly StringBuilder _field = new();
        private readonly List<SheetCell> _cells = [];
        private readonly List<SheetRow?> _rows = [];
        private readonly List<int> _widths = [];
        private int _length;
        private int _position;
        private long _chars;
        private int _cellCount;
        private int _column;
        private bool _quoted;
        private bool _truncated;

        public Sheet Read(string name, bool tabSeparated)
        {
            Fill();
            var delimiter = tabSeparated ? '\t' : GuessDelimiter(_buffer.AsSpan(0, _length));
            var inQuotes = false;
            var any = false; // 行に何か読んだか（最後の改行の後の空行を足さないため）
            while (true)
            {
                if (_position >= _length && !Fill()) break;
                var c = _buffer[_position++];
                if (inQuotes)
                {
                    if (c != '"')
                    {
                        AppendRun(c, '"');
                    }
                    else if (Peek() == '"')
                    {
                        Append('"');
                        _position++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                    continue;
                }
                if (c == delimiter)
                {
                    EndField();
                    any = true;
                }
                else if (c is '\r' or '\n')
                {
                    if (c == '\r' && Peek() == '\n') _position++;
                    EndField();
                    any = false;
                    if (!EndRow()) break;
                }
                else if (c == '"' && _field.Length == 0 && !_quoted)
                {
                    inQuotes = _quoted = true;
                    any = true;
                }
                else
                {
                    Append(c);
                    any = true;
                }
            }
            if (!_truncated && any)
            {
                EndField();
                EndRow();
            }

            var font = new SheetFont("Yu Gothic UI", 11);
            return new Sheet(name, [new CellStyle(font, null, CellBorders.None, NumberFormat.General)], font, [.. _rows])
            {
                RowCount = _rows.Count,
                ColumnCount = _widths.Count,
                Columns = [.. _widths.Select((w, i) => new SheetColumns(i, i, Math.Max(MinColumnWidth, w + 1.5), false, -1))],
                Truncated = _truncated,
            };
        }

        private bool Fill()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_chars >= limits.MaxCsvBytes)
            {
                _truncated = true;
                return false;
            }
            _length = reader.Read(_buffer);
            _position = 0;
            _chars += _length;
            return _length > 0;
        }

        private int Peek() => _position < _length || Fill() ? _buffer[_position] : -1;

        private void Append(char c)
        {
            if (_field.Length < limits.MaxCellText) _field.Append(c);
        }

        /// <summary>c と、stop が来るまでの続きをまとめて足す（長い引用の項目を 1 文字ずつ回さない）。</summary>
        private void AppendRun(char c, char stop)
        {
            Append(c);
            var rest = _buffer.AsSpan(_position, _length - _position);
            var end = rest.IndexOf(stop);
            if (end >= 0) rest = rest[..end];
            _position += rest.Length;
            _field.Append(rest[..Math.Min(rest.Length, Math.Max(0, limits.MaxCellText - _field.Length))]);
        }

        private void EndField()
        {
            var column = _column++;
            _quoted = false;
            if (_field.Length == 0) return;
            if (column >= CellAddress.MaxColumns)
            {
                _truncated = true;
                _field.Clear();
                return;
            }
            var text = _field.Replace("\r\n", "\n").ToString();
            _field.Clear();
            _cellCount++;
            var isNumber = TryNumber(text, out var number);
            _cells.Add(isNumber ? new SheetCell(column, 0, CellKind.Number, number, text) : new SheetCell(column, 0, CellKind.Text, content: text));
            while (_widths.Count <= column) _widths.Add(0);
            var max = isNumber ? MaxNumberColumnWidth : MaxTextColumnWidth;
            if (_widths[column] < max) _widths[column] = Math.Max(_widths[column], Math.Min(max, WidthOf(text, max)));
        }

        /// <summary>行を足す。上限に達していれば false（残りは読まない）。</summary>
        private bool EndRow()
        {
            _rows.Add(_cells.Count == 0 ? null : new SheetRow(null, false, -1, [.. _cells]));
            _cells.Clear();
            _column = 0;
            if (_rows.Count < limits.MaxRows && _cellCount < limits.MaxCells) return true;
            if (Peek() >= 0) _truncated = true;
            return false;
        }

        /// <summary>1 行目の引用の外で多いもの。区切りが無ければカンマ。</summary>
        private static char GuessDelimiter(ReadOnlySpan<char> text)
        {
            int commas = 0, tabs = 0, semicolons = 0;
            var quoted = false;
            foreach (var c in text)
            {
                if (c == '"') quoted = !quoted;
                if (quoted) continue;
                if (c is '\r' or '\n') break;
                if (c == ',') commas++;
                else if (c == '\t') tabs++;
                else if (c == ';') semicolons++;
            }
            // カンマが 1 つでもあれば、名前どおりカンマ区切りとみなす
            return commas > 0 ? ',' : tabs > 0 ? '\t' : semicolons > 0 ? ';' : ',';
        }

        /// <summary>数値として扱う文字か（「1,234.5」「-3」「1.5E-3」）。先頭が 0 の並び（電話番号・郵便番号・コード）は文字列。</summary>
        internal static bool TryNumber(string text, out double value)
        {
            value = 0;
            if (text.Length is 0 or > 40) return false;
            var first = text[0] is '-' or '+' ? 1 : 0;
            if (first >= text.Length || !(char.IsAsciiDigit(text[first]) || text[first] == '.')) return false;
            if (text[first] == '0' && first + 1 < text.Length && char.IsAsciiDigit(text[first + 1])) return false;
            if (text.Contains(',') && !IsGrouped(text.AsSpan(first))) return false;
            return double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
                && double.IsFinite(value);
        }

        /// <summary>3 桁ごとのカンマだけか（「1,2」を 12 と読まない）。</summary>
        private static bool IsGrouped(ReadOnlySpan<char> text)
        {
            var point = text.IndexOf('.');
            var integer = point < 0 ? text : text[..point];
            for (var i = integer.Length - 4; i >= 0; i -= 4)
            {
                if (integer[i] != ',') return false;
            }
            return integer.Count(',') == (integer.Length - 1) / 4 && integer[0] != ',';
        }

        /// <summary>いちばん長い行の表示幅（半角 = 1、全角 = 2）。max で打ち切る。</summary>
        private static int WidthOf(string text, int max)
        {
            int best = 0, width = 0;
            foreach (var c in text)
            {
                if (c == '\n')
                {
                    best = Math.Max(best, width);
                    width = 0;
                    continue;
                }
                width += c < 0x1100 || c is >= '\uFF61' and <= '\uFFDC' ? 1 : 2;
                if (width >= max) return max;
            }
            return Math.Max(best, width);
        }
    }
}
