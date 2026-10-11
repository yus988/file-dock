namespace FileDock.Core.Preview;

/// <summary>
/// テキストのプレビューの行（DESIGN 4.14）。
/// Truncated = バイト数・行数の上限で打ち切った。ClippedLines = 長すぎる行を途中で切った。
/// LongestLineCells = いちばん長い行の表示幅（半角 = 1、全角 = 2。横スクロールの幅の見込みに使う）。
/// </summary>
public sealed record TextPreviewLines(IReadOnlyList<string> Lines, string EncodingName, bool Truncated, bool ClippedLines, int LongestLineCells);

/// <summary>テキストのプレビュー用に、ファイルの先頭を読んで行に分ける。</summary>
public static class TextPreviewLineReader
{
    public const int MaxBytes = 1024 * 1024;
    public const int MaxLines = 20_000;
    /// <summary>1 行の上限（1 行に詰めた JSON などで描画が止まらないように）。</summary>
    public const int MaxLineLength = 10_000;
    public const int TabCells = 4;

    /// <summary>
    /// 中身の先頭がテキストらしくなければ（NUL・制御文字が多い）null。共有して開く（他のアプリが書き込み中・削除予定でも読める）。
    /// </summary>
    public static TextPreviewLines? ReadFile(string path, int maxBytes = MaxBytes, int maxLines = MaxLines, int maxLineLength = MaxLineLength,
        CancellationToken cancellationToken = default)
    {
        var head = new byte[4096];
        int n;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            n = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }
        if (!PreviewClassifier.LooksLikeText(head.AsSpan(0, n))) return null;
        cancellationToken.ThrowIfCancellationRequested();
        var text = TextPreviewDecoder.ReadFile(path, maxBytes);
        cancellationToken.ThrowIfCancellationRequested();
        return Split(text, maxLines, maxLineLength);
    }

    /// <summary>
    /// 行に分ける（CRLF・LF・CR）。最後の改行の後の空行は数えない。
    /// </summary>
    public static TextPreviewLines Split(TextPreview text, int maxLines = MaxLines, int maxLineLength = MaxLineLength)
    {
        var s = text.Text;
        var lines = new List<string>();
        var truncated = text.Truncated;
        var clipped = false;
        var longest = 0;
        var start = 0;
        while (true)
        {
            if (lines.Count >= maxLines)
            {
                truncated |= start < s.Length;
                break;
            }
            var end = s.IndexOfAny(['\r', '\n'], start);
            var line = end < 0 ? s[start..] : s[start..end];
            if (line.Length > maxLineLength)
            {
                // サロゲートの組を割らない
                var cut = char.IsLowSurrogate(line[maxLineLength]) ? maxLineLength - 1 : maxLineLength;
                line = line[..cut] + "…";
                clipped = true;
            }
            if (end < 0)
            {
                // 改行で終わらない最後の行。バイト数で打ち切ったときは途中で切れているので捨てる（それしか無ければ残す）
                if (!(text.Truncated && lines.Count > 0)) Add(line);
                break;
            }
            Add(line);
            start = end + (s[end] == '\r' && end + 1 < s.Length && s[end + 1] == '\n' ? 2 : 1);
            if (start >= s.Length) break;
        }
        return new TextPreviewLines(lines, text.EncodingName, truncated, clipped, longest);

        void Add(string line)
        {
            lines.Add(line);
            longest = Math.Max(longest, DisplayCells(line));
        }
    }

    /// <summary>表示幅（半角 = 1、全角 = 2、タブ = 次の 4 の倍数まで）。等幅フォントでの横幅の見込み。</summary>
    public static int DisplayCells(ReadOnlySpan<char> line)
    {
        var cells = 0;
        foreach (var c in line)
        {
            if (c == '\t') cells += TabCells - cells % TabCells;
            else if (char.IsLowSurrogate(c)) continue; // 組の前半で 2 と数えた
            else if (char.IsHighSurrogate(c) || IsWide(c)) cells += 2;
            else cells++;
        }
        return cells;
    }

    /// <summary>東アジアの全角（おおまかな範囲。ハングル字母・CJK・全角記号・半角カナを除く全角形）。</summary>
    private static bool IsWide(char c) => c >= 0x1100 && (
        c <= 0x115F
        || (c >= 0x2E80 && c <= 0xA4CF && c != 0x303F)
        || (c >= 0xAC00 && c <= 0xD7A3)
        || (c >= 0xF900 && c <= 0xFAFF)
        || (c >= 0xFE30 && c <= 0xFE4F)
        || (c >= 0xFF00 && c <= 0xFF60)
        || (c >= 0xFFE0 && c <= 0xFFE6));
}
