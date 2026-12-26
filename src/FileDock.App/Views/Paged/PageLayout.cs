using System.Windows;

namespace FileDock.App.Views.Paged;

/// <summary>ページの大きさの決め方。</summary>
internal enum PageZoomMode
{
    /// <summary>幅に合わせる。ただし、広い表示では大きくしすぎない（横長はページ全体が入る大きさ、縦長はそれか 125% の大きい方まで）。</summary>
    Auto,
    /// <summary>幅いっぱい。</summary>
    FitWidth,
    /// <summary>1 ページ全体が入る大きさ。1 ページずつ送る。</summary>
    FitPage,
    /// <summary>倍率を指定。</summary>
    Fixed,
}

/// <summary>ページを縦に並べたときの位置（DIP）。計算だけで、画面の部品には触らない。</summary>
internal sealed class PageLayout
{
    /// <summary>Auto で、ページ全体が入らなくても広げる上限の倍率（A4 で約 990 DIP）。</summary>
    internal const double AutoMaxScale = 1.25;
    internal const double MinScale = 0.05;
    internal const double MaxScale = 8;

    public static PageLayout Empty { get; } = new([], [], 0, 0, false);

    private PageLayout(Rect[] pages, double[] stops, double width, double height, bool snapsToPage)
    {
        Pages = pages;
        Stops = stops;
        Width = width;
        Height = height;
        SnapsToPage = snapsToPage;
    }

    public Rect[] Pages { get; }

    /// <summary>そのページを上端に出すスクロール位置。</summary>
    public double[] Stops { get; }

    public double Width { get; }
    public double Height { get; }

    /// <summary>1 画面に 1 ページずつ置いた（ホイール 1 段で 1 ページ送る）。</summary>
    public bool SnapsToPage { get; }

    /// <param name="label">ページの下に置く番号の高さ（一覧用。無ければ 0）。</param>
    public static PageLayout Compute(IReadOnlyList<(double Width, double Height)> sizes, PageZoomMode mode, double zoom,
        double viewportWidth, double viewportHeight, double margin = 10, double gap = 10, double label = 0)
    {
        if (sizes.Count == 0 || viewportWidth <= 0 || viewportHeight <= 0) return Empty;
        var availableWidth = Math.Max(24, viewportWidth - margin * 2);
        var availableHeight = Math.Max(24, viewportHeight - margin * 2);

        var pages = new Rect[sizes.Count];
        var maxWidth = 0.0;
        var allFit = true;
        for (var i = 0; i < sizes.Count; i++)
        {
            var (w, h) = (Math.Max(1, sizes[i].Width), Math.Max(1, sizes[i].Height));
            var fitWidth = availableWidth / w;
            var fitHeight = availableHeight / h;
            var scale = mode switch
            {
                PageZoomMode.FitWidth => fitWidth,
                PageZoomMode.FitPage => Math.Min(fitWidth, fitHeight),
                PageZoomMode.Fixed => zoom,
                // 横長（スライドなど）は全体が見える方がよい。縦長は、読める大きさまで広げて続けて送る
                _ => Math.Min(fitWidth, w > h ? fitHeight : Math.Max(fitHeight, AutoMaxScale)),
            };
            scale = Math.Clamp(scale, MinScale, MaxScale);
            var size = new Size(Math.Max(1, Math.Round(w * scale)), Math.Max(1, Math.Round(h * scale)));
            pages[i] = new Rect(size);
            maxWidth = Math.Max(maxWidth, size.Width);
            // 1 ページが画面のほとんどを占め、かつ全体が入るなら、1 ページずつ送る方が見やすい（大きな表示でのスライド）
            if (size.Height > availableHeight + 1 || size.Height < availableHeight * 0.8) allFit = false;
        }
        var snaps = mode == PageZoomMode.FitPage || (mode == PageZoomMode.Auto && allFit);

        var width = Math.Max(viewportWidth, maxWidth + margin * 2);
        var stops = new double[pages.Length];
        double height;
        if (snaps)
        {
            var y = 0.0;
            for (var i = 0; i < pages.Length; i++)
            {
                var band = Math.Max(viewportHeight, pages[i].Height + margin * 2);
                stops[i] = y;
                pages[i].Location = new Point(Math.Round((width - pages[i].Width) / 2), Math.Round(y + (band - pages[i].Height) / 2));
                y += band;
            }
            height = y;
        }
        else
        {
            var y = margin;
            for (var i = 0; i < pages.Length; i++)
            {
                stops[i] = Math.Max(0, y - Math.Min(margin, gap));
                pages[i].Location = new Point(Math.Round((width - pages[i].Width) / 2), y);
                y += pages[i].Height + label + gap;
            }
            height = y - gap + margin;
            // 全体が画面より低ければ縦の中央へ（1 枚だけの図など。一覧は上から並べる）
            if (label == 0 && height < viewportHeight)
            {
                var shift = Math.Floor((viewportHeight - height) / 2);
                for (var i = 0; i < pages.Length; i++) pages[i].Y += shift;
                height = viewportHeight;
            }
        }
        return new PageLayout(pages, stops, width, height, snaps);
    }

    /// <summary>縦の範囲に掛かるページ。無ければ (0, -1)。</summary>
    public (int First, int Last) Range(double top, double bottom)
    {
        if (Pages.Length == 0) return (0, -1);
        // 上端が bottom より上にある最後のページと、下端が top より下にある最初のページを二分探索で
        int lo = 0, hi = Pages.Length - 1, first = Pages.Length;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (Pages[mid].Bottom >= top)
            {
                first = mid;
                hi = mid - 1;
            }
            else lo = mid + 1;
        }
        if (first == Pages.Length) return (Pages.Length - 1, Pages.Length - 1);
        var last = first;
        while (last + 1 < Pages.Length && Pages[last + 1].Top <= bottom) last++;
        return (first, last);
    }

    /// <summary>
    /// 今のページ: 画面の上から 1/3 の線（小さなページが並ぶときは、いちばん上のページの半分の線）に掛かるページ。
    /// いちばん下まで送ったら最後のページ。
    /// </summary>
    public int CurrentPage(double offset, double viewportHeight)
    {
        if (Pages.Length == 0 || offset <= 0) return 0;
        if (Height > viewportHeight && offset >= Height - viewportHeight - 1) return Pages.Length - 1;
        var top = Range(offset, offset).First;
        var line = offset + Math.Min(viewportHeight / 3, Pages[top].Height / 2);
        var first = Range(line, line).First;
        // ページの間の余白に線があるときは、上のページのまま
        return first > 0 && Pages[first].Top > line ? first - 1 : first;
    }
}
