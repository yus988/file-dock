using System.Net;
using System.Text;

namespace FileDock.Documents.Mail;

/// <summary>
/// HTML のメールの本文をタグの無い文字にする（画像・外部の参照は読みに行かない）。
/// 1 回の走査で終わる（閉じないタグを並べた入力でも時間が延びない）。
/// </summary>
internal static class HtmlText
{
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "head", "title", "noscript", "template" };

    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "tr", "table", "ul", "ol", "li", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "hr", "br",
        "section", "article", "header", "footer", "center", "dl", "dt", "dd",
    };

    public static string ToText(string html, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var raw = new StringBuilder(); // 実体参照を戻す前の地の文
        var pre = 0;
        var i = 0;
        var steps = 0;
        var noHeadEnd = false; // 閉じない head を何度も末尾まで探さない
        while (i < html.Length)
        {
            if ((++steps & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var c = html[i];
            if (c != '<' || i + 1 >= html.Length || !(char.IsAsciiLetter(html[i + 1]) || html[i + 1] is '/' or '!' or '?'))
            {
                if (pre > 0) raw.Append(c);
                else if (c is ' ' or '\t' or '\r' or '\n' or '\f')
                {
                    if (raw.Length > 0 ? raw[^1] is not ' ' : text.Length > 0 && text[^1] is not (' ' or '\n' or '\t')) raw.Append(' ');
                }
                else raw.Append(c);
                i++;
                continue;
            }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                var close = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = close < 0 ? html.Length : close + 3;
                continue;
            }

            // タグの終わりを探す（属性の引用符の中の '>' は飛ばす）
            var end = i + 1;
            var quote = '\0';
            while (end < html.Length)
            {
                var d = html[end];
                if (quote != '\0')
                {
                    if (d == quote) quote = '\0';
                }
                else if (d is '"' or '\'' && html[end - 1] == '=') quote = d;
                else if (d == '>') break;
                end++;
            }
            var closing = html[i + 1] == '/';
            var start = i + (closing ? 2 : 1);
            var stop = start;
            while (stop < html.Length && stop - start < 32 && char.IsAsciiLetterOrDigit(html[stop])) stop++;
            var name = html[start..stop];
            i = end >= html.Length ? html.Length : end + 1;

            if (!closing && Hidden.Contains(name))
            {
                // 中身ごと捨てる。閉じが無ければ最後まで（head は body が始まれば終わり）
                var isHead = name.Equals("head", StringComparison.OrdinalIgnoreCase);
                var close = isHead && noHeadEnd ? -1 : html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                if (close < 0 && isHead)
                {
                    noHeadEnd = true;
                    close = html.IndexOf("<body", i, StringComparison.OrdinalIgnoreCase);
                }
                i = close < 0 ? html.Length : close;
                continue;
            }
            if (name.Equals("pre", StringComparison.OrdinalIgnoreCase)) pre = closing ? Math.Max(0, pre - 1) : pre + 1;
            if (Blocks.Contains(name))
            {
                Flush();
                var isBreak = name.Equals("br", StringComparison.OrdinalIgnoreCase);
                while (text.Length > 0 && text[^1] is ' ' or '\t') text.Length--;
                if (text.Length > 0 && (isBreak || text[^1] != '\n')) text.Append('\n');
                if (!closing && name.Equals("li", StringComparison.OrdinalIgnoreCase)) text.Append("・");
            }
            else if (!closing && name is "td" or "th" or "TD" or "TH")
            {
                Flush();
                if (text.Length > 0 && text[^1] is not ('\n' or '\t')) text.Append('\t');
            }
            if (text.Length > MailCommon.MaxBodyChars) break;
        }
        Flush();

        // 空行は 2 つまで
        var result = new StringBuilder(text.Length);
        var newlines = 0;
        foreach (var c in text.ToString())
        {
            newlines = c == '\n' ? newlines + 1 : 0;
            if (newlines <= 3) result.Append(c == '\u00a0' ? ' ' : c);
        }
        return result.ToString().Trim('\n', ' ', '\t');

        void Flush()
        {
            if (raw.Length == 0) return;
            var decoded = WebUtility.HtmlDecode(raw.ToString());
            if (text.Length == 0 || text[^1] is '\n' or '\t') decoded = decoded.TrimStart(' ');
            text.Append(decoded);
            raw.Clear();
        }
    }
}
