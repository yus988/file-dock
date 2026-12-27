using System.Windows;
using FileDock.Office.Words.Formats;
using FileDock.Office.Words.Reading;

namespace FileDock.Office.Words.Layout;

/// <summary>ヘッダー・フッター。本文の範囲を決めるために高さを先に測り、中身はページ番号が決まってから組む。</summary>
internal sealed class HeaderFooter(WordDocument document)
{
    private readonly Dictionary<string, IReadOnlyList<Block>> _blocks = [];
    private readonly Dictionary<(string Part, SectionFormat Section, bool Even), (double Height, List<Exclusion> Exclusions)> _sizes = [];

    /// <summary>この種類のページで使うヘッダー（kind = "header"）・フッター（"footer"）の部品。無ければ null。</summary>
    private string? PartFor(SectionFormat section, string kind, bool isFirst, bool isEven)
    {
        var type = isFirst && section.TitlePage ? "first" : isEven && document.EvenAndOddHeaders ? "even" : "default";
        return section.Parts.TryGetValue($"{kind}-{type}", out var id) ? document.MainScope.PartOf(id) : null;
    }

    private IReadOnlyList<Block> Blocks(string part)
    {
        if (_blocks.TryGetValue(part, out var known)) return known;
        var root = document.LoadPart(part);
        return _blocks[part] = root is null ? [] : new BodyReader(document, document.Scope(part)).ReadBlocks(root, BlockContext.Body);
    }

    /// <summary>左右の余白（とじしろ・見開きの入れ替えを含む）を除いた、横の範囲。</summary>
    public (double Left, double Right) Sides(SectionFormat section, bool isEven)
    {
        double left = section.Left, right = section.Right;
        if (document.MirrorMargins && isEven) (left, right) = (right, left + section.Gutter);
        else left += section.Gutter;
        return (left, Math.Max(left + 10, section.PageWidth - right));
    }

    private Frame Create(string part, SectionFormat section, string kind, bool isEven, double y, FieldValues fields, List<Exclusion>? exclusions)
    {
        var (left, right) = Sides(section, isEven);
        var margin = new Rect(left, Math.Abs(section.Top), right - left, Math.Max(1, section.PageHeight - Math.Abs(section.Top) - Math.Abs(section.Bottom)));
        var geometry = new FlowGeometry(new Rect(0, 0, section.PageWidth, section.PageHeight), margin, margin) { IsEvenPage = isEven };
        return FrameLayout.Create(document, Blocks(part), right - left, geometry: geometry, fields: fields, x: left, y: y, exclusions: exclusions, linePitch: section.LinePitch);
    }

    private (double Height, List<Exclusion> Exclusions) Measure(string part, SectionFormat section, string kind, bool isEven)
    {
        if (_sizes.TryGetValue((part, section, isEven), out var known)) return known;
        var exclusions = new List<Exclusion>();
        var height = Create(part, section, kind, isEven, section.HeaderDistance, FieldValues.Default, exclusions).Height;
        return _sizes[(part, section, isEven)] = (height, exclusions);
    }

    /// <summary>本文の上端と下端。背の高いヘッダー・フッターは、本文を押しのける。</summary>
    public (double Top, double Bottom, IReadOnlyList<Exclusion> Exclusions) BodyRange(SectionFormat section, bool isFirst, bool isEven)
    {
        double top = Math.Abs(section.Top), bottom = section.PageHeight - Math.Abs(section.Bottom);
        IReadOnlyList<Exclusion> exclusions = [];
        // 余白が負の値なら、押しのけない指定
        if (PartFor(section, "header", isFirst, isEven) is { } header)
        {
            var (height, areas) = Measure(header, section, "header", isEven);
            exclusions = areas;
            if (section.Top >= 0) top = Math.Max(top, section.HeaderDistance + height);
        }
        if (section.Bottom >= 0 && PartFor(section, "footer", isFirst, isEven) is { } footer) bottom = Math.Min(bottom, section.PageHeight - section.FooterDistance - Measure(footer, section, "footer", isEven).Height);
        return bottom - top < 20 ? (Math.Abs(section.Top), Math.Max(Math.Abs(section.Top) + 20, section.PageHeight - Math.Abs(section.Bottom)), exclusions) : (top, bottom, exclusions);
    }

    /// <summary>このページのヘッダーとフッター。</summary>
    public IEnumerable<Frame> Frames(Page page, FieldValues fields)
    {
        var section = page.Section;
        var isFirst = page.IndexInSection == 0;
        if (PartFor(section, "header", isFirst, page.IsEven) is { } header) yield return Create(header, section, "header", page.IsEven, section.HeaderDistance, fields, null);
        if (PartFor(section, "footer", isFirst, page.IsEven) is not { } footer) yield break;
        var height = Measure(footer, section, "footer", page.IsEven).Height;
        yield return Create(footer, section, "footer", page.IsEven, section.PageHeight - section.FooterDistance - height, fields, null);
    }

    /// <summary>番号を本文の順に付けるため、本文を読んだ後に、全部のヘッダー・フッターを読んでおく。</summary>
    public void Preload(IEnumerable<Section> sections)
    {
        foreach (var id in sections.SelectMany(s => s.Format.Parts.Values).Distinct())
            if (document.MainScope.PartOf(id) is { } part) Blocks(part);
    }
}
