namespace FileDock.Core.Preview.Syntax;

/// <summary>
/// 行の並びの色付け（DESIGN 4.14）。作るときに（UI スレッド外で）全行の行頭の状態を求めておき、
/// 描く行だけをその状態から字句に分ける（見えている行だけをすぐ色付けできる）。
/// </summary>
public sealed class SyntaxHighlighter
{
    private readonly ISyntaxLexer _lexer;
    private readonly IReadOnlyList<string> _lines;
    // 各行の行頭の状態（ブロックコメント・複数行の文字列などの続き）
    private readonly int[] _startStates;

    public SyntaxHighlighter(ISyntaxLexer lexer, IReadOnlyList<string> lines, CancellationToken cancellationToken = default)
    {
        _lexer = lexer;
        _lines = lines;
        _startStates = new int[lines.Count];
        var scratch = new List<SyntaxSpan>();
        var state = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            _startStates[i] = state;
            scratch.Clear();
            state = lexer.Lex(lines[i], state, scratch);
        }
    }

    /// <summary>拡張子で色付けできるなら作る（知らない拡張子は null）。</summary>
    public static SyntaxHighlighter? ForPath(string path, IReadOnlyList<string> lines, CancellationToken cancellationToken = default) =>
        SyntaxLanguages.ForPath(path) is { } lexer ? new SyntaxHighlighter(lexer, lines, cancellationToken) : null;

    public int LineCount => _lines.Count;

    /// <summary>その行の行頭の状態（0 = 通常）。</summary>
    public int StateAt(int line) => _startStates[line];

    /// <summary>その行の色付けの範囲（左から順、重ならない）。</summary>
    public IReadOnlyList<SyntaxSpan> SpansOf(int line)
    {
        var spans = new List<SyntaxSpan>();
        _lexer.Lex(_lines[line], _startStates[line], spans);
        return spans;
    }
}
