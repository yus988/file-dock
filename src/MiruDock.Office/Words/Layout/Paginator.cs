using System.Windows;
using System.Windows.Media;
using MiruDock.Office.Words.Formats;
using MiruDock.Office.Words.Reading;

namespace MiruDock.Office.Words.Layout;

/// <summary>
/// 本文をページに割る。段が一杯になったら次の段・次のページへ進み、次の段落と離せない段落・後から来た図の回り込みでは、控えておいた状態に戻ってやり直す。
/// </summary>
internal sealed class Paginator(WordDocument document, HeaderFooter headers, NoteStore notes, int pageCount)
{
    // 図の回り込みでページの頭からやり直す回数の上限（1 ページあたり）
    private const int MaxRestarts = 24;

    private readonly List<Page> _pages = [];
    private readonly Dictionary<int, List<Exclusion>> _known = [];
    private Section _section = null!;
    private int _sectionIndex;
    private int _pageInSection;
    private Flow _flow = null!;
    private List<(double X, double Width)> _columns = [];
    private int _column;
    private ColumnNotes _notes = null!;

    // いまの段組みの始まり（同じページで段組みが替わることがある）と、これまでの段の中でいちばん下まで行った段の終わり
    private double _pageTop;
    private double _regionTop;
    private double _regionBottom;
    private Flow.State _deepest;

    /// <summary>段の高さを揃えるときの、仮の下端。</summary>
    private double? _limit;

    private Snapshot? _pageStart;

    /// <summary>上限（OfficePages.MaxPages）を越えて、続きを組むのをやめた。</summary>
    public bool IsTruncated { get; private set; }

    /// <summary>途中の状態の控え。</summary>
    private sealed record Snapshot(Cursor Cursor, int Pages, int Items, int Behind, int Front, int RotatedItems, int Exclusions, Flow.State Flow, int Column, ColumnNotes Notes, double RegionTop, double RegionBottom, Flow.State Deepest,
        double X, double Width, double Top, double Bottom);

    public List<Page> Run(IReadOnlyList<Section> sections)
    {
        for (_sectionIndex = 0; _sectionIndex < sections.Count && !IsTruncated; _sectionIndex++)
        {
            _section = sections[_sectionIndex];
            var format = _section.Format;
            var continues = _pages.Count > 0 && format.Type == "continuous" && _pages[^1].Section is var previous && previous.PageWidth == format.PageWidth && previous.PageHeight == format.PageHeight && previous.Vertical == format.Vertical;
            if (continues)
            {
                StartRegion();
            }
            else
            {
                _pageInSection = 0;
                // 前のセクションの最後の段落の後ろの空きは、ページが替わっても、次の段落の前の空きから引かれる
                var covered = _deepest.Covered;
                NewPage(keepsSpace: true);
                _flow.Current.Covered = covered;
            }
            var balances = _columns.Count > 1 && _sectionIndex + 1 < sections.Count && sections[_sectionIndex + 1].Format.Type == "continuous";
            var regionStart = Take(Cursor.Start);
            _pageStart = regionStart;
            Fill(Cursor.Start);
            if (balances && !IsTruncated) Balance(regionStart);
            FinishColumn();
        }
        FinishPage();
        return _pages;
    }

    // ---- 段とページ ----

    private void NewPage(bool keepsSpace)
    {
        if (_pages.Count > 0) FinishPage();
        if (_pages.Count >= OfficePages.MaxPages)
        {
            IsTruncated = true;
            return;
        }
        var format = _section.Format;
        var number = _pageInSection == 0 && format.PageStart is { } start ? start : _pages.Count > 0 ? _pages[^1].Number + 1 : 1;
        // 奇数・偶数のページから始めるセクションは、番号を 1 つ飛ばす
        if (_pageInSection == 0 && (format.Type == "oddPage" && number % 2 == 0 || format.Type == "evenPage" && number % 2 != 0)) number++;
        var isEven = number % 2 == 0;
        // 表・裏が決まっている文書で、同じ側のページが続くときは、間に白紙が入る
        if (_pageInSection == 0 && _pages.Count > 0 && _pages[^1].IsEven == isEven && (document.EvenAndOddHeaders || format.Type is "oddPage" or "evenPage"))
            _pages.Add(new Page(_pages[^1].Section, _pages[^1].SectionIndex, number - 1) { IsBlank = true });
        var (top, bottom, exclusions) = headers.BodyRange(format, _pageInSection == 0, isEven);
        var (left, right) = headers.Sides(format, isEven);
        var page = new Page(format, _sectionIndex, number) { IndexInSection = _pageInSection, Body = Rects.Of(left, top, right - left, bottom - top), Rotated = format.Vertical ? new Frame() : null };
        _pages.Add(page);
        _pageInSection++;

        // 縦書きは、紙を左に 90 度倒した形で組む: 行の横が紙の縦、行の縦が紙の右から左
        var body = format.Vertical ? ToLines(page.Body, format) : page.Body;
        _flow = new Flow(document, page.Text)
        {
            Geometry = Geometry(page, page.Body), LinePitch = format.LinePitch, CharacterSpace = format.CharacterSpace, IsVertical = format.Vertical, FigureTarget = page.Frame,
            ToLines = format.Vertical ? r => ToLines(r, format) : null, Fields = Fields(page),
        };
        _flow.Exclusions.AddRange(format.Vertical ? exclusions.Select(e => e with { Bounds = ToLines(e.Bounds, format) }) : exclusions);
        if (_known.TryGetValue(_pages.Count - 1, out var known)) _flow.Exclusions.AddRange(known);
        _columns = [.. format.ColumnRects(body.Width).Select(c => (body.X + c.X, c.Width))];
        (_pageTop, _regionTop, _regionBottom, _deepest) = (body.Top, body.Top, body.Bottom, new Flow.State { Y = body.Top });
        StartColumn(0, keepsSpace);
    }

    private static Rect ToLines(Rect r, SectionFormat format) => new(r.Y, format.PageWidth - r.Right, r.Height, r.Width);

    private FlowGeometry Geometry(Page page, Rect column)
    {
        var format = page.Section;
        // 縦の「余白」の基準は、ヘッダー・フッターに押された後の本文の範囲
        return new FlowGeometry(Rects.Of(0, 0, format.PageWidth, format.PageHeight), page.Body, column) { IsEvenPage = page.IsEven, SetMargins = HeaderFooter.Margins(format) };
    }

    private FieldValues Fields(Page page) => new(page.Number, pageCount, _section.Format.PageStart is null ? pageCount : page.IndexInSection + 1, page.SectionIndex + 1, page.Section.PageFormat);

    private void StartColumn(int column, bool keepsSpace)
    {
        _column = column;
        var (x, width) = _columns[column];
        _notes = new ColumnNotes(notes, width);
        _flow.Notes = _notes;
        _flow.IsPageTop = _regionTop <= _pageTop + 0.5;
        _flow.StartColumn(x, width, _regionTop, _limit ?? _regionBottom, keepsSpace);
        if (!_section.Format.Vertical) _flow.Geometry = Geometry(_pages[^1], Rects.Of(x, _pages[^1].Body.Y, width, _pages[^1].Body.Height));
    }

    /// <summary>同じページの途中から、新しい段組みを始める。</summary>
    private void StartRegion()
    {
        var format = _section.Format;
        // 前の段組みの脚注は、ページの下に残る
        _regionTop = _deepest.Y + _deepest.After;
        var page = _pages[^1];
        var body = format.Vertical ? ToLines(page.Body, format) : page.Body;
        _columns = [.. format.ColumnRects(body.Width).Select(c => (body.X + c.X, c.Width))];
        (_flow.LinePitch, _flow.CharacterSpace) = (format.LinePitch, format.CharacterSpace);
        StartColumn(0, keepsSpace: true);
        _flow.Current.Covered = _deepest.Covered;
        _deepest = new Flow.State { Y = _regionTop };
    }

    /// <summary>いまの段を終える（脚注を下に置き、いちばん下の位置を覚える）。</summary>
    private void FinishColumn()
    {
        if (_flow.EndOfContent >= _deepest.Y + _deepest.After) _deepest = _flow.Current;
        if (_notes.Ids.Count == 0) return;
        _notes.Place(_pages[^1].Text, _flow.X, _regionBottom);
        _regionBottom -= _notes.Height;
        _notes = new ColumnNotes(notes, _flow.Width);
        _flow.Notes = _notes;
    }

    /// <summary>次の段（無ければ次のページ）へ。段の高さを揃えている途中で、段が尽きたら false。</summary>
    private bool NextColumn(bool isSectionStart)
    {
        if (_column + 1 < _columns.Count)
        {
            var bottom = _regionBottom;
            FinishColumn();
            _regionBottom = bottom; // 脚注は段ごとに置くので、隣の段の下端は変わらない
            StartColumn(_column + 1, keepsSpace: false);
            return true;
        }
        if (_limit is not null) return false;
        FinishColumn();
        // セクションの最初の段落は、次のページに送っても、前の空きを残す
        NewPage(keepsSpace: isSectionStart);
        return true;
    }

    private void FinishPage()
    {
        var page = _pages[^1];
        var format = page.Section;
        AddSeparators(page);
        if (format.VerticalAlignment is "center" or "bottom" && !format.Vertical)
        {
            var slack = page.Body.Bottom - _deepest.Y;
            if (slack > 0) page.Shift = format.VerticalAlignment == "center" ? slack / 2 : slack;
        }
    }

    private void AddSeparators(Page page)
    {
        if (!_section.Format.ColumnSeparator || _columns.Count < 2 || _pages.Count == 0) return;
        double top = _regionTop, bottom = Math.Max(_deepest.Y, _flow.Current.Y);
        if (bottom - top < 1) return;
        for (var i = 0; i + 1 < _columns.Count; i++)
        {
            var x = (_columns[i].X + _columns[i].Width + _columns[i + 1].X) / 2;
            page.Text.Items.Add(new DrawnItem(top, bottom, dc => dc.DrawRectangle(Brushes.Black, null, Rects.Of(x - 0.33, top, 0.67, bottom - top))));
        }
    }

    // ---- 控えと、やり直し ----

    private Snapshot Take(Cursor cursor)
    {
        var page = _pages[^1];
        return new Snapshot(cursor, _pages.Count, page.Frame.Items.Count, page.Frame.Behind.Count, page.Frame.Front.Count, page.Rotated?.Items.Count ?? 0, _flow.Exclusions.Count, _flow.Current, _column, _notes.Copy(), _regionTop, _regionBottom, _deepest,
            _flow.X, _flow.Width, _flow.Top, _flow.Bottom);
    }

    private void Restore(Snapshot s)
    {
        // 控えは、いつも「いまのページ」のもの（ページを替えたら取り直す）
        var page = _pages[^1];
        Trim(page.Frame.Items, s.Items);
        Trim(page.Frame.Behind, s.Behind);
        Trim(page.Frame.Front, s.Front);
        if (page.Rotated is not null) Trim(page.Rotated.Items, s.RotatedItems);
        Trim(_flow.Exclusions, s.Exclusions);
        (_column, _notes, _regionTop, _regionBottom, _deepest) = (s.Column, s.Notes.Copy(), s.RegionTop, s.RegionBottom, s.Deepest);
        _flow.Notes = _notes;
        (_flow.X, _flow.Width, _flow.Top, _flow.Bottom) = (s.X, s.Width, s.Top, _limit ?? s.Bottom);
        _flow.Current = s.Flow;

        static void Trim<T>(List<T> list, int count) => list.RemoveRange(count, list.Count - count);
    }

    /// <summary>blocks を cursor から最後まで置く。段の高さを揃えている途中で、入りきらなければ false。</summary>
    private bool Fill(Cursor cursor)
    {
        var blocks = _section.Blocks;
        var restarts = 0;
        Snapshot? chain = null; // 「次の段落と離さない」が続いている始まり
        while (cursor.Block < blocks.Count && !IsTruncated)
        {
            document.Cancellation.ThrowIfCancellationRequested();
            var before = Take(cursor);
            var keeps = cursor.IsFresh && blocks[cursor.Block] is ParagraphBlock { Format.KeepNext: true };
            if (keeps && chain is null && !_flow.IsForced) chain = before;
            var outcome = _flow.Place(blocks, cursor, out var next);
            var page = _pages.Count - 1;
            if (_flow.Overlap is { } overlap && _pageStart is not null && restarts < MaxRestarts)
            {
                // 先に置いた文字の上に図が来た: その図を知らせた状態で、ページの頭からやり直す
                restarts++;
                if (!_known.TryGetValue(page, out var list)) _known[page] = list = [];
                list.Add(overlap);
                Restore(_pageStart);
                _flow.Exclusions.Add(overlap);
                _pageStart = Take(_pageStart.Cursor);
                (cursor, chain) = (_pageStart.Cursor, null);
                continue;
            }
            if (outcome == FlowOutcome.Done)
            {
                if (!keeps) chain = null;
                cursor = next;
                continue;
            }
            if (outcome is FlowOutcome.Full or FlowOutcome.NeedsPage && next == cursor)
            {
                // 1 行も入らなかった。離せない段落が前に続いていれば、そこから次の段へ送る
                var from = outcome == FlowOutcome.Full && chain is not null ? chain : before;
                Restore(from);
                next = from.Cursor;
            }
            chain = null;
            var pages = _pages.Count;
            if (outcome is FlowOutcome.PageBreak or FlowOutcome.NeedsPage)
            {
                if (_limit is not null) return false;
                FinishColumn();
                NewPage(keepsSpace: false);
            }
            else if (!NextColumn(next == Cursor.Start))
            {
                return false;
            }
            cursor = next;
            if (_pages.Count == pages) continue;
            restarts = 0;
            if (!IsTruncated) _pageStart = Take(cursor);
        }
        return true;
    }

    /// <summary>続けて別の段組みが始まるとき、最後のページの段の高さを揃える。</summary>
    private void Balance(Snapshot regionStart)
    {
        var start = _pageStart is { } s && s.Pages > regionStart.Pages ? s : regionStart;
        if (start.Pages != _pages.Count) return;
        _pageStart = start;
        double low = start.RegionTop + 1, high = _regionBottom, best = high;
        for (var i = 0; i < 12 && high - low > 1; i++)
        {
            _limit = (low + high) / 2;
            Restore(start);
            if (Fill(start.Cursor)) high = best = _limit.Value;
            else low = _limit.Value;
        }
        _limit = best;
        Restore(start);
        var fits = Fill(start.Cursor);
        _limit = null;
        if (fits) return;
        Restore(start);
        Fill(start.Cursor);
    }
}
