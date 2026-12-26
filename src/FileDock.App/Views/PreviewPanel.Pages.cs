using System.Windows;
using FileDock.App.Services;
using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの、ページのある文書（DESIGN 4.14.3）: PDF と、PDF に変換した文書（PreviewPanel.Documents.cs）、複数ページの TIFF を PagedView に出す。
/// </summary>
public partial class PreviewPanel
{
    /// <summary>キャプチャ・確認用: ページの表示の状態（「3/12 125% Auto …」。出していなければ "-"）。</summary>
    internal string PagesState => Pages.Visibility == Visibility.Visible ? Pages.StateDescription : "-";

    /// <summary>キャプチャ・確認用: 見えているページを描き終えた。</summary>
    internal bool IsPagesIdle => Pages.Visibility != Visibility.Visible || Pages.IsRenderIdle;

    internal int RenderedPdfPages => Pages.Visibility == Visibility.Visible ? Pages.RenderedPages : 0;

    internal Paged.PagedView PagesView => Pages;

    private void InitializePages()
    {
        // ページの一覧は、広いクイックルックでは出しておく。狭いパネルでは押したら出す（それぞれ覚える）
        Pages.ShowPageList = _quickLook ? _services.Settings.QuickLookPageList : _services.Settings.PreviewPageList;
        Pages.PageListToggled += (_, show) => _services.UpdateSettings(s =>
        {
            if (_quickLook) s.QuickLookPageList = show;
            else s.PreviewPageList = show;
        });
    }

    private async Task ShowPdfAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var error = await ShowPdfFileAsync(item.FullPath, gen, ct);
        if (error is null || !IsCurrent(gen)) return;
        AppLog.Info($"PDF のプレビュー: {item.FullPath}: {error}");
        // .ai は、PDF を含めずに保存したものがある（シェルのサムネイルがあればそれを出す）
        if (!item.FullPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) await ShowThumbnailAsync(item, gen, ct);
        else ShowPlaceholder(error);
    }

    /// <summary>PDF のファイルをページで出す。出せたか、もう要らなくなっていれば null、出せなければその理由。</summary>
    private async Task<string?> ShowPdfFileAsync(string path, int gen, CancellationToken ct)
    {
        PdfPreviewDocument document;
        try
        {
            document = await Task.Run(() => PdfPreviewDocument.OpenAsync(path, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (PdfOpenException ex)
        {
            return ex.Message;
        }
        if (!IsCurrent(gen))
        {
            document.Dispose();
            return null;
        }
        if (document.PageSizes.Count == 0)
        {
            document.Dispose();
            return "ページがありません";
        }
        ShowPages(document);
        return null;
    }

    /// <summary>ページの表示に切り替える（source は PagedView が持ち、次の表示で閉じる）。</summary>
    private void ShowPages(IPageSource source)
    {
        ContentHost.Visibility = Visibility.Collapsed;
        Pages.Visibility = Visibility.Visible;
        Pages.Show(source);
    }

    private void ClearPages()
    {
        Pages.Clear();
        Pages.Visibility = Visibility.Collapsed;
        ContentHost.Visibility = Visibility.Visible;
    }

    /// <summary>キャプチャ用: スクロール位置を比（0〜1）で移す。</summary>
    internal void ScrollPdfForCapture(double fraction) => Pages.ScrollToFraction(fraction);
}
