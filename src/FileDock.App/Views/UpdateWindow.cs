using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FileDock.App.Services;
using FileDock.Core.Updates;

namespace FileDock.App.Views;

/// <summary>
/// 更新の窓（DESIGN 8.1）: 入っている版・新しい版・リリースの本文と「更新」「閉じる」。
/// 「更新」はインストーラーを落として照合し、`FileDock-Setup.exe --update` を起動してから FileDock を通常どおり閉じる。
/// </summary>
public sealed class UpdateWindow : Window
{
    private static UpdateWindow? _open;

    private readonly AppServices _services;
    private readonly TextBlock _installed = new();
    private readonly TextBlock _latest = new() { Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 36, Margin = new Thickness(0, 10, 0, 0) };
    private readonly FlowDocumentScrollViewer _notes = new()
    {
        IsToolBarVisible = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly ScaleTransform _progressScale = new(0, 1);
    private readonly Grid _progress = new() { Height = 6, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Hidden };
    private readonly TextBlock _progressText = new() { Margin = new Thickness(0, 4, 0, 0), Text = " " };
    private readonly Button _update = new() { Content = "更新", Width = 96, Padding = new Thickness(8, 3, 8, 3), IsDefault = true, IsEnabled = false };
    private readonly Button _close = new() { Content = "閉じる", Width = 96, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8, 0, 0, 0) };
    private UpdateCheckResult? _result;
    private CancellationTokenSource? _work;

    private UpdateWindow(AppServices services)
    {
        _services = services;
        Title = "FileDock の更新";
        Width = 600;
        Height = 520;
        MinWidth = 420;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI, Yu Gothic UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(new TextBlock { Text = "FileDock の更新", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        header.Children.Add(_installed);
        header.Children.Add(_latest);
        header.Children.Add(_status);

        var notesFrame = new Border { BorderThickness = new Thickness(1), Child = _notes, Margin = new Thickness(0, 6, 0, 0) };
        notesFrame.SetResourceReference(Border.BorderBrushProperty, "ChromeBorderBrush");
        _notes.SetResourceReference(BackgroundProperty, "ContentBackgroundBrush");
        _notes.SetResourceReference(FlowDocumentScrollViewer.SelectionBrushProperty, "SelectedBrush");

        // 進捗の帯は常に場所を取り、出し入れで下の要素を動かさない
        var track = new Border();
        track.SetResourceReference(Border.BackgroundProperty, "SliderTrackBrush");
        var bar = new System.Windows.Shapes.Rectangle { RenderTransform = _progressScale };
        bar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        _progress.Children.Add(track);
        _progress.Children.Add(bar);
        _progressText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");

        var footer = new StackPanel();
        footer.Children.Add(_progress);
        footer.Children.Add(_progressText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(_update);
        buttons.Children.Add(_close);
        footer.Children.Add(buttons);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(notesFrame);
        // 余白は Margin でなく外側の Padding で付ける（キャプチャの RenderTargetBitmap が Margin の分だけ右下を切るため）
        Content = new Border { Padding = new Thickness(16), Child = root };

        var installed = services.Updates.Installed;
        _installed.Text = "入っている版: " + (installed.IsKnown
            ? installed.Display + (installed.IsDevBuild ? "（開発版）" : string.Empty)
            : "不明（版の情報がありません）");
        _latest.Text = "最新の版: —";

        _update.Click += async (_, _) => await UpdateAsync();
        _close.Click += (_, _) =>
        {
            if (_work is { } work) work.Cancel();
            else Close();
        };
        Closing += (_, _) => _work?.Cancel();
        Closed += (_, _) =>
        {
            if (_open == this) _open = null;
        };
    }

    /// <summary>
    /// 窓を出す。checkNow なら開いてから確かめる（「ヘルプ > 更新を確認」。結果は「最新です」「確認できませんでした」も出す）。
    /// そうでなければ最後の確認の結果を出す（タイトルバーの「更新があります」）。
    /// </summary>
    public static void ShowFor(Window owner, AppServices services, bool checkNow)
    {
        if (_open is { } existing)
        {
            existing.Activate();
            if (checkNow && existing._work is null) _ = existing.CheckAsync();
            return;
        }
        var w = new UpdateWindow(services) { Owner = owner };
        _open = w;
        w.Show();
        if (checkNow || services.Updates.LastResult is null) _ = w.CheckAsync();
        else w.ShowResult(services.Updates.LastResult);
    }

    /// <summary>キャプチャの確認用（DESIGN 6）: 渡した結果を出した窓を作る（表示は呼び出し側）。</summary>
    internal static UpdateWindow CreateForCapture(AppServices services, UpdateCheckResult result)
    {
        var w = new UpdateWindow(services) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        w.ShowResult(result);
        return w;
    }

    private async Task CheckAsync()
    {
        _update.IsEnabled = false;
        _status.Text = "確認しています…";
        _work = new CancellationTokenSource();
        _close.Content = "取り消し";
        try
        {
            ShowResult(await Task.Run(() => _services.Updates.CheckAsync(_work.Token)));
        }
        catch (OperationCanceledException)
        {
            _status.Text = "確認を取り消しました。";
        }
        catch (Exception ex)
        {
            AppLog.Error("更新の確認に失敗", ex);
            _status.Text = $"確認できませんでした（{ex.Message}）。";
        }
        finally
        {
            _work.Dispose();
            _work = null;
            _close.Content = "閉じる";
        }
    }

    private void ShowResult(UpdateCheckResult result)
    {
        _result = result;
        if (result.Error is { } error)
        {
            _status.Text = $"確認できませんでした: {error}";
            _update.IsEnabled = false;
            return;
        }
        var release = result.Release!;
        _latest.Text = "最新の版: " + (release.Version is { } v ? ReleaseVersion.Format(v) : release.TagName);
        _status.Text = result.Status switch
        {
            UpdateStatus.Available => "新しい版があります。「更新」でインストーラーを落として入れ替えます（設定・タグ・タブはそのまま）。",
            UpdateStatus.UnknownInstalled => "入っている版が分からないため比べられません。「更新」で最新の版を入れ直せます。",
            UpdateStatus.UpToDate => _services.Updates.Installed.IsDevBuild
                ? "最新です（入っているのは開発版で、最新のリリースより新しい日付です）。"
                : "最新です。",
            _ => release.Setup is null
                ? "最新のリリースにインストーラーが付いていないため、更新できません。"
                : "最新のリリースの版の形式を読めないため、更新できません。",
        };
        _update.IsEnabled = result.CanUpdate;
        ShowNotes(release);
    }

    private void ShowNotes(ReleaseInfo release)
    {
        var text = string.IsNullOrWhiteSpace(release.Body) ? "（このリリースに説明はありません）" : release.Body;
        try
        {
            var renderer = new MarkdownFlowRenderer(UpdateService.DownloadDirectory, OpenWebLink);
            _notes.Document = renderer.Render(MarkdownFlowRenderer.Parse(text));
        }
        catch (Exception ex)
        {
            AppLog.Error("リリースの本文を表示できません", ex);
            _notes.Document = new FlowDocument(new Paragraph(new Run(text)));
        }
    }

    /// <summary>リリースの本文のリンクは http(s) だけ既定のブラウザーで開く。</summary>
    private static void OpenWebLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error($"リンクを開けません: {url}", ex);
        }
    }

    private async Task UpdateAsync()
    {
        if (_result?.Release?.Setup is not { } asset || _work is not null) return;
        _update.IsEnabled = false;
        _close.Content = "取り消し";
        _progress.Visibility = Visibility.Visible;
        _progressScale.ScaleX = 0;
        _status.Text = "インストーラーを落としています…";
        _work = new CancellationTokenSource();
        string? setupPath = null;
        try
        {
            var progress = new Progress<(long Received, long? Total)>(p =>
            {
                _progressScale.ScaleX = p.Total is > 0 ? Math.Clamp((double)p.Received / p.Total.Value, 0, 1) : 0;
                _progressText.Text = p.Total is > 0 ? $"{Mb(p.Received)} / {Mb(p.Total.Value)}" : Mb(p.Received);
            });
            setupPath = await Task.Run(() => _services.Updates.DownloadSetupAsync(asset, progress, _work.Token));
        }
        catch (OperationCanceledException)
        {
            _status.Text = "取り消しました。";
        }
        catch (InvalidDataException ex)
        {
            _status.Text = $"落としたインストーラーを照合できなかったため、更新を止めました: {ex.Message}";
        }
        catch (Exception ex)
        {
            AppLog.Error("インストーラーの取得に失敗", ex);
            _status.Text = $"インストーラーを落とせませんでした（{ex.Message}）。";
        }
        finally
        {
            _work.Dispose();
            _work = null;
            _close.Content = "閉じる";
        }

        if (setupPath is null)
        {
            _progress.Visibility = Visibility.Hidden;
            _progressText.Text = " ";
            _update.IsEnabled = _result?.CanUpdate == true;
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(setupPath, "--update") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(setupPath)! });
        }
        catch (Exception ex)
        {
            AppLog.Error("インストーラーを起動できません", ex);
            _status.Text = $"インストーラーを起動できませんでした（{ex.Message}）。";
            _update.IsEnabled = true;
            return;
        }
        AppLog.Info($"更新: インストーラーを起動して終了します（{_result.Release.TagName}）");
        // 通常の終了（タブ・レイアウトの保存を通る）。インストーラーも起動中の FileDock を閉じに来るが、先に閉じておく
        Application.Current.MainWindow?.Close();
    }

    private static string Mb(long bytes) => (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}
