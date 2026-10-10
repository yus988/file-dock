using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.Core.FileSystem;
using FileDock.Core.Text;

namespace FileDock.App.Views;

/// <summary>
/// プレビューのフォルダ（DESIGN 4.14）: 中身の合計サイズ（再帰）とファイル数・フォルダー数。
/// UI スレッド外で数え上げ、途中経過を出す。選択が変わったら取り消す。結果はセッション中キャッシュ（フォルダの更新日時で無効）。
/// </summary>
public partial class PreviewPanel
{
    private static readonly FolderSizeCache FolderSizes = new();
    private static readonly Brush CountingBrush = CreateFrozen(Color.FromRgb(0x8A, 0x8A, 0x8A));
    private static readonly Brush DoneBrush = CreateFrozen(Color.FromRgb(0x1F, 0x1F, 0x1F));

    private string? _folderCountingPath;

    /// <summary>数えている間にフォルダ自体が更新された（直下の追加・削除）。数え終わったら少し待って数え直す。</summary>
    private bool _folderRecountPending;
    private DispatcherTimer? _folderRecountTimer;

    /// <summary>数え直しまでの待ち。中身が次々に変わるフォルダで、数え上げを何度も最初からやり直さないように。</summary>
    private static readonly TimeSpan FolderRecountDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 表示中のフォルダの更新（監視）を受けた。数えている途中なら取り消さずに、数え終わってから数え直す。
    /// 受け取ったら true（呼び出し側は読み直さない）。
    /// </summary>
    private bool DeferFolderReload(string path)
    {
        if (_folderCountingPath is null || !string.Equals(_folderCountingPath, path, StringComparison.OrdinalIgnoreCase)) return false;
        _folderRecountPending = true;
        return true;
    }

    private void ScheduleFolderRecount()
    {
        _folderRecountTimer ??= CreateFolderRecountTimer();
        _folderRecountTimer.Stop();
        _folderRecountTimer.Start();
    }

    private DispatcherTimer CreateFolderRecountTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = FolderRecountDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (FolderPanel.Visibility != Visibility.Visible) return;
            _forceReload = true;
            ScheduleUpdate();
        };
        return timer;
    }

    /// <summary>数え上げでフォルダを開いている間だけ、そのパス。</summary>
    private string? FolderBusyPath => _folderCountingPath;

    /// <summary>キャプチャ用: 途中経過のまま止める（数え上げは進めるが表示を更新しない）。</summary>
    internal bool FreezeFolderProgressForCapture { get; set; }

    private async Task ShowFolderAsync(string path, int gen, CancellationToken ct)
    {
        _shownKind = null;
        FolderPanel.Visibility = Visibility.Visible;
        ShowFolderProgress(FolderSizeResult.Empty);

        DateTime? stamp = null;
        try
        {
            stamp = await Task.Run(() => Directory.GetLastWriteTimeUtc(path), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 更新日時が読めなければキャッシュを使わずに数える
        }
        if (!IsCurrent(gen)) return;
        if (stamp is { } s && FolderSizes.TryGet(path, s, out var cachedResult))
        {
            ShowFolderResult(cachedResult);
            return;
        }

        var progress = new Progress<FolderSizeResult>(p =>
        {
            // 数え終わった後に届いた途中経過で結果を上書きしない
            if (IsCurrent(gen) && _folderCountingPath is not null && !FreezeFolderProgressForCapture) ShowFolderProgress(p);
        });
        _folderCountingPath = path;
        FolderSizeResult result;
        try
        {
            result = await Task.Run(() => FolderSizeCalculator.Calculate(path, progress, TimeSpan.FromMilliseconds(150), ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (IsCurrent(gen)) _folderCountingPath = null;
        }
        if (!IsCurrent(gen)) return;
        if (stamp is { } stampUtc) FolderSizes.Set(path, stampUtc, result);
        if (FreezeFolderProgressForCapture) return;
        ShowFolderResult(result);
        if (_folderRecountPending)
        {
            _folderRecountPending = false;
            ScheduleFolderRecount();
        }
    }

    private void ShowFolderProgress(FolderSizeResult p)
    {
        FolderSizeText.Text = SizeFormatter.FormatShort(p.Bytes);
        FolderSizeText.Foreground = CountingBrush;
        FolderCountsText.Text = "計算中… " + FolderSizeCalculator.FormatProgress(p);
        FolderNoteText.Text = " ";
    }

    private void ShowFolderResult(FolderSizeResult r)
    {
        // ルートを開けなかった
        if (r.Files == 0 && r.Folders == 0 && r.Inaccessible > 0)
        {
            FolderPanel.Visibility = Visibility.Collapsed;
            ShowPlaceholder("フォルダーを開けませんでした");
            return;
        }
        FolderSizeText.Text = SizeFormatter.FormatShort(r.Bytes);
        FolderSizeText.Foreground = DoneBrush;
        FolderCountsText.Text = FolderSizeCalculator.FormatCounts(r);
        var exact = r.Bytes.ToString("N0", CultureInfo.InvariantCulture) + " バイト";
        FolderNoteText.Text = r.Inaccessible > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}・アクセスできないフォルダー {1:N0} 個を除く", exact, r.Inaccessible)
            : exact;
    }

    private void ClearFolder()
    {
        _folderCountingPath = null;
        _folderRecountPending = false;
        _folderRecountTimer?.Stop();
        FolderPanel.Visibility = Visibility.Collapsed;
        FolderSizeText.Text = string.Empty;
        FolderCountsText.Text = string.Empty;
        FolderNoteText.Text = " ";
    }
}
