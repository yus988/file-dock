using System.Globalization;
using System.Text;

namespace MiruDock.Documents.Sheets;

public sealed partial class NumberFormat
{
    private enum TokenKind : byte
    {
        Literal, Skip, Fill, Digit, Point, Comma, Percent, Exponent, Slash, General, TextAt,
        /// <summary>y m d h s（分は n）・g e a。Count は並んだ数。</summary>
        Date,
        /// <summary>[h] [m] [s]。</summary>
        Elapsed,
        SubSecond, AmPm,
    }

    private readonly record struct Token(TokenKind Kind, char Char = '\0', int Count = 1, string? Text = null)
    {
        public bool IsNumeral => Kind == TokenKind.Literal && Text is { Length: 1 } && char.IsAsciiDigit(Text[0]);
    }

    private readonly record struct Condition(string Operator, double Value)
    {
        public bool Met(double value) => Operator switch
        {
            "<" => value < Value,
            "<=" => value <= Value,
            ">" => value > Value,
            ">=" => value >= Value,
            "<>" => value != Value,
            _ => value == Value,
        };

        public bool OnlyNegative => (Operator == "<" && Value <= 0) || (Operator is "<=" or "=" && Value < 0);
    }

    private sealed class Section
    {
        public List<Token> Tokens { get; private set; } = [];
        public SheetColor? Color { get; set; }
        public Condition? Condition { get; set; }
        /// <summary>[$-411]（日本語）の指定がある。</summary>
        public bool Japanese { get; set; }

        /// <summary>和暦の 1 年目を「元年」と書く指定（[$-ja-JP-x-gannen]）がある。</summary>
        public bool Gannen { get; set; }

        public bool IsDate { get; private set; }
        public bool HasCalendar { get; private set; }
        public bool HasText { get; private set; }
        public bool TwelveHour { get; private set; }
        public int SubSecondDigits { get; private set; }
        public int IntegerDigits { get; private set; }
        public int DecimalDigits { get; private set; }
        /// <summary>小数部の最後の 0 の記号の位置 + 1（それより前は必ず桁を出す）。</summary>
        public int LastZeroDecimal { get; private set; }
        public bool Thousands { get; private set; }
        public int Scales { get; private set; }
        public int Percents { get; private set; }
        public int Exponent { get; private set; } = -1;
        public int Slash { get; private set; } = -1;

        public void Complete()
        {
            HasText = Tokens.Any(t => t.Kind == TokenKind.TextAt);
            IsDate = Tokens.Any(t => t.Kind is TokenKind.Date or TokenKind.Elapsed or TokenKind.AmPm);
            if (IsDate) CompleteDate();
            else CompleteNumber();
        }

        private void CompleteDate()
        {
            var result = new List<Token>(Tokens.Count);
            for (var i = 0; i < Tokens.Count; i++)
            {
                var token = Tokens[i];
                switch (token.Kind)
                {
                    // 秒の後の .0 は秒の小数。ほかの点・桁の記号は、日付の形式ではただの文字
                    case TokenKind.Point when i + 1 < Tokens.Count && Tokens[i + 1] is { Kind: TokenKind.Digit, Char: '0' } && LastDate(result) is 's':
                        var count = 0;
                        while (i + 1 < Tokens.Count && Tokens[i + 1] is { Kind: TokenKind.Digit, Char: '0' })
                        {
                            count++;
                            i++;
                        }
                        SubSecondDigits = Math.Max(SubSecondDigits, Math.Min(3, count));
                        result.Add(new Token(TokenKind.SubSecond, Count: Math.Min(3, count)));
                        break;
                    case TokenKind.Point:
                        result.Add(new Token(TokenKind.Literal, Text: "."));
                        break;
                    case TokenKind.Comma:
                        result.Add(new Token(TokenKind.Literal, Text: ","));
                        break;
                    case TokenKind.Slash:
                        result.Add(new Token(TokenKind.Literal, Text: "/"));
                        break;
                    case TokenKind.Digit:
                        result.Add(new Token(TokenKind.Literal, Text: token.Char.ToString()));
                        break;
                    default:
                        result.Add(token);
                        break;
                }
            }
            // m は、時の後か秒の前なら分（n と書いて月と分ける）
            for (var i = 0; i < result.Count; i++)
            {
                if (result[i] is not { Kind: TokenKind.Date, Char: 'm', Count: <= 2 }) continue;
                var minute = false;
                for (var k = i - 1; k >= 0; k--)
                {
                    if (result[k].Kind is not (TokenKind.Date or TokenKind.Elapsed)) continue;
                    minute = result[k].Char == 'h';
                    break;
                }
                for (var k = i + 1; k < result.Count && !minute; k++)
                {
                    if (result[k].Kind is not (TokenKind.Date or TokenKind.Elapsed)) continue;
                    minute = result[k].Char == 's';
                    break;
                }
                if (minute) result[i] = result[i] with { Char = 'n' };
            }
            Tokens = result;
            HasCalendar = result.Any(t => t.Kind == TokenKind.Date && t.Char is not ('h' or 'n' or 's'));
            TwelveHour = result.Any(t => t.Kind == TokenKind.AmPm);
        }

        private static char? LastDate(List<Token> tokens)
        {
            for (var i = tokens.Count - 1; i >= 0; i--)
            {
                if (tokens[i].Kind is TokenKind.Date or TokenKind.Elapsed) return tokens[i].Char;
            }
            return null;
        }

        private void CompleteNumber()
        {
            var firstDigit = Tokens.FindIndex(t => t.Kind == TokenKind.Digit);
            var lastDigit = Tokens.FindLastIndex(t => t.Kind == TokenKind.Digit);
            var kept = new List<Token>(Tokens.Count);
            var afterPoint = false;
            var pendingCommas = 0;
            for (var i = 0; i < Tokens.Count; i++)
            {
                var token = Tokens[i];
                switch (token.Kind)
                {
                    case TokenKind.Comma:
                        // 桁の記号の間なら 3 桁区切り、桁の記号の後ろなら 1000 で割る印、桁の外ならただの文字
                        if (firstDigit < 0 || i < firstDigit) kept.Add(new Token(TokenKind.Literal, Text: ","));
                        else pendingCommas++;
                        continue;
                    case TokenKind.Digit:
                        if (pendingCommas > 0 && !afterPoint && Exponent < 0) Thousands = true;
                        pendingCommas = 0;
                        if (Exponent >= 0) break;
                        if (afterPoint)
                        {
                            DecimalDigits++;
                            if (token.Char == '0') LastZeroDecimal = DecimalDigits;
                        }
                        else
                        {
                            IntegerDigits++;
                        }
                        break;
                    case TokenKind.Point:
                        Scales += pendingCommas;
                        pendingCommas = 0;
                        afterPoint = true;
                        break;
                    case TokenKind.Percent:
                        Percents++;
                        break;
                    case TokenKind.Exponent:
                        if (Exponent < 0 && firstDigit >= 0 && i > firstDigit && i < lastDigit)
                        {
                            Exponent = kept.Count;
                        }
                        else
                        {
                            token = new Token(TokenKind.Literal, Text: "E" + token.Char);
                        }
                        break;
                    case TokenKind.Slash:
                        // 前が桁の記号、後ろが桁の記号か数字なら分数
                        if (Slash < 0 && kept.Count > 0 && kept[^1].Kind == TokenKind.Digit && i + 1 < Tokens.Count
                            && (Tokens[i + 1].Kind == TokenKind.Digit || Tokens[i + 1].IsNumeral)) Slash = kept.Count;
                        break;
                }
                kept.Add(token);
            }
            Scales += pendingCommas;
            Tokens = kept;
        }
    }

    private sealed class Parser(string code)
    {
        private readonly List<Section> _sections = [];
        private readonly StringBuilder _literal = new();
        private Section _section = new();
        private int _i;

        public Section[] Parse()
        {
            while (_i < code.Length) Step();
            EndSection();
            return [.. _sections];
        }

        private void Step()
        {
            var c = code[_i];
            switch (c)
            {
                case ';':
                    _i++;
                    EndSection();
                    return;
                case '"':
                    var close = code.IndexOf('"', _i + 1);
                    if (close < 0) close = code.Length;
                    AddLiteral(code.AsSpan(_i + 1, close - _i - 1));
                    _i = Math.Min(code.Length, close + 1);
                    return;
                case '\\':
                case '!':
                    if (_i + 1 < code.Length) AddLiteral(code.AsSpan(_i + 1, 1));
                    _i += 2;
                    return;
                case '_':
                    if (_i + 1 < code.Length) Add(new Token(TokenKind.Skip, code[_i + 1]));
                    _i += 2;
                    return;
                case '*':
                    if (_i + 1 < code.Length) Add(new Token(TokenKind.Fill, code[_i + 1]));
                    _i += 2;
                    return;
                case '[':
                    Bracket();
                    return;
                case '0' or '#' or '?':
                    Add(new Token(TokenKind.Digit, c));
                    _i++;
                    return;
                case '.':
                    Add(new Token(TokenKind.Point));
                    _i++;
                    return;
                case ',':
                    Add(new Token(TokenKind.Comma));
                    _i++;
                    return;
                case '%':
                    Add(new Token(TokenKind.Percent));
                    _i++;
                    return;
                case '/':
                    Add(new Token(TokenKind.Slash));
                    _i++;
                    return;
                case '@':
                    Add(new Token(TokenKind.TextAt));
                    _i++;
                    return;
            }
            if (Match("General") || Match("G/標準"))
            {
                Add(new Token(TokenKind.General));
                return;
            }
            if (Match("AM/PM") || Match("A/P") || Match("午前/午後"))
            {
                Add(new Token(TokenKind.AmPm, code[_i - 1] is 'P' or 'p' ? 'A' : code[_i - 1] == '後' ? '午' : 'M'));
                return;
            }
            // 桁の記号の後の E+・E- だけが指数（[$-411]ge-m-d の e は和暦の年）
            if (c is 'E' or 'e' && _i + 1 < code.Length && code[_i + 1] is '+' or '-' && _section.Tokens.Exists(t => t.Kind == TokenKind.Digit))
            {
                Add(new Token(TokenKind.Exponent, code[_i + 1]));
                _i += 2;
                return;
            }
            var lower = char.ToLowerInvariant(c);
            if (lower is 'y' or 'm' or 'd' or 'h' or 's' or 'g' or 'e' or 'r' || (lower == 'a' && _i + 2 < code.Length && char.ToLowerInvariant(code[_i + 1]) == 'a'))
            {
                var start = _i;
                while (_i < code.Length && char.ToLowerInvariant(code[_i]) == lower) _i++;
                var count = _i - start;
                if (lower == 'r')
                {
                    // r は和暦の年、rr は元号付き（日本語版の Excel だけの書き方）
                    if (count >= 2) Add(new Token(TokenKind.Date, 'g', 3));
                    Add(new Token(TokenKind.Date, 'e', 2));
                }
                else
                {
                    Add(new Token(TokenKind.Date, lower, count));
                }
                return;
            }
            AddLiteral(code.AsSpan(_i, 1));
            _i++;
        }

        private bool Match(string word)
        {
            if (string.Compare(code, _i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            _i += word.Length;
            return true;
        }

        private void Bracket()
        {
            var close = code.IndexOf(']', _i);
            if (close < 0)
            {
                AddLiteral("[");
                _i++;
                return;
            }
            var body = code.AsSpan(_i + 1, close - _i - 1);
            _i = close + 1;
            if (body.IsEmpty) return;
            if (body[0] == '$')
            {
                // [$¥-411] = 通貨の記号と言語。[$-411] は言語だけ
                var dash = body.IndexOf('-');
                var symbol = dash < 0 ? body[1..] : body[1..dash];
                var locale = dash < 0 ? default : body[(dash + 1)..];
                AddLiteral(symbol);
                if (locale.EndsWith("411", StringComparison.Ordinal) || locale.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) _section.Japanese = true;
                if (locale.EndsWith("-x-gannen", StringComparison.OrdinalIgnoreCase)) _section.Gannen = true;
                // システムの長い日付・時刻の印。後ろに書かれた形式は使わない
                if (locale.Equals("F800", StringComparison.OrdinalIgnoreCase)) ReplaceRest("yyyy\"年\"m\"月\"d\"日\"");
                else if (locale.Equals("F400", StringComparison.OrdinalIgnoreCase)) ReplaceRest("h:mm:ss");
                return;
            }
            if (body[0] is '<' or '>' or '=')
            {
                var length = body.Length > 1 && body[1] is '=' or '>' ? 2 : 1;
                if (double.TryParse(body[length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    _section.Condition = new Condition(body[..length].ToString(), value);
                return;
            }
            var first = char.ToLowerInvariant(body[0]);
            if (first is 'h' or 'm' or 's' && body.TrimStart([body[0], char.ToUpperInvariant(first), first]).IsEmpty)
            {
                Add(new Token(TokenKind.Elapsed, first, body.Length));
                return;
            }
            // [DBNum1]（漢数字）などの知らない指定は読み飛ばす
            if (ColorOf(body) is { } color) _section.Color = color;
        }

        private void ReplaceRest(string format)
        {
            var end = code.IndexOf(';', _i);
            _i = end < 0 ? code.Length : end;
            var parser = new Parser(format);
            while (parser._i < format.Length) parser.Step();
            parser.Flush();
            foreach (var token in parser._section.Tokens) Add(token);
        }

        private static SheetColor? ColorOf(ReadOnlySpan<char> name)
        {
            var number = name.StartsWith("Color", StringComparison.OrdinalIgnoreCase) ? name[5..] : name[0] == '色' ? name[1..] : default;
            if (!number.IsEmpty) return int.TryParse(number, NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var index) && index is >= 1 and <= 56 ? SheetPalette.Indexed(index + 7) : null;
            return name.ToString().ToLowerInvariant() switch
            {
                "black" or "黒" => SheetColor.Black,
                "blue" or "青" => new SheetColor(0, 0, 255),
                "cyan" or "水" => new SheetColor(0, 255, 255),
                "green" or "緑" => new SheetColor(0, 255, 0),
                "magenta" or "紫" => new SheetColor(255, 0, 255),
                "red" or "赤" => new SheetColor(255, 0, 0),
                "white" or "白" => SheetColor.White,
                "yellow" or "黄" => new SheetColor(255, 255, 0),
                _ => null,
            };
        }

        // 日本語のファイルの通貨の「\」は、Shift_JIS の円記号と同じ番号の文字。日本語の書体では ¥ に見えるので ¥ で出す
        private void AddLiteral(ReadOnlySpan<char> text)
        {
            foreach (var c in text) _literal.Append(c == '\\' ? '¥' : c);
        }

        private void Add(Token token)
        {
            Flush();
            _section.Tokens.Add(token);
        }

        private void Flush()
        {
            if (_literal.Length == 0) return;
            _section.Tokens.Add(new Token(TokenKind.Literal, Text: _literal.ToString()));
            _literal.Clear();
        }

        private void EndSection()
        {
            Flush();
            _section.Complete();
            _sections.Add(_section);
            _section = new Section();
        }
    }
}
