using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Services;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの PDF（DESIGN 4.14）: ページを縦に並べてスクロール表示。パネル幅に合わせ、見えているページとその前後だけを描く
/// （離れたページの画像は捨てる）。先頭 50 ページまで。
/// </summary>
public partial class PreviewPanel
{
    private const double PdfPageGap = 10;
    private const int PdfKeepDistance = 3;

    private DispatcherTimer _pdfTimer = null!;
    private PdfPreviewDocument? _pdf;
    private int _pdfGeneration;
    private CancellationToken _pdfToken;
    private readonly List<PdfPageSlot> _pdfSlots = [];
    private bool _pdfRendering;
    // ウィンドウの枠のドラッグ中に控えた並べ直し・描き直し（終わってから 1 回だけ）
    private bool _pdfLayoutPending;
    private bool _pdfRenderPending;

    /// <summary>1 ページ分の枠と、描いた幅（物理ピクセル。0 = 未描画）。</summary>
    private sealed class PdfPageSlot(Border frame, Image image, double aspect)
    {
        public Border Frame { get; } = frame;
        public Image Image { get; } = image;
        public double Aspect { get; } = aspect; // 高さ / 幅
        public int RenderedWidth { get; set; }
        public bool Failed { get; set; }
    }

    /// <summary>描き終えたページ数（キャプチャ・確認用）。</summary>
    internal int RenderedPdfPages => _pdfSlots.Count(s => s.RenderedWidth > 0);

    private void InitializePdf()
    {
        _pdfTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(80) };
        _pdfTimer.Tick += (_, _) =>
        {
            _pdfTimer.Stop();
            if (InteractiveResize.IsActive) _pdfRenderPending = true;
            else _ = RenderVisiblePdfPagesAsync();
        };
        // ページ幅はスクロールバーの有無に左右されない幅（ActualWidth − スクロールバーの幅）から決める。
        // ビューポート幅に合わせると、ページの高さがパネルの高さに近いときにスクロールバーの出し入れと幅の変更が止まらなくなる
        // ウィンドウの枠のドラッグ中は全ページの枠を並べ直さず、終わってから 1 回だけ（ApplyDeferredPdfResize）
        PdfScroll.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            if (InteractiveResize.IsActive) _pdfLayoutPending = true;
            else LayoutPdfPages();
        };
        PdfScroll.ScrollChanged += (_, _) =>
        {
            if (_pdf is not null) _pdfTimer.Start();
        };
    }

    private async Task ShowPdfAsync(string path, int gen, CancellationToken ct)
    {
        PdfPreviewDocument doc;
        try
        {
            doc = await Task.Run(() => PdfPreviewDocument.OpenAsync(path, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (PdfOpenException ex)
        {
            if (!IsCurrent(gen)) return;
            AppLog.Info($"PDF のプレビュー: {path}: {ex.InnerException?.Message ?? ex.Message}");
            ShowPlaceholder(ex.Message);
            return;
        }
        if (!IsCurrent(gen))
        {
            doc.Dispose();
            return;
        }
        _pdf = doc;
        _pdfGeneration = gen;
        _pdfToken = ct;
        if (doc.PageSizes.Count == 0)
        {
            ClearPdf();
            ShowPlaceholder(NoPreviewText);
            return;
        }
        foreach (var (w, h) in doc.PageSizes)
        {
            var image = new Image { Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            // ページの地は紙の白のまま（テーマで変えない）。枠だけテーマの色
            var frame = new Border
            {
                Background = Brushes.White,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, PdfPageGap),
                Child = image,
            };
            frame.SetResourceReference(Border.BorderBrushProperty, "PdfPageBorderBrush");
            _pdfSlots.Add(new PdfPageSlot(frame, image, h / w));
            PdfPages.Children.Add(frame);
        }
        if (doc.PageCount > doc.PageSizes.Count)
        {
            var note = new TextBlock
            {
                Text = $"先頭の {doc.PageSizes.Count} ページを表示（全 {doc.PageCount:N0} ページ）",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
            PdfPages.Children.Add(note);
        }
        PdfScroll.ScrollToTop();
        PdfScroll.Visibility = Visibility.Visible;
        ContentHost.Visibility = Visibility.Collapsed;
        LayoutPdfPages();
        _pdfTimer.Start();
    }

    private void ApplyDeferredPdfResize()
    {
        if (_pdfLayoutPending)
        {
            _pdfLayoutPending = false;
            LayoutPdfPages();
        }
        if (_pdfRenderPending)
        {
            _pdfRenderPending = false;
            if (_pdf is not null) _ = RenderVisiblePdfPagesAsync();
        }
    }

    /// <summary>ページの枠の大きさをパネル幅に合わせる（描いた画像は幅が大きく変わったら描き直す）。</summary>
    private void LayoutPdfPages()
    {
        var width = PageWidth();
        if (width <= 0) return;
        foreach (var slot in _pdfSlots)
        {
            slot.Frame.Width = width;
            slot.Frame.Height = Math.Round((width - 2) * slot.Aspect) + 2;
        }
    }

    private double PageWidth()
    {
        var width = PdfScroll.ActualWidth - SystemParameters.VerticalScrollBarWidth;
        return Math.Floor(width - PdfPages.Margin.Left - PdfPages.Margin.Right);
    }

    private async Task RenderVisiblePdfPagesAsync()
    {
        if (_pdfRendering || _pdf is not { } doc || _pdfSlots.Count == 0) return;
        var gen = _pdfGeneration;
        var ct = _pdfToken;
        _pdfRendering = true;
        try
        {
            var pixelWidth = PdfPixelWidth();
            if (pixelWidth <= 0) return;
            var (first, last) = PdfRenderRange();

            // 離れたページの画像は捨てる（メモリを抑える）
            for (var i = 0; i < _pdfSlots.Count; i++)
            {
                if (i >= first - PdfKeepDistance && i <= last + PdfKeepDistance) continue;
                _pdfSlots[i].Image.Source = null;
                _pdfSlots[i].RenderedWidth = 0;
            }
            for (var i = first; i <= last; i++)
            {
                var slot = _pdfSlots[i];
                if (!NeedsRender(slot, pixelWidth)) continue;
                BitmapSource? bitmap = await doc.RenderPageAsync(i, pixelWidth, ct);
                if (gen != _generation || !ReferenceEquals(doc, _pdf)) return;
                if (bitmap is null)
                {
                    slot.Failed = true;
                    continue;
                }
                slot.Image.Source = bitmap;
                slot.RenderedWidth = pixelWidth;
            }
        }
        finally
        {
            _pdfRendering = false;
            // 描いている間にスクロール・幅・文書が変わっていれば、もう一度
            if (_pdf is not null && PdfNeedsRender()) _pdfTimer.Start();
        }
    }

    private static bool NeedsRender(PdfPageSlot slot, int pixelWidth) =>
        !slot.Failed && (slot.RenderedWidth <= 0 || Math.Abs(slot.RenderedWidth - pixelWidth) >= pixelWidth * 0.1);

    private bool PdfNeedsRender()
    {
        var pixelWidth = PdfPixelWidth();
        if (pixelWidth <= 0 || _pdfSlots.Count == 0) return false;
        var (first, last) = PdfRenderRange();
        for (var i = first; i <= last; i++)
        {
            if (NeedsRender(_pdfSlots[i], pixelWidth)) return true;
        }
        return false;
    }

    private int PdfPixelWidth()
    {
        var width = PageWidth();
        return width <= 2 ? 0 : (int)Math.Ceiling((width - 2) * VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    /// <summary>描く範囲（見えているページとその前後 1 ページ）。</summary>
    private (int First, int Last) PdfRenderRange()
    {
        var (first, last) = VisiblePdfRange();
        return (Math.Max(0, first - 1), Math.Min(_pdfSlots.Count - 1, last + 1));
    }

    /// <summary>見えているページの範囲（枠の高さの累計とスクロール位置から）。</summary>
    private (int First, int Last) VisiblePdfRange()
    {
        var top = PdfScroll.VerticalOffset;
        var bottom = top + Math.Max(PdfScroll.ViewportHeight, 1);
        var y = PdfPages.Margin.Top;
        var first = -1;
        var last = 0;
        for (var i = 0; i < _pdfSlots.Count; i++)
        {
            var h = double.IsNaN(_pdfSlots[i].Frame.Height) ? 0 : _pdfSlots[i].Frame.Height;
            var pageTop = y;
            var pageBottom = y + h;
            y = pageBottom + PdfPageGap;
            if (pageBottom < top) continue;
            if (pageTop > bottom) break;
            if (first < 0) first = i;
            last = i;
        }
        return first < 0 ? (0, 0) : (first, last);
    }

    /// <summary>キャプチャ用: スクロール位置を比（0〜1）で移す。</summary>
    internal void ScrollPdfForCapture(double fraction) => PdfScroll.ScrollToVerticalOffset(PdfScroll.ScrollableHeight * Math.Clamp(fraction, 0, 1));

    private void ClearPdf()
    {
        _pdfTimer?.Stop();
        _pdf?.Dispose();
        _pdf = null;
        _pdfSlots.Clear();
        PdfPages.Children.Clear();
        PdfScroll.Visibility = Visibility.Collapsed;
        ContentHost.Visibility = Visibility.Visible;
    }
}
