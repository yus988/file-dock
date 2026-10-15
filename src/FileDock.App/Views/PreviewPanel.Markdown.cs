using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using FileDock.App.Services;
using Markdig.Syntax;

namespace FileDock.App.Views;

/// <summary>
/// Markdown のプレビュー（DESIGN 4.14）: 上端の「プレビュー | ソース」で、描画した表示（MarkdownFlowRenderer）と色付けしたソース（TextLinesView）を切り替える。
/// 最後に選んだ方を AppSettings.MarkdownPreviewRendered に覚える。描画は初めてプレビューにしたときに 1 回だけ組み立てる。
/// </summary>
public partial class PreviewPanel
{
    // 画像の読み込みの長辺の上限（物理ピクセル）
    private const int MarkdownImageDecodeSize = 1600;

    private MarkdownDocument? _markdown;
    private string? _markdownDirectory;
    private int _markdownGeneration;
    private CancellationToken _markdownToken;
    private bool _settingMarkdownMode;

    /// <summary>キャプチャ・確認用: "preview" / "source"、Markdown を出していなければ null。</summary>
    internal string? MarkdownMode => _markdown is null ? null : MarkdownViewer.Visibility == Visibility.Visible ? "preview" : "source";

    private void InitializeMarkdown()
    {
        MarkdownRenderedButton.Checked += (_, _) => OnMarkdownModeChosen(rendered: true);
        MarkdownSourceButton.Checked += (_, _) => OnMarkdownModeChosen(rendered: false);
    }

    private void OnMarkdownModeChosen(bool rendered)
    {
        if (_settingMarkdownMode) return;
        if (_services.Settings.MarkdownPreviewRendered != rendered) _services.UpdateSettings(s => s.MarkdownPreviewRendered = rendered);
        ApplyMarkdownMode(rendered);
    }

    /// <summary>テキストとして読んだ Markdown を出す（切り替えを出し、覚えている方の表示にする）。</summary>
    private void ShowMarkdown(MarkdownDocument document, string path, int gen, CancellationToken ct)
    {
        _markdown = document;
        _markdownDirectory = Path.GetDirectoryName(path) ?? string.Empty;
        _markdownGeneration = gen;
        _markdownToken = ct;
        MarkdownModeBar.Visibility = Visibility.Visible;
        ApplyMarkdownMode(_services.Settings.MarkdownPreviewRendered);
    }

    private void ApplyMarkdownMode(bool rendered)
    {
        if (_markdown is null) return;
        _settingMarkdownMode = true;
        MarkdownRenderedButton.IsChecked = rendered;
        MarkdownSourceButton.IsChecked = !rendered;
        _settingMarkdownMode = false;
        if (rendered && MarkdownViewer.Document is null) BuildMarkdownDocument(_markdown);
        MarkdownViewer.Visibility = rendered ? Visibility.Visible : Visibility.Collapsed;
        TextScroll.Visibility = rendered ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BuildMarkdownDocument(MarkdownDocument document)
    {
        var renderer = new MarkdownFlowRenderer(_markdownDirectory ?? string.Empty, OpenMarkdownLink);
        MarkdownViewer.Document = renderer.Render(document);
        if (renderer.PendingImages.Count > 0) _ = LoadMarkdownImagesAsync(renderer.PendingImages, _markdownGeneration, _markdownToken);
    }

    /// <summary>ローカルの画像を 1 枚ずつ UI スレッド外で読み、読めたものから出す（ファイルはロックしない）。</summary>
    private async Task LoadMarkdownImagesAsync(List<(System.Windows.Controls.Image Image, string Path)> images, int gen, CancellationToken ct)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        foreach (var (image, path) in images)
        {
            PreviewImage? loaded;
            try
            {
                loaded = await Task.Run(() => PreviewImageLoader.Load(path, MarkdownImageDecodeSize, ct), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (!IsCurrent(gen)) return;
            if (loaded is null) continue;
            image.Source = loaded.Image;
            // 実寸（物理ピクセル）より大きくは出さない
            image.MaxWidth = loaded.PixelWidth / dpi.DpiScaleX;
        }
    }

    /// <summary>
    /// リンク: http・https・mailto は既定のアプリで開く。ローカルのファイル・フォルダは FileDock のタブで開く（ファイルは選んだ状態。
    /// 同じフォルダのタブが開いていればそれを使う。DESIGN 4.10）。
    /// </summary>
    private void OpenMarkdownLink(string url)
    {
        var (kind, target) = MarkdownLinks.Resolve(url, _markdownDirectory ?? string.Empty);
        switch (kind)
        {
            case MarkdownLinkKind.External:
                try
                {
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
                }
                catch (Win32Exception ex)
                {
                    AppLog.Info($"Markdown のリンクを開けません: {target}: {ex.Message}");
                }
                break;
            case MarkdownLinkKind.LocalFile when Path.GetDirectoryName(target) is { } folder:
                _tabs.OpenOrReuseFolderTab(folder, activate: true, selectItem: target);
                break;
            case MarkdownLinkKind.LocalFolder:
                _tabs.OpenOrReuseFolderTab(target, activate: true);
                break;
        }
    }

    private void ClearMarkdown()
    {
        _markdown = null;
        _markdownDirectory = null;
        _markdownToken = CancellationToken.None;
        MarkdownViewer.Document = null;
        MarkdownViewer.Visibility = Visibility.Collapsed;
        MarkdownModeBar.Visibility = Visibility.Collapsed;
        TextScroll.Visibility = Visibility.Visible;
    }

    /// <summary>キャプチャ用: 「プレビュー」「ソース」を押したのと同じ。</summary>
    internal void SetMarkdownModeForCapture(bool rendered) => (rendered ? MarkdownRenderedButton : MarkdownSourceButton).IsChecked = true;
}
