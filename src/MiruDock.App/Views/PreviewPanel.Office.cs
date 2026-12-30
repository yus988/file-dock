using System.Windows;
using MiruDock.App.Services;
using MiruDock.App.ViewModels;
using MiruDock.Documents;
using MiruDock.Documents.Conversion;
using MiruDock.Office;

namespace MiruDock.App.Views;

/// <summary>
/// プレビューの Word・PowerPoint（DESIGN 4.14.7）: まず MiruDock が自分で描いた「簡易表示」をすぐ出す（ほかのソフトは要らない）。
/// Office が入っていれば、裏で PDF に変換した「原本どおり」に自動で差し替える（設定でオフにできる）。見ているページ・位置・倍率は変えない。
/// 切り替えの行は出さない（2026-12-27 ユーザー指示「この1列1行いらない」）。自動で差し替えないときだけ、ページ送りの行の右端にボタンを出す。
/// </summary>
public partial class PreviewPanel
{
    // 矢印キーで続けて送っている途中の文書で、Office を起動しない（簡易表示が出ているので、急がなくてよい）
    private static readonly TimeSpan OriginalDelay = TimeSpan.FromMilliseconds(600);

    // すぐ開ける文書では「読み込み中」を出さない
    private static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(500);

    private Action? _requestOriginal;

    /// <summary>キャプチャ・確認用: 「原本どおりに表示」のボタンの説明（出していなければ空）。</summary>
    internal string OriginalHint => Pages.OriginalHint ?? string.Empty;

    /// <summary>キャプチャ用: 「原本どおりに表示」を押したのと同じ。</summary>
    internal void RequestOriginalForCapture() => _requestOriginal?.Invoke();

    private void InitializeOffice() => Pages.OriginalRequested += (_, _) => _requestOriginal?.Invoke();

    private async Task ShowOfficeAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        var converter = _services.Documents;
        DocumentState = "loading";
        _requestOriginal = null;
        var (cached, engine, fromInternet) = await Task.Run(() =>
            (converter.TryGetCached(path, ConversionTarget.Pdf, officeOnly: true), converter.EngineNameFor(path, ConversionTarget.Pdf, officeOnly: true), MarkOfTheWeb.IsFromInternet(path)), ct);
        if (!IsCurrent(gen)) return;
        var automatic = _services.Settings.AutoConvertDocuments;
        // 変換済みなら、簡易表示を挟まない
        if (automatic && cached is not null && await ShowOriginalAsync(cached, gen, ct)) return;
        if (!IsCurrent(gen) || !await ShowSimpleAsync(item, gen, ct) || engine is null) return;

        _requestOriginal = () => _ = ConvertOfficeAsync(item, engine, TimeSpan.Zero, gen, ct);
        if (!automatic) Pages.OriginalHint = $"原本どおりに表示（{engine} で変換）";
        // インターネットから入手した文書は、押されるまで Office に渡さない（簡易表示は、読むだけなので出してよい）
        else if (fromInternet && !_services.Settings.ConvertInternetDocuments) Pages.OriginalHint = $"原本どおりに表示（インターネットから入手した文書なので、押したときだけ {engine} で変換）";
        else await ConvertOfficeAsync(item, engine, OriginalDelay, gen, ct);
    }

    /// <summary>MiruDock が描いた表示を出す。出せたら true。出せない文書は、変換に任せる（そちらの表示か、理由を出し終えて false）。</summary>
    private async Task<bool> ShowSimpleAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        var opened = false;
        _ = ShowLoadingLaterAsync();
        OfficeDocument document;
        try
        {
            document = await OfficeDocument.OpenAsync(path, ct);
        }
        catch (DocumentReadException ex)
        {
            opened = true;
            if (!IsCurrent(gen)) return false;
            AppLog.Info($"簡易表示にできない文書: {path}: {ex.Message}: {ex.InnerException?.Message}");
            HideMessage();
            ClearPages();
            if (ex.Message.Contains("パスワード", StringComparison.Ordinal)) await ShowDocumentTextAsync(item, ex.Message, null, gen, ct);
            else await ShowDocumentAsync(item, gen, ct);
            return false;
        }
        opened = true;
        if (!IsCurrent(gen))
        {
            document.Dispose();
            return false;
        }
        HideMessage();
        ReplacePages(new OfficePageSource(document, path));
        DocumentState = "pages: MiruDock";
        return true;

        async Task ShowLoadingLaterAsync()
        {
            await Task.Delay(LoadingDelay, CancellationToken.None);
            if (!opened && IsCurrent(gen) && Pages.Visibility != Visibility.Visible) ShowMessage("読み込み中…");
        }
    }

    /// <summary>Office で変換して「原本どおり」に差し替える。できるまでは、簡易表示を出しておく。</summary>
    private async Task ConvertOfficeAsync(FileItemViewModel item, string engine, TimeSpan delay, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            var result = await _services.Documents.ConvertAsync(path, ConversionTarget.Pdf, null, ct, officeOnly: true);
            if (!IsCurrent(gen)) return;
            if (!await ShowOriginalAsync(result, gen, ct)) throw new DocumentReadException("変換した文書を表示できません");
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
        catch (DocumentReadException ex)
        {
            if (!IsCurrent(gen)) return;
            AppLog.Info($"原本どおりの表示にできない: {path}: {ex.Message}");
            // 後で押せば変換できることがあるときだけ、ボタンを出す
            Pages.OriginalHint = ex is DocumentBusyException ? $"原本どおりに表示（{ex.Message}）" : null;
        }
    }

    private async Task<bool> ShowOriginalAsync(ConversionResult result, int gen, CancellationToken ct)
    {
        PdfPreviewDocument document;
        try
        {
            document = await Task.Run(() => PdfPreviewDocument.OpenAsync(result.Path, ct), ct);
        }
        catch (PdfOpenException ex)
        {
            AppLog.Info($"変換した文書を開けません: {result.Path}: {ex.Message}");
            return false;
        }
        if (!IsCurrent(gen) || document.PageSizes.Count == 0)
        {
            document.Dispose();
            return false;
        }
        HideMessage();
        ReplacePages(document);
        Pages.OriginalHint = null;
        DocumentState = "pages: " + result.EngineName;
        return true;
    }

    private void ReplacePages(IPageSource source)
    {
        if (Pages.Visibility == Visibility.Visible) Pages.Replace(source);
        else ShowPages(source);
    }
}
