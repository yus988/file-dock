namespace FileDock.Core.Preview.Syntax;

/// <summary>色付けの種類（DESIGN 4.14）。None は地の文字色。</summary>
public enum SyntaxClass
{
    None,
    Comment,
    String,
    Number,
    Keyword,
    /// <summary>型名・タグ名など。</summary>
    Type,
    /// <summary>プロパティのキー（JSON・YAML・INI のキー、XML の属性名、変数）。</summary>
    Key,
}

/// <summary>1 行の中の色付けの範囲（行頭からの文字位置）。</summary>
public readonly record struct SyntaxSpan(int Start, int Length, SyntaxClass Class);

/// <summary>
/// 1 行ずつの字句解析。複数行にまたがる構文（ブロックコメント・複数行の文字列など）は行頭・行末の状態（int。0 = 通常）で引き継ぐ。
/// 純粋な関数（同じ行と状態なら同じ結果）。範囲は重ならず、左から順に並ぶ。
/// </summary>
public interface ISyntaxLexer
{
    /// <summary>line を字句に分けて spans に足す。state = 行頭の状態。戻り値 = 行末の状態（次の行の行頭の状態）。</summary>
    int Lex(string line, int state, List<SyntaxSpan> spans);
}
