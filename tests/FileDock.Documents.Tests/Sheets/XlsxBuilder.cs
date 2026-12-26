using System.IO.Compression;
using System.Text;

namespace FileDock.Documents.Tests.Sheets;

/// <summary>試験用の最小の .xlsx を組み立てる（部品は文字列で渡す。バイナリの見本を repo に入れないため）。</summary>
internal sealed class XlsxBuilder
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    private readonly List<(string Name, string State, string Xml, string Type)> _sheets = [];
    private readonly Dictionary<string, byte[]> _parts = [];

    public string? SharedStrings { get; set; }
    public string? Styles { get; set; }
    public string WorkbookProperties { get; set; } = "";

    /// <summary>シートを足す。xml は worksheet の中身。</summary>
    public XlsxBuilder Sheet(string name, string xml, string state = "visible", string type = "worksheet")
    {
        _sheets.Add((name, state, xml, type));
        return this;
    }

    public XlsxBuilder Part(string name, string xml) => Part(name, Encoding.UTF8.GetBytes(xml));

    public XlsxBuilder Part(string name, byte[] data)
    {
        _parts[name] = data;
        return this;
    }

    public XlsxBuilder Relations(string name, params (string Id, string Type, string Target, bool External)[] items) =>
        Part(name, $"<Relationships xmlns=\"{PackageRel}\">" + string.Concat(items.Select(r =>
            $"<Relationship Id=\"{r.Id}\" Type=\"{Rel}/{r.Type}\" Target=\"{r.Target}\"{(r.External ? " TargetMode=\"External\"" : "")}/>")) + "</Relationships>");

    public string Save(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var relations = new List<(string, string, string, bool)>();
        var list = new StringBuilder();
        for (var i = 0; i < _sheets.Count; i++)
        {
            var (name, state, xml, type) = _sheets[i];
            Write(zip, $"xl/worksheets/sheet{i + 1}.xml", $"<worksheet xmlns=\"{Main}\" xmlns:r=\"{Rel}\">{xml}</worksheet>");
            relations.Add(($"rId{i + 1}", type, $"worksheets/sheet{i + 1}.xml", false));
            list.Append($"<sheet name=\"{name}\" sheetId=\"{i + 1}\" state=\"{state}\" r:id=\"rId{i + 1}\"/>");
        }
        if (SharedStrings is not null)
        {
            Write(zip, "xl/sharedStrings.xml", $"<sst xmlns=\"{Main}\">{SharedStrings}</sst>");
            relations.Add(("rIdS", "sharedStrings", "/xl/sharedStrings.xml", false));
        }
        if (Styles is not null)
        {
            Write(zip, "xl/styles.xml", $"<styleSheet xmlns=\"{Main}\">{Styles}</styleSheet>");
            relations.Add(("rIdT", "styles", "styles.xml", false));
        }
        Relations("xl/_rels/workbook.xml.rels", [.. relations]);
        Relations("_rels/.rels", ("rId1", "officeDocument", "xl/workbook.xml", false));
        Write(zip, "xl/workbook.xml", $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><workbookPr {WorkbookProperties}/><sheets>{list}</sheets></workbook>");
        foreach (var (name, data) in _parts)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data);
        }
        return path;
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}

/// <summary>試験ごとの一時フォルダ。</summary>
public abstract class TempFolderTests : IDisposable
{
    protected string Folder { get; } = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));

    protected TempFolderTests() => Directory.CreateDirectory(Folder);

    protected string PathOf(string name) => Path.Combine(Folder, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
            // 一時フォルダの後始末に失敗してもテストの結果には関係ない
        }
        GC.SuppressFinalize(this);
    }
}
