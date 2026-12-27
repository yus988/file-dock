using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using FileDock.Documents;
using FileDock.Documents.Ooxml;
using FileDock.Office.Presentations;
using FileDock.Office.Words;

namespace FileDock.Office;

/// <summary>
/// Word・PowerPoint の文書（新しい形式）を、ほかのソフトを使わずに自分で組んで描く。どのスレッドから呼んでもよい。
/// ファイルは全部メモリに読んで閉じる（表示中の上書き・名前変更・削除を妨げない）。外部への参照は読みに行かない。マクロは実行しない。
/// </summary>
public sealed class OfficeDocument : IDisposable
{
    private const long MaxFileBytes = 300L * 1024 * 1024;
    private const long MaxEntryBytes = 256L * 1024 * 1024;
    private const long MaxTotalBytes = 1024L * 1024 * 1024;

    // 描き終えたページ（ベクターの絵）を覚えておく数。拡大や一覧の縮小版で、同じページを何度も描くため
    private const int CachedPages = 12;

    private readonly OoxmlPackage _package;
    private readonly OfficePages _pages;
    private readonly CancellationTokenSource _life;
    private readonly LinkedList<(int Index, DrawingGroup Drawing)> _drawings = [];
    private volatile bool _disposed;

    private OfficeDocument(OoxmlPackage package, OfficePages pages, CancellationTokenSource life)
    {
        (_package, _pages, _life) = (package, pages, life);
        PageSizes = [.. pages.PageSizes.Select(s => (Math.Max(1, s.Width), Math.Max(1, s.Height)))];
        PageCount = pages.PageCount;
    }

    public IReadOnlyList<(double Width, double Height)> PageSizes { get; }

    public int PageCount { get; }

    public static bool IsPresentation(string path) => Path.GetExtension(path).ToLowerInvariant() is ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm";

    public static bool IsWord(string path) => Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".docm" or ".dotx" or ".dotm";

    public static bool Supports(string path) => IsPresentation(path) || IsWord(path);

    /// <summary>開いて、ページの数と大きさを決める。読めなければ DocumentReadException（理由を一行で）。</summary>
    public static async Task<OfficeDocument> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var bytes = await Task.Run(() => ReadFile(path, cancellationToken), cancellationToken).ConfigureAwait(false);
        return await OfficeThread.Run(() => Open(bytes, IsPresentation(path), cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static byte[] ReadFile(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var file = OoxmlPackage.OpenShared(path);
            if (file.Length > MaxFileBytes) throw new DocumentReadException("大きすぎるため表示できません");
            var bytes = new byte[file.Length];
            for (var offset = 0; offset < bytes.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = file.Read(bytes, offset, Math.Min(4 * 1024 * 1024, bytes.Length - offset));
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DocumentReadException("ファイルを開けないため表示できません", ex);
        }
    }

    private static OfficeDocument Open(byte[] bytes, bool presentation, CancellationToken cancellationToken)
    {
        // 開いた後も、閉じられたら描きかけのページをやめられるように、取り消しの印を持ち続ける
        var life = new CancellationTokenSource();
        using var link = cancellationToken.Register(life.Cancel);
        OoxmlPackage? package = null;
        try
        {
            package = new OoxmlPackage(new MemoryStream(bytes, writable: false), new ExtractionBudget(MaxEntryBytes, MaxTotalBytes), life.Token);
            OfficePages pages = presentation ? new PresentationPages(package, life.Token) : new WordPages(package, life.Token);
            if (pages.PageSizes.Count == 0) throw new DocumentReadException("ページがありません");
            return new OfficeDocument(package, pages, life);
        }
        catch (Exception ex)
        {
            package?.Dispose();
            life.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            if (ex is DocumentReadException or OperationCanceledException) throw;
            if (ex is OutOfMemoryException) throw new DocumentReadException("大きすぎるため表示できません", ex);
            throw new DocumentReadException(ex is InvalidDataException or XmlException ? "ファイルが壊れているため表示できません" : "この文書は表示できません", ex);
        }
    }

    /// <summary>ページを幅 pixelWidth（物理ピクセル）で描いた画像（Freeze 済み、96 DPI）。描けない・取り消し・閉じた後は null。</summary>
    public async Task<BitmapSource?> RenderPageAsync(int index, int pixelWidth, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= PageSizes.Count) return null;
        try
        {
            return await OfficeThread.Run(() => Render(index, Math.Clamp(pixelWidth, 16, 4096), cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>最後に描けなかったページの理由（記録用）。</summary>
    public Exception? LastError { get; private set; }

    private BitmapSource? Render(int index, int pixelWidth, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested) return null;
        try
        {
            var (width, height) = PageSizes[index];
            var scale = pixelWidth / width;
            var pixelHeight = (int)Math.Clamp(Math.Round(height * scale), 1, 16384);
            var drawing = Drawing(index);
            if (cancellationToken.IsCancellationRequested) return null;
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, pixelWidth, pixelHeight));
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
                dc.DrawDrawing(drawing);
            }
            var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex;
            return null;
        }
    }

    private DrawingGroup Drawing(int index)
    {
        for (var node = _drawings.First; node is not null; node = node.Next)
        {
            if (node.Value.Index != index) continue;
            _drawings.Remove(node);
            _drawings.AddFirst(node);
            return node.Value.Drawing;
        }
        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
        using (var dc = group.Open()) _pages.DrawPage(index, dc);
        if (group.CanFreeze) group.Freeze();
        _drawings.AddFirst((index, group));
        if (_drawings.Count > CachedPages) _drawings.RemoveLast();
        return group;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _life.Cancel();
        // 描いている途中かもしれないので、片付けも同じスレッドで行う
        _ = OfficeThread.Run(() =>
        {
            _drawings.Clear();
            _pages.Dispose();
            _package.Dispose();
            _life.Dispose();
            return true;
        });
    }
}
