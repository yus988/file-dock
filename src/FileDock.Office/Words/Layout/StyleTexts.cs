using FileDock.Office.Text;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>ページごとの、スタイルの付いた段落の文字（ヘッダーに「いまの章の見出し」を出す STYLEREF 用）。</summary>
internal sealed class StyleTexts(WordDocument document, IReadOnlyList<Page> pages)
{
    private readonly Dictionary<(int Page, string Style), (string First, string Last)?> _known = [];

    /// <summary>ページにあれば、その最初（takesLast なら最後）。無ければ、前のページをさかのぼって、最後のもの。</summary>
    public string? Find(int page, FieldTag tag)
    {
        if (tag.Style is not { } name) return null;
        if (On(page, name) is { } here) return tag.TakesLast ? here.Last : here.First;
        for (var i = page - 1; i >= 0; i--)
            if (On(i, name) is { } before) return before.Last;
        for (var i = page + 1; i < pages.Count; i++)
            if (On(i, name) is { } after) return after.First;
        return null;
    }

    private (string First, string Last)? On(int page, string name)
    {
        if (_known.TryGetValue((page, name), out var known)) return known;
        string? first = null, last = null;
        ParagraphBlock? previous = null;
        foreach (var paragraph in Paragraphs(pages[page].Text))
        {
            if (ReferenceEquals(paragraph, previous)) continue;
            previous = paragraph;
            if (!Matches(paragraph.Style, name)) continue;
            last = string.Concat(paragraph.Inlines.OfType<TextInline>().Select(i => i.Text)).Trim();
            first ??= last;
        }
        return _known[(page, name)] = first is null ? null : (first, last!);
    }

    private static IEnumerable<ParagraphBlock> Paragraphs(Frame frame)
    {
        foreach (var item in frame.Items)
        {
            if (item is LineItem line) yield return line.Paragraph;
            else if (item is TableRowItem row)
                foreach (var paragraph in row.Placements().SelectMany(p => Paragraphs(p.Frame))) yield return paragraph;
        }
    }

    /// <summary>組み込みのスタイルは、ファイルの中では英語の名前、フィールドの中では Word の表示の言葉の名前で書かれている。</summary>
    private bool Matches(string? style, string name)
    {
        if (document.Styles.StyleName(style) is not { } own) return false;
        if (string.Equals(own, name, StringComparison.OrdinalIgnoreCase)) return true;
        if (!own.StartsWith("heading ", StringComparison.OrdinalIgnoreCase)) return string.Equals(own, "Title", StringComparison.OrdinalIgnoreCase) && name == "表題";
        var number = own["heading ".Length..].Trim();
        return name == number || name.StartsWith("見出し", StringComparison.Ordinal) && name["見出し".Length..].Trim() == number;
    }
}
