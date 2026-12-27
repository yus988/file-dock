using System.Windows;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Documents;
using FileDock.Documents.Conversion;
using FileDock.Office;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの Word・PowerPoint（DESIGN 4.14.7）: まず FileDock が自分で描いた「簡易表示」をすぐ出す（ほかのソフトは要らない）。
/// Office が入っていれば、裏で PDF に変換した「原本どおり」に切り替えられる。既定では自動で切り替え、オフにすると押したときだけ変換する。
/// 差し替えても、見ているページ・位置・倍率は変えない。
/// </summary>
public partial class PreviewPanel
{
    // 矢印キーで続けて送っている途中の文書で、Office を起動しない（簡易表示が出ているので、急がなくてよい）
    private static readonly TimeSpan OriginalDelay = TimeSpan.FromMilliseconds(600);

    // すぐ開ける文書では「読み込み中」を出さない
    private static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(500);

    // 見方を替えるたびに増やす。古い変換の終わりが、後から選んだ見方を上書きしないように
    private int _officeRequest;
    private bool _convertingAutomatically;
    private Action? _convertAutomatically;

    private void InitializeOffice()
    {
        AutoConvertCheck.Click += (_, _) =>
        {
            var automatic = AutoConvertCheck.IsChecked == true;
            _services.UpdateSettings(s => s.AutoConvertDocuments = automatic);
            if (automatic)
            {
                if (SecondModeButton.IsChecked != true) _convertAutomatically?.Invoke();
            }
            else if (_convertingAutomatically)
            {
                // 待っている変換では切り替えない（始まった Office の変換は、最後まで行ってキャッシュに残る）
                _officeRequest++;
                _convertingAutomatically = false;
                ModeStatusText.Text = string.Empty;
            }
        };
    }

    private async Task ShowOfficeAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        var converter = _services.Documents;
        DocumentState = "loading";
        _convertAutomatically = null;
        var (cached, engine, fromInternet) = await Task.Run(() =>
            (converter.TryGetCached(path, ConversionTarget.Pdf, officeOnly: true), converter.EngineNameFor(path, ConversionTarget.Pdf, officeOnly: true), MarkOfTheWeb.IsFromInternet(path)), ct);
        if (!IsCurrent(gen)) return;
        var automatic = _services.Settings.AutoConvertDocuments;
        var request = ++_officeRequest;

        if (engine is not null || cached is not null)
        {
            ShowModes("簡易表示", "原本どおり", firstSelected: true, first => _ = ChooseOfficeAsync(item, first, engine ?? "Office", gen, ct));
            AutoConvertCheck.IsChecked = automatic;
            AutoConvertCheck.Visibility = Visibility.Visible;
        }
        // 変換済みなら、簡易表示を挟まない
        if (automatic && cached is not null && await ShowOriginalAsync(cached, gen, ct))
        {
            SelectMode(first: false);
            return;
        }
        if (!IsCurrent(gen) || !await ShowSimpleAsync(item, gen, ct)) return;
        if (engine is null) return;

        // インターネットから入手した文書は、押されるまで Office に渡さない（簡易表示は、読むだけなので出してよい）
        if (fromInternet && !_services.Settings.ConvertInternetDocuments)
        {
            ModeStatusText.Text = "インターネットから入手";
            ModeStatusText.ToolTip = $"インターネットから入手した文書は、「原本どおり」を押したときだけ {engine} で変換します（設定で変えられます）";
            return;
        }
        _convertAutomatically = () => _ = ConvertOfficeAsync(item, engine, ++_officeRequest, OriginalDelay, gen, ct);
        if (automatic && request == _officeRequest) await ConvertOfficeAsync(item, engine, request, OriginalDelay, gen, ct);
    }

    /// <summary>「簡易表示」「原本どおり」を押した。</summary>
    private async Task ChooseOfficeAsync(FileItemViewModel item, bool simple, string engine, int gen, CancellationToken ct)
    {
        var request = ++_officeRequest;
        _convertingAutomatically = false;
        ModeStatusText.Text = string.Empty;
        try
        {
            if (simple) await ShowSimpleAsync(item, gen, ct);
            else await ConvertOfficeAsync(item, engine, request, TimeSpan.Zero, gen, ct);
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
    }

    /// <summary>FileDock が描いた表示を出す。出せたら true。出せない文書は、変換に任せる（そちらの表示か、理由を出し終えて false）。</summary>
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
            // 帯の右側（原本どおり）だけが残っても選べないので、変換の案内に任せる
            ClearModes();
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
        DocumentState = "pages: FileDock";
        return true;

        async Task ShowLoadingLaterAsync()
        {
            await Task.Delay(LoadingDelay, CancellationToken.None);
            if (!opened && IsCurrent(gen) && Pages.Visibility != Visibility.Visible) ShowMessage("読み込み中…");
        }
    }

    /// <summary>Office で変換して「原本どおり」に差し替える。できるまでは、今の表示を出しておく。</summary>
    private async Task ConvertOfficeAsync(FileItemViewModel item, string engine, int request, TimeSpan delay, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        _convertingAutomatically = delay > TimeSpan.Zero;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
        if (!IsCurrent(gen) || request != _officeRequest) return;
        ModeStatusText.Text = "変換中…";
        ModeStatusText.ToolTip = $"{engine} で「原本どおり」の表示を作成中";
        try
        {
            var result = await _services.Documents.ConvertAsync(path, ConversionTarget.Pdf, null, ct, officeOnly: true);
            if (!IsCurrent(gen) || request != _officeRequest) return;
            if (!await ShowOriginalAsync(result, gen, ct)) throw new DocumentReadException("変換した文書を表示できません");
            if (request != _officeRequest) return;
            SelectMode(first: false);
            _convertingAutomatically = false;
            ModeStatusText.Text = string.Empty;
        }
        catch (DocumentReadException ex)
        {
            if (!IsCurrent(gen) || request != _officeRequest) return;
            AppLog.Info($"原本どおりの表示にできない: {path}: {ex.Message}");
            SelectMode(first: true);
            _convertingAutomatically = false;
            ModeStatusText.Text = ex is DocumentBusyException ? $"{engine} は使用中" : $"{engine} で変換不可";
            ModeStatusText.ToolTip = ex.Message;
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
        DocumentState = "pages: " + result.EngineName;
        return true;
    }

    private void ReplacePages(IPageSource source)
    {
        if (Pages.Visibility == Visibility.Visible) Pages.Replace(source);
        else ShowPages(source);
    }
}
