using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Preview;
using FileDock.Documents;
using FileDock.Documents.Conversion;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの文書（DESIGN 4.14.4）: Word・PowerPoint・OpenDocument などを PDF に変換してページで出す。HTML・SVG も同じ道（画面なしの Edge）で出し、
/// 「プレビュー | ソース」を切り替えられる。変換は初めての 1 回だけで、次からは変換済みのものをすぐ出す。
/// インターネットから入手した印のある Office の文書は、押されるまで変換しない（Office の保護ビューに当たる隔離が、変換では無いため）。
/// </summary>
public partial class PreviewPanel
{
    // 矢印キーで続けて送っている途中の文書で、変換プログラムを起動しない
    private static readonly TimeSpan ConvertDelay = TimeSpan.FromMilliseconds(200);

    // 「ページを表示」を押したファイル（選び直しても、もう一度は尋ねない。変換した後はキャッシュから出る）
    private string? _confirmedDocument;

    /// <summary>キャプチャ・確認用: 文書の表示の結果（"loading" "converting" "pages: Word" "text: 理由" "failed: 理由" "-"）。</summary>
    internal string DocumentState { get; private set; } = "-";

    private async Task ShowDocumentAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        try
        {
            if (await ConvertAsync(item, ConversionTarget.Pdf, gen, ct) is not { } result || !IsCurrent(gen)) return;
            var error = await ShowPdfFileAsync(result.Path, gen, ct);
            if (!IsCurrent(gen)) return;
            if (error is null)
            {
                DocumentState = "pages: " + result.EngineName;
                return;
            }
            AppLog.Info($"文書のプレビュー: {item.FullPath}: {error}");
            await ShowDocumentTextAsync(item, "変換した文書を表示できません", null, gen, ct);
        }
        catch (OperationCanceledException)
        {
            // 次の選択に移った
        }
    }

    /// <summary>
    /// 変換する（変換済みならすぐ）。できない・確認が要るときは、代わりの表示（本文の文字だけ・サムネイルと理由）を出して null を返す。
    /// </summary>
    private async Task<ConversionResult?> ConvertAsync(FileItemViewModel item, ConversionTarget target, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        var converter = _services.Documents;
        DocumentState = "loading";
        var isWebPage = _shownKind is PreviewKind.Html or PreviewKind.Svg;
        var mayAsk = !isWebPage && !_services.Settings.ConvertInternetDocuments
                     && !string.Equals(_confirmedDocument, path, StringComparison.OrdinalIgnoreCase);
        var (cached, engine, ask) = await Task.Run(() =>
        {
            var found = converter.TryGetCached(path, target);
            return (found, found is null ? converter.EngineNameFor(path, target) : null, found is null && mayAsk && MarkOfTheWeb.IsFromInternet(path));
        }, ct);
        if (!IsCurrent(gen)) return null;
        if (cached is not null) return cached;
        if (engine is null)
        {
            var needed = isWebPage ? "表示するには Microsoft Edge が必要です" : "ページで表示するには、Microsoft Office か LibreOffice が必要です";
            await ShowDocumentTextAsync(item, needed, null, gen, ct);
            return null;
        }
        if (ask)
        {
            await ShowDocumentTextAsync(item, $"インターネットから入手したファイルです。ページの表示には {engine} を使います", () =>
            {
                _confirmedDocument = path;
                Reload();
            }, gen, ct);
            return null;
        }

        await Task.Delay(ConvertDelay, ct);
        if (!IsCurrent(gen)) return null;
        DocumentState = "converting";
        ShowMessage($"{engine} で変換中…");
        // 待っている間は、文書に埋め込まれた縮小版があればそれを出しておく
        _ = ShowThumbnailAsync(item, gen, ct);
        try
        {
            var progress = new Progress<string>(text =>
            {
                if (IsCurrent(gen) && DocumentState == "converting") ShowMessage(text);
            });
            var result = await converter.ConvertAsync(path, target, progress, ct);
            if (!IsCurrent(gen)) return null;
            DocumentState = "converted";
            HideMessage();
            return result;
        }
        catch (DocumentReadException ex)
        {
            if (!IsCurrent(gen)) return null;
            AppLog.Info($"文書のプレビュー: {path}: {ex.Message}: {ex.InnerException?.Message}");
            HideMessage();
            await ShowDocumentTextAsync(item, ex.Message, null, gen, ct);
            return null;
        }
    }

    /// <summary>本文の文字だけを出し、上に案内（とボタン）を付ける。文字を取り出せない種類は、案内とシェルのサムネイル。</summary>
    private async Task ShowDocumentTextAsync(FileItemViewModel item, string note, Action? showPages, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        var lines = OfficeText.Supports(path) ? await Task.Run(() => OfficeText.Read(path, ct), ct) : null;
        if (!IsCurrent(gen)) return;
        DocumentState = "text: " + note;
        if (lines is null)
        {
            ShowMessage(note, showPages is null ? null : "ページを表示", showPages);
            await ShowThumbnailAsync(item, gen, ct);
            return;
        }
        PictureImage.Source = null;
        ClearIcon();
        TextBannerText.Text = note + "（いまは本文の文字だけ）";
        TextBannerButton.Content = "ページを表示";
        TextBannerButton.Visibility = showPages is null ? Visibility.Collapsed : Visibility.Visible;
        _textBannerAction = showPages;
        TextBanner.Visibility = Visibility.Visible;
        MarkdownViewer.Document = PlainDocument(lines);
        MarkdownViewer.Visibility = Visibility.Visible;
        TextScroll.Visibility = Visibility.Collapsed;
        TextHost.Visibility = Visibility.Visible;
    }

    private static FlowDocument PlainDocument(IReadOnlyList<string> lines)
    {
        var document = new FlowDocument { PagePadding = new Thickness(18, 12, 18, 18), FontSize = 13, TextAlignment = TextAlignment.Left };
        document.SetResourceReference(FlowDocument.FontFamilyProperty, "UiFont");
        document.SetResourceReference(FlowDocument.ForegroundProperty, "TextBrush");
        foreach (var line in lines) document.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0, 0, 0, 5) });
        return document;
    }

    // ---- HTML・SVG ----

    private Task ShowWebPageAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var rendered = _services.Settings.HtmlPreviewRendered;
        ShowModes("プレビュー", "ソース", rendered, first =>
        {
            _services.UpdateSettings(s => s.HtmlPreviewRendered = first);
            Reload();
        });
        return rendered ? ShowDocumentAsync(item, gen, ct) : ShowTextAsync(item, gen, ct);
    }

    /// <summary>同じ項目を読み直す（見方を替えた・ボタンを押した）。</summary>
    private void Reload()
    {
        _forceReload = true;
        UpdatePreview();
    }

    private void ClearDocument() => DocumentState = "-";

    /// <summary>キャプチャ用: 「ページを表示」を押したのと同じ。</summary>
    internal void PressDocumentButtonForCapture() => (_textBannerAction ?? _messageAction)?.Invoke();

    // ---- キー ----

    /// <summary>ページ送り・拡大・シートの切り替えのキー（パネルとクイックルックの両方から）。扱ったら true。</summary>
    internal bool HandleDocumentKey(Key key, ModifierKeys modifiers)
    {
        if (Pages.Visibility == Visibility.Visible) return Pages.HandleKey(key, modifiers);
        return IsSheetShown && modifiers == ModifierKeys.Control && key is Key.PageUp or Key.PageDown
               && _sheetView!.MoveSheet(key == Key.PageDown ? 1 : -1);
    }
}
