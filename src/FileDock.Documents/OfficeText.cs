using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace FileDock.Documents;

/// <summary>
/// Word・PowerPoint・OpenDocument の新しい形式から、本文の文字だけを取り出す（変換プログラムが無いとき・変換する前の表示用）。
/// 書式・図・表の形は捨てる。
/// </summary>
public static partial class OfficeText
{
    private const int MaxLines = 20_000;
    private const long MaxPartCharacters = 64L * 1024 * 1024;

    public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".docx" or ".docm" or ".dotx" or ".dotm" or ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" or ".odt" or ".odp" or ".ott" or ".otp";

    /// <summary>行の一覧。読めなければ null。</summary>
    public static IReadOnlyList<string>? Read(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var lines = new List<string>();
            if (zip.GetEntry("word/document.xml") is { } word)
            {
                ReadParagraphs(word, lines, cancellationToken);
            }
            else if (zip.GetEntry("content.xml") is { } openDocument)
            {
                ReadParagraphs(openDocument, lines, cancellationToken);
            }
            else
            {
                var slides = zip.Entries
                    .Select(e => (Entry: e, Match: SlideName().Match(e.FullName)))
                    .Where(x => x.Match.Success)
                    .OrderBy(x => int.Parse(x.Match.Groups[1].ValueSpan))
                    .ToList();
                foreach (var (entry, match) in slides)
                {
                    if (lines.Count > 0) lines.Add(string.Empty);
                    lines.Add($"── スライド {match.Groups[1].Value} ──");
                    ReadParagraphs(entry, lines, cancellationToken);
                }
            }
            return Tidy(lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>先頭と末尾の空の行を除き、続く空の行は 1 つにする（レイアウト用の空の段落が多いため）。</summary>
    private static List<string>? Tidy(List<string> lines)
    {
        var result = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            var blank = string.IsNullOrWhiteSpace(line);
            if (blank && (result.Count == 0 || result[^1].Length == 0)) continue;
            result.Add(blank ? string.Empty : line);
        }
        if (result.Count > 0 && result[^1].Length == 0) result.RemoveAt(result.Count - 1);
        return result.Count == 0 ? null : result;
    }

    [GeneratedRegex(@"^ppt/slides/slide(\d{1,6})\.xml$")]
    private static partial Regex SlideName();

    /// <summary>段落（w:p・a:p・text:p・text:h）を 1 行ずつ。表のセルはそれぞれの段落になる。</summary>
    private static void ReadParagraphs(ZipArchiveEntry entry, List<string> lines, CancellationToken cancellationToken)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPartCharacters,
        });
        var text = new StringBuilder();
        var depth = 0; // 段落の中に段落が入ることがある（図の中の文字）
        var isOpenDocument = entry.FullName == "content.xml";
        var collecting = false;
        while (reader.Read())
        {
            if (lines.Count >= MaxLines) return;
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "p" or "h" when IsParagraph(reader):
                        cancellationToken.ThrowIfCancellationRequested();
                        if (reader.IsEmptyElement) lines.Add(string.Empty);
                        else depth++;
                        break;
                    case "t" when !isOpenDocument && !reader.IsEmptyElement:
                        collecting = true;
                        break;
                    case "tab":
                        text.Append('\t');
                        break;
                    case "br" or "line-break":
                        text.Append(' ');
                        break;
                    case "s" when isOpenDocument:
                        text.Append(' ');
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "t") collecting = false;
                else if (reader.LocalName is "p" or "h" && IsParagraph(reader) && depth > 0)
                {
                    depth--;
                    lines.Add(text.ToString());
                    text.Clear();
                }
            }
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (collecting || (isOpenDocument && depth > 0)) text.Append(reader.Value.Replace('\n', ' ').Replace("\r", string.Empty));
            }
        }
    }

    private static bool IsParagraph(XmlReader reader) =>
        reader.NamespaceURI.EndsWith("/wordprocessingml/2006/main", StringComparison.Ordinal)
        || reader.NamespaceURI.EndsWith("/drawingml/2006/main", StringComparison.Ordinal)
        || reader.NamespaceURI.EndsWith("/wordprocessingml/main", StringComparison.Ordinal)
        || reader.NamespaceURI.EndsWith("/drawingml/main", StringComparison.Ordinal)
        || reader.NamespaceURI == "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
}
