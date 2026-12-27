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

    private Frame Create(string part, SectionFormat section, bool isEven, double y, (double Top, double Bottom) body, FieldValues fields, List<Exclusion>? exclusions)
    {
        var (left, right) = Sides(section, isEven);
        var margin = new Rect(left, body.Top, right - left, Math.Max(1, body.Bottom - body.Top));
        var geometry = new FlowGeometry(new Rect(0, 0, section.PageWidth, section.PageHeight), margin, margin) { IsEvenPage = isEven, SetMargins = Margins(section) };
        return FrameLayout.Create(document, Blocks(part), right - left, geometry: geometry, fields: fields, x: left, y: y, exclusions: exclusions, linePitch: section.LinePitch);
    }

    public static (double Top, double Bottom) Margins(SectionFormat section) => (Math.Abs(section.Top), section.PageHeight - Math.Abs(section.Bottom));

    private (double Height, List<Exclusion> Exclusions) MeasureHeader(string part, SectionFormat section, bool isEven)
    {
        if (_sizes.TryGetValue((part, section, isEven), out var known)) return known;
        var exclusions = new List<Exclusion>();
        var height = Create(part, section, isEven, section.HeaderDistance, Margins(section), FieldValues.Default, exclusions).Height;
        return _sizes[(part, section, isEven)] = (height, exclusions);
    }

    private (double Height, List<Exclusion> Exclusions) MeasureFooter(string part, SectionFormat section, bool isEven)
    {
        if (_sizes.TryGetValue((part, section, isEven), out var known)) return known;
        // フッターの図は、本文の下端（フッターの高さで決まる）を基準にできるので、落ち着くまで繰り返す
        List<Exclusion> exclusions = [];
        double height = 0, end = section.PageHeight - section.FooterDistance;
        var (top, bottom) = Margins(section);
        for (var i = 0; i < 5; i++)
        {
            exclusions = [];
            var next = Create(part, section, isEven, end - height, (top, section.Bottom < 0 || i == 0 ? bottom : Math.Min(bottom, end - height)), FieldValues.Default, exclusions).Height;
            if (Math.Abs(next - height) < 0.1) break;
            height = next;
        }
        return _sizes[(part, section, isEven)] = (height, exclusions);
    }

    /// <summary>本文の上端と下端。背の高いヘッダー・フッターは、本文を押しのける。</summary>
    public (double Top, double Bottom, IReadOnlyList<Exclusion> Exclusions) BodyRange(SectionFormat section, bool isFirst, bool isEven)
    {
        var (top, bottom) = Margins(section);
        IReadOnlyList<Exclusion> exclusions = [];
        // 余白が負の値なら、押しのけない指定
        if (PartFor(section, "header", isFirst, isEven) is { } header)
        {
            var (height, areas) = MeasureHeader(header, section, isEven);
            exclusions = areas;
            if (section.Top >= 0) top = Math.Max(top, section.HeaderDistance + height);
        }
        if (PartFor(section, "footer", isFirst, isEven) is { } footer)
        {
            var (height, areas) = MeasureFooter(footer, section, isEven);
            exclusions = [.. exclusions, .. areas];
            if (section.Bottom >= 0) bottom = Math.Min(bottom, section.PageHeight - section.FooterDistance - height);
        }
        if (bottom - top >= 20) return (top, bottom, exclusions);
        (top, bottom) = Margins(section);
        return (top, Math.Max(top + 20, bottom), exclusions);
    }

    /// <summary>このページのヘッダーとフッター。</summary>
    public IEnumerable<Frame> Frames(Page page, FieldValues fields)
    {
        var section = page.Section;
        var isFirst = page.IndexInSection == 0;
        var body = (page.Body.Top, page.Body.Bottom);
        if (PartFor(section, "header", isFirst, page.IsEven) is { } header) yield return Create(header, section, page.IsEven, section.HeaderDistance, body, fields, null);
        if (PartFor(section, "footer", isFirst, page.IsEven) is { } footer) yield return Create(footer, section, page.IsEven, section.PageHeight - section.FooterDistance - MeasureFooter(footer, section, page.IsEven).Height, body, fields, null);
    }

    /// <summary>番号を本文の順に付けるため、本文を読んだ後に、全部のヘッダー・フッターを読んでおく。</summary>
    public void Preload(IEnumerable<Section> sections)
    {
        foreach (var id in sections.SelectMany(s => s.Format.Parts.Values).Distinct())
            if (document.MainScope.PartOf(id) is { } part) Blocks(part);
    }
}
