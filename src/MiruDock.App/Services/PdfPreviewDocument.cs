using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace MiruDock.App.Services;

/// <summary>PDF を開けなかった理由（パネルに一行で出す文言）。</summary>
public sealed class PdfOpenException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// プレビュー用の PDF（DESIGN 4.14。Windows.Data.Pdf）。ファイルは最初に全部メモリへ読み込んで閉じる
/// （開いたままにしないので、表示中でも他のアプリでの上書き・名前変更・削除を妨げない）。
/// ページの描画は 1 つずつ順に行う（同じ文書への同時の描画を避ける）。どのスレッドから呼んでもよい。
/// </summary>
public sealed class PdfPreviewDocument : IPageSource
{
    /// <summary>表示するページ数の上限（部品と画像は見えている分しか作らないので、大きさを読む時間だけの問題）。</summary>
    public const int MaxPages = 3000;

    /// <summary>これより大きいファイルは読み込まない（メモリに全部載せるため）。</summary>
    public const long MaxFileBytes = 512L * 1024 * 1024;

    private const int ErrorWrongPassword = unchecked((int)0x8007052B);

    private readonly IRandomAccessStream _stream;
    private readonly PdfDocument _document;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    private PdfPreviewDocument(IRandomAccessStream stream, PdfDocument document, IReadOnlyList<(double Width, double Height)> sizes)
    {
        _stream = stream;
        _document = document;
        PageSizes = sizes;
    }

    /// <summary>文書全体のページ数。</summary>
    public int PageCount => (int)_document.PageCount;

    /// <summary>表示するページ（先頭から最大 MaxPages）の大きさ（DIP 相当。回転を反映済み）。</summary>
    public IReadOnlyList<(double Width, double Height)> PageSizes { get; }

    private const int ReadChunkBytes = 4 * 1024 * 1024;

    /// <summary>開く。読めなければ PdfOpenException（Message がそのまま表示用の一行）。</summary>
    public static async Task<PdfPreviewDocument> OpenAsync(string path, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            // 非同期 I/O で小分けに読み、合間に取り消しを見る（選択が移ったら大きな PDF を最後まで読まない）
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length > MaxFileBytes) throw new PdfOpenException("PDF が大きすぎるため表示しません");
            bytes = new byte[file.Length];
            var offset = 0;
            while (offset < bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await file.ReadAsync(bytes.AsMemory(offset, Math.Min(ReadChunkBytes, bytes.Length - offset)), cancellationToken);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PdfOpenException("PDF を読み込めませんでした", ex);
        }

        var stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
        try
        {
            var document = await PdfDocument.LoadFromStreamAsync(stream).AsTask(cancellationToken);
            var count = (int)Math.Min(document.PageCount, MaxPages);
            var sizes = new List<(double, double)>(count);
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var page = document.GetPage((uint)i);
                var size = page.Size;
                sizes.Add((Math.Max(1, size.Width), Math.Max(1, size.Height)));
            }
            return new PdfPreviewDocument(stream, document, sizes);
        }
        catch (OperationCanceledException)
        {
            stream.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            stream.Dispose();
            if (ex.HResult == ErrorWrongPassword) throw new PdfOpenException("パスワードで保護された PDF のため表示できません", ex);
            throw new PdfOpenException("PDF を開けませんでした（壊れているか、対応していない形式です）", ex);
        }
    }

    /// <summary>ページを幅 pixelWidth（物理ピクセル）で描いた画像（Freeze 済み）。閉じた後・取り消しは null。</summary>
    public async Task<BitmapSource?> RenderPageAsync(int index, int pixelWidth, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= PageSizes.Count) return null;
        try
        {
            await _gate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        try
        {
            if (_disposed || cancellationToken.IsCancellationRequested) return null;
            using var page = _document.GetPage((uint)index);
            using var output = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Clamp(pixelWidth, 16, 4096),
                // 既定の PNG は圧縮と展開に時間がかかる（すぐ捨てる絵なので無圧縮で受け取る）
                BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.BmpEncoderId,
            };
            await page.RenderToStreamAsync(output, options).AsTask(cancellationToken);
            output.Seek(0);
            using var managed = output.AsStreamForRead();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = managed;
            image.EndInit();
            image.Freeze();
            return PreviewImageLoader.At96Dpi(image);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Info($"PDF のページを描画できません: {index + 1}: {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        // 描画中なら終わってから閉じる（描画は短いので待たずに印だけ付け、最後の解放は gate の中で）
        if (_disposed) return;
        _disposed = true;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try
            {
                _stream.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        });
    }
}
