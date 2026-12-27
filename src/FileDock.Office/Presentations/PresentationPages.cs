using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using FileDock.Documents.Ooxml;
using FileDock.Office.Drawings;
using FileDock.Office.Text;

namespace FileDock.Office.Presentations;

/// <summary>PowerPoint のスライド。開くときは一覧だけを読み、スライドは描くときに読む（枚数が多くてもすぐ開く）。</summary>
internal sealed class PresentationPages : OfficePages
{
    private readonly OoxmlPackage _package;
    private readonly CancellationToken _cancellation;
    private readonly List<string> _slides = [];
    private readonly int _firstNumber;
    private readonly Size _size;
    private readonly ImageStore _images = new();
    private readonly Dictionary<string, XElement?> _parts = [];
    private readonly Dictionary<string, Theme> _themes = [];

    public PresentationPages(OoxmlPackage package, CancellationToken cancellationToken)
    {
        _package = package;
        _cancellation = cancellationToken;
        var part = package.MainPart ?? "ppt/presentation.xml";
        var root = package.LoadMarkup(part) ?? throw new InvalidDataException("presentation.xml が無い");
        var relations = package.Relations(part);
        foreach (var id in root.Child("sldIdLst").Children("sldId"))
            if (id.RelationId("id") is { } relation && relations.TryGetValue(relation, out var target) && package.Has(target.Part)) _slides.Add(target.Part);
        var size = root.Child("sldSz");
        _size = new Size(Math.Clamp(Units.Emu(size.Attr("cx"), 960), 10, 20_000), Math.Clamp(Units.Emu(size.Attr("cy"), 720), 10, 20_000));
        _firstNumber = Units.Int(root.Attr("firstSlideNum"), 1);
        DefaultTextStyle = root.Child("defaultTextStyle");
        TableStyles = new TableStyles(relations.Values.FirstOrDefault(r => r.Type == "tableStyles").Part is { } styles ? package.LoadXml(styles) : null);
        // 行頭・行末に置かない文字は、ファイルに書いてある（日本語版の PowerPoint）
        if (root.Child("kinsoku") is { } kinsoku) Kinsoku = new Kinsoku(kinsoku.Attr("invalStChars") ?? "", kinsoku.Attr("invalEndChars") ?? "");
    }

    public XElement? DefaultTextStyle { get; }

    public TableStyles TableStyles { get; }

    public Kinsoku Kinsoku { get; } = Kinsoku.Strict;

    public CancellationToken Cancellation => _cancellation;

    public override IReadOnlyList<Size> PageSizes => [.. Enumerable.Repeat(_size, Math.Min(_slides.Count, MaxPages))];

    public override int PageCount => _slides.Count;

    public override void DrawPage(int index, DrawingContext dc)
    {
        if (_package.LoadMarkup(_slides[index]) is not { } slide) return;
        // レイアウトとマスターは多くのスライドで共通なので、読んだものを使い回す
        var layoutPart = Related(_slides[index], "slideLayout");
        var masterPart = Related(layoutPart, "slideMaster");
        XElement? layout = Load(layoutPart), master = Load(masterPart);
        var theme = LoadTheme(Related(masterPart, "theme"));
        var colors = new ColorMap(Override(slide) ?? Override(layout) ?? master?.Child("clrMap"));
        DrawingScope Scope(string part) => new(_package, part, theme, colors, _images);
        var context = new SlideContext(this, slide, layout, master, _firstNumber + index);
        new SlidePainter(dc, context, new Rect(_size)).Paint(Scope(_slides[index]), layoutPart is null ? null : Scope(layoutPart), masterPart is null ? null : Scope(masterPart));
    }

    private static XElement? Override(XElement? part) => part?.Child("clrMapOvr")?.Child("overrideClrMapping");

    private string? Related(string? part, string type) => part is null ? null : _package.Relations(part).Values.FirstOrDefault(r => r.Type == type).Part;

    private XElement? Load(string? part)
    {
        if (part is null) return null;
        if (!_parts.TryGetValue(part, out var root)) _parts[part] = root = _package.LoadMarkup(part);
        return root;
    }

    private Theme LoadTheme(string? part)
    {
        var key = part ?? "";
        if (!_themes.TryGetValue(key, out var theme)) _themes[key] = theme = new Theme(part is null ? null : _package.LoadMarkup(part));
        return theme;
    }
}

/// <summary>描いているスライドと、その継承元。</summary>
internal sealed record SlideContext(PresentationPages Pages, XElement Slide, XElement? Layout, XElement? Master, int Number)
{
    /// <summary>自動の文字（スライド番号）。日付などは、ファイルに残っている文字を使う。</summary>
    public string? FieldText(string type) => type == "slidenum" ? Number.ToString() : null;
}
