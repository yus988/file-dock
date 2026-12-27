using System.IO;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using FileDock.Documents;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings;
using FileDock.Office.Text;
using FileDock.Office.Words.Formats;

namespace FileDock.Office.Words.Reading;

/// <summary>文書全体で共通のもの（テーマ・スタイル・設定）と、部品（本文・ヘッダー・脚注など）の読み方。</summary>
internal sealed class WordDocument
{
    private readonly Dictionary<string, DrawingScope> _scopes = [];
    private readonly ImageStore _images = new();
    private readonly XElement? _settings;
    private readonly Dictionary<string, (string Type, string Part)> _relations;

    public WordDocument(OoxmlPackage package, CancellationToken cancellationToken)
    {
        Package = package;
        Cancellation = cancellationToken;
        MainPart = package.MainPart ?? "word/document.xml";
        Root = package.LoadMarkup(MainPart) ?? throw new DocumentReadException("文書の本文がないため表示できません");
        _relations = package.Relations(MainPart);
        var themeRoot = Load("theme");
        _settings = Load("settings");
        Theme = new Theme(themeRoot);
        Colors = new WordColors(Theme, _settings?.Child("clrSchemeMapping"));
        MainScope = Scope(MainPart);
        Styles = new StyleSheet(Load("styles"), Load("numbering"), Colors, new WordFonts(themeRoot, _settings?.Child("themeFontLang").W("eastAsia")), DrawingColor);
        CompatibilityMode = _settings?.Child("compat").Children("compatSetting").FirstOrDefault(c => c.W("name") == "compatibilityMode").Int("val") ?? 12;
        DefaultTab = _settings?.Child("defaultTabStop").Length("val") is > 0 and var tab ? tab : Units.Twip(720);
        EvenAndOddHeaders = _settings.Flag("evenAndOddHeaders") == true;
        MirrorMargins = _settings.Flag("mirrorMargins") == true;
        Kinsoku = ReadKinsoku();
        CompressPunctuation = _settings.Val("characterSpacingControl") is "compressPunctuation" or "compressPunctuationAndJapaneseKana";
        AdjustLineHeightInTable = _settings?.Child("compat").Flag("adjustLineHeightInTable") == true;
        ExpandShiftReturn = _settings?.Child("compat").Flag("doNotExpandShiftReturn") != true;
        if (_settings.Flag("displayBackgroundShape") == true && Root.Child("background") is { } background) Background = Colors.Read(background, "color");
    }

    public OoxmlPackage Package { get; }

    public CancellationToken Cancellation { get; }

    public string MainPart { get; }

    /// <summary>w:document。</summary>
    public XElement Root { get; }

    public Theme Theme { get; }

    public WordColors Colors { get; }

    public StyleSheet Styles { get; }

    public DrawingScope MainScope { get; }

    /// <summary>どの版の Word の決まりで組むか（15 = Word 2013 以降）。</summary>
    public int CompatibilityMode { get; }

    public double DefaultTab { get; }

    public bool EvenAndOddHeaders { get; }

    public bool MirrorMargins { get; }

    public Kinsoku Kinsoku { get; }

    /// <summary>行に収めるために、句読点・かっこの空きを詰めてよい。</summary>
    public bool CompressPunctuation { get; }

    /// <summary>表の中でも文書グリッドに合わせる（ふつうは合わせない）。</summary>
    public bool AdjustLineHeightInTable { get; }

    /// <summary>両端揃えの段落で、改行（Shift+Enter）で終わる行も広げる。</summary>
    public bool ExpandShiftReturn { get; }

    /// <summary>ページの色。</summary>
    public Color? Background { get; }

    public string? FootnoteFormat => _settings?.Child("footnotePr").Val("numFmt");

    public string? EndnoteFormat => _settings?.Child("endnotePr").Val("numFmt");

    private Kinsoku ReadKinsoku()
    {
        string? Custom(string name) => _settings.Children(name).FirstOrDefault(e => e.W("lang") is not { } lang || lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase)).W("val");
        if (Custom("noLineBreaksBefore") is { } before && Custom("noLineBreaksAfter") is { } after) return new Kinsoku(before, after);
        return _settings.Flag("strictFirstAndLastChars") == true ? Kinsoku.Strict : Kinsoku.Normal;
    }

    /// <summary>本文から指している、この種類の部品（styles・numbering・footnotes など）。</summary>
    public XElement? Load(string type) => LoadPart(PartOfType(type));

    public string? PartOfType(string type) => _relations.Values.FirstOrDefault(r => r.Type == type).Part;

    /// <summary>1 つの部品が壊れていても、ほかは出す。</summary>
    public XElement? LoadPart(string? part)
    {
        try
        {
            return Package.LoadMarkup(part);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            return null;
        }
    }

    public DrawingScope Scope(string part)
    {
        if (!_scopes.TryGetValue(part, out var scope)) _scopes[part] = scope = new DrawingScope(Package, part, Theme, Colors.Map, _images) { ThemePart = PartOfType("theme") };
        return scope;
    }

    // w14 の塗り（文字のワードアート）の色。スタイルの中でも使うので、テーマだけで決まるものを読む
    private Color? DrawingColor(XElement element) => FillReader.MainColor(FillReader.Find(Plain(element)), MainScope);

    // w14:srgbClr などは val に名前空間が付くので、DrawingML と同じ形にする
    private static XElement Plain(XElement element) => new(element.Name.LocalName, element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(a.Name.LocalName, a.Value)), element.Elements().Select(Plain));
}

/// <summary>脚注・文末脚注の番号。本文に出てきた順に付ける。</summary>
internal sealed class NoteNumbers(string? footnoteFormat, string? endnoteFormat)
{
    private readonly Dictionary<(string Id, bool Footnote), string> _labels = [];
    private readonly List<string> _endnotes = [];
    private int _footnotes;

    /// <summary>いま読んでいる脚注の番号（脚注の中の、自分の番号の印に使う）。</summary>
    public string? Current { get; set; }

    /// <summary>出てきた順の文末脚注。</summary>
    public IReadOnlyList<string> Endnotes => _endnotes;

    public string Next(string id, bool footnote)
    {
        if (_labels.TryGetValue((id, footnote), out var known)) return known;
        if (!footnote) _endnotes.Add(id);
        return _labels[(id, footnote)] = footnote ? NumberFormats.Format(footnoteFormat ?? "decimal", ++_footnotes) : NumberFormats.Format(endnoteFormat ?? "lowerRoman", _endnotes.Count);
    }

    public string? Label(string id, bool footnote) => _labels.GetValueOrDefault((id, footnote));
}
