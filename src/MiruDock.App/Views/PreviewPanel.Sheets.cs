using System.Windows;
using MiruDock.App.ViewModels;
using MiruDock.App.Views.Sheets;
using MiruDock.Documents.Conversion;

namespace MiruDock.App.Views;

/// <summary>
/// プレビューの表（DESIGN 4.14.5）: Excel・CSV を格子で出す（SheetView。.xlsx と CSV は自前で読むので、すぐ出る）。古い形式（.xls など）は .xlsx に変換してから。
/// 上端の帯で、Excel は「表 | 印刷イメージ」（PDF に変換したページ）、CSV は「表 | テキスト」を切り替える。
/// </summary>
public partial class PreviewPanel
{
    private SheetView? _sheetView;

    // 「印刷イメージ」を選んでいるファイル（変換に数秒かかるので、別のファイルに移ったら表に戻す）
    private string? _printImagePath;

    private async Task ShowSheetAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        if (HasExtension(path, ".csv", ".tsv"))
        {
            var asTable = _services.Settings.CsvPreviewAsTable;
            ShowModes("表", "テキスト", asTable, first =>
            {
                _services.UpdateSettings(s => s.CsvPreviewAsTable = first);
                Reload();
            });
            if (asTable) await ShowSheetViewAsync(item, path, gen, ct);
            else await ShowTextAsync(item, gen, ct);
            return;
        }

        var printImage = string.Equals(_printImagePath, path, StringComparison.OrdinalIgnoreCase);
        if (!printImage) _printImagePath = null;
        ShowModes("表", "印刷イメージ", !printImage, first =>
        {
            _printImagePath = first ? null : path;
            Reload();
        });
        if (printImage)
        {
            await ShowDocumentAsync(item, gen, ct);
            return;
        }
        if (HasExtension(path, ".xlsx", ".xlsm", ".xltx", ".xltm"))
        {
            await ShowSheetViewAsync(item, path, gen, ct);
            return;
        }
        if (await ConvertAsync(item, ConversionTarget.Xlsx, gen, ct) is not { } converted || !IsCurrent(gen)) return;
        DocumentState = "sheet: " + converted.EngineName;
        await ShowSheetViewAsync(item, converted.Path, gen, ct);
    }

    private Task ShowSheetViewAsync(FileItemViewModel item, string path, int gen, CancellationToken ct)
    {
        if (_sheetView is null)
        {
            _sheetView = AddViewer(new SheetView());
            _sheetView.CopyText = text => _services.Clipboard.SetText(text);
        }
        return ShowViewerAsync(_sheetView, _sheetView.LoadAsync, _sheetView.Clear, item, gen, ct, path);
    }

    /// <summary>キャプチャ用: 前後のシートへ。</summary>
    internal void MoveSheetForCapture(int delta) => _sheetView?.MoveSheet(delta);

    private bool IsSheetShown => _sheetView is { Visibility: Visibility.Visible };
}
