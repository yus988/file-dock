using System.Globalization;
using System.IO;
using System.Windows;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.Core.Preview;

namespace FileDock.App.Views;

/// <summary>
/// プレビューのテキスト（DESIGN 4.14）: 読み取り専用のエディター風の表示（TextLinesView）。
/// 拡張子と中身の先頭でテキストか決める（NUL・制御文字が多ければバイナリとしてサムネイルへ）。
/// 文字コードは BOM → UTF-8 → Shift_JIS。先頭 1 MB・20,000 行まで（超えたら下に「先頭の N 行を表示」）。
/// </summary>
public partial class PreviewPanel
{
    /// <summary>表示中のテキストの行数（キャプチャ・確認用。0 = テキストを出していない）。</summary>
    internal int TextLineCount => TextHost.Visibility == Visibility.Visible ? TextView.LineCount : 0;

    private void InitializeText()
    {
        TextView.CopyText = text => _services.Clipboard.SetText(text);
    }

    private async Task ShowTextAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        var path = item.FullPath;
        TextPreviewLines? text;
        try
        {
            text = await Task.Run(() => TextPreviewLineReader.ReadFile(path, cancellationToken: ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!IsCurrent(gen)) return;
            AppLog.Info($"テキストのプレビュー: {path}: {ex.Message}");
            await ShowNoPreviewAsync(item, gen, ct);
            return;
        }
        if (!IsCurrent(gen)) return;
        if (text is null)
        {
            // テキストの拡張子でも中身がバイナリ
            _shownKind = PreviewKind.Other;
            await ShowThumbnailAsync(item, gen, ct);
            return;
        }
        TextView.SetLines(text.Lines, text.LongestLineCells);
        TextScroll.ScrollToHome();
        var notes = new List<string>();
        if (text.Truncated) notes.Add(string.Format(CultureInfo.InvariantCulture, "先頭の {0:N0} 行を表示", text.Lines.Count));
        if (text.ClippedLines) notes.Add(string.Format(CultureInfo.InvariantCulture, "長い行は {0:N0} 文字まで", TextPreviewLineReader.MaxLineLength));
        TextNoteText.Text = string.Join("・", notes);
        TextNoteBorder.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TextHost.Visibility = Visibility.Visible;
    }

    private void ClearText()
    {
        TextHost.Visibility = Visibility.Collapsed;
        TextView.SetLines([], 0);
        TextNoteText.Text = string.Empty;
        TextNoteBorder.Visibility = Visibility.Collapsed;
    }

    /// <summary>キャプチャ用: テキストを全体の比（0〜1）の位置までスクロールする。</summary>
    internal void ScrollTextForCapture(double fraction) => TextView.ScrollToFraction(fraction);

    /// <summary>キャプチャ用: テキストをすべて選ぶ。</summary>
    internal void SelectAllTextForCapture() => TextView.SelectAll();
}
