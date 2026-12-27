using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileDock.Office.Tests.Words;

/// <summary>試験用の小さな .docx。書体は MS 明朝の 10 ポイント（全角 1 文字が 10 ポイント）、本文は幅 200 × 高さ 130 ポイント（10 行）。</summary>
internal static class DocxBuilder
{
    public const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"";
    private const string Relation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    public static string P(string text, string properties = "", string run = "") => $"<w:p><w:pPr>{properties}</w:pPr>{R(text, run)}</w:p>";

    public static string R(string text, string run = "") => $"<w:r><w:rPr>{run}</w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    public static string Cell(int width, string content, string properties = "") => $"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>{properties}</w:tcPr>{content}</w:tc>";

    public static string Table(int[] grid, params string[] rows) =>
        $"<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblLayout w:type=\"fixed\"/></w:tblPr><w:tblGrid>{string.Concat(grid.Select(g => $"<w:gridCol w:w=\"{g}\"/>"))}</w:tblGrid>{string.Concat(rows)}</w:tbl>";

    public static string Row(string cells, string properties = "") => $"<w:tr><w:trPr>{properties}</w:trPr>{cells}</w:tr>";

    public static string Section(string more = "") =>
        $"<w:sectPr><w:pgSz w:w=\"6000\" w:h=\"4600\"/><w:pgMar w:top=\"1000\" w:right=\"1000\" w:bottom=\"1000\" w:left=\"1000\" w:header=\"200\" w:footer=\"200\" w:gutter=\"0\"/>{more}</w:sectPr>";

    public static byte[] Make(string body, string? section = null, string styles = "", string? numbering = null, string? rawDocument = null)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
            Add("_rels/.rels", Relations(("rId1", "officeDocument", "word/document.xml")));
            Add("word/_rels/document.xml.rels", numbering is null ? Relations(("rId1", "styles", "styles.xml"), ("rId3", "settings", "settings.xml")) : Relations(("rId1", "styles", "styles.xml"), ("rId3", "settings", "settings.xml"), ("rId2", "numbering", "numbering.xml")));
            Add("word/document.xml", rawDocument ?? $"<w:document {Namespaces}><w:body>{body}{section ?? Section()}</w:body></w:document>");
            Add("word/styles.xml", $"<w:styles {Namespaces}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"MS Mincho\" w:hAnsi=\"MS Mincho\" w:eastAsia=\"MS Mincho\"/><w:sz w:val=\"20\"/></w:rPr></w:rPrDefault></w:docDefaults><w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"a\"><w:name w:val=\"Normal\"/></w:style>{styles}</w:styles>");
            // 互換モードが無い文書は、Word 2007 までの組み方になる
            Add("word/settings.xml", $"<w:settings {Namespaces}><w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat></w:settings>");
            if (numbering is not null) Add("word/numbering.xml", $"<w:numbering {Namespaces}>{numbering}</w:numbering>");
        }
        return memory.ToArray();
    }

    private static string Relations(params (string Id, string Type, string Target)[] items) =>
        $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{string.Concat(items.Select(i => $"<Relationship Id=\"{i.Id}\" Type=\"{Relation}{i.Type}\" Target=\"{i.Target}\"/>"))}</Relationships>";
}
