using System.Windows;
using System.Windows.Media;
using MiruDock.Documents;
using MiruDock.Documents.Ooxml;
using MiruDock.Office.Drawings;
using MiruDock.Office.Words.Formats;
using MiruDock.Office.Words.Layout;
using MiruDock.Office.Words.Reading;

namespace MiruDock.Office.Words;

/// <summary>Word の文書。開くときに全ページの割り付けまで済ませる。</summary>
internal sealed class WordPages : OfficePages
{
    private readonly WordDocument _document;
    private readonly HeaderFooter _headers;
    private readonly List<Page> _pages;
    private readonly StyleTexts _styleTexts;

    public WordPages(OoxmlPackage package, CancellationToken cancellationToken)
    {
        _document = new WordDocument(package, cancellationToken);
        var body = _document.Root.Child("body") ?? throw new DocumentReadException("文書の本文がないため表示できません");
        var numbers = new NoteNumbers(_document.FootnoteFormat, _document.EndnoteFormat);
        var sections = new BodyReader(_document, _document.MainScope, numbers).ReadSections(body);
        var notes = new NoteStore(_document, numbers);
        sections[^1].Blocks.AddRange(notes.Endnotes());
        _headers = new HeaderFooter(_document);
        _headers.Preload(sections);

        _pages = new Paginator(_document, _headers, notes, 1).Run(sections);
        // 本文の中に「全ページ数」があれば、数が決まってから組み直す
        if (_pages.Count != 1 && sections.Any(s => s.Blocks.OfType<ParagraphBlock>().Any(p => p.HasFields))) _pages = new Paginator(_document, _headers, notes, _pages.Count).Run(sections);
        _styleTexts = new StyleTexts(_document, _pages);
        PageSizes = [.. _pages.Select(p => p.Size)];
    }

    public override IReadOnlyList<Size> PageSizes { get; }

    /// <summary>組み終えたページ（試験用）。</summary>
    internal IReadOnlyList<Page> Pages => _pages;

    public override void DrawPage(int index, DrawingContext dc)
    {
        var page = _pages[index];
        if (_document.Background is { } background) dc.DrawRectangle(ColorReader.Brush(background), null, new Rect(page.Size));
        if (page.IsBlank) return;
        var fields = new FieldValues(page.Number, _pages.Count, _pages.Count(p => p.SectionIndex == page.SectionIndex && !p.IsBlank), page.SectionIndex + 1, page.Section.PageFormat) { StyleText = tag => _styleTexts.Find(index, tag) };
        // ヘッダーとフッターの図は、合わせて 1 つの重なりの順に並ぶ
        List<Frame> frames = [.. _headers.Frames(page, fields)];
        Frame.DrawFigures(dc, frames.SelectMany(f => f.Behind));
        foreach (var item in frames.SelectMany(f => f.Items)) item.Draw(dc);
        Frame.DrawFigures(dc, frames.SelectMany(f => f.Front));
        PageBorders.Draw(dc, page, _document.Colors, front: false);
        page.DrawText(dc);
        PageBorders.Draw(dc, page, _document.Colors, front: true);
    }
}
