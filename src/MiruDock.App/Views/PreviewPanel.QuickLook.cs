using System.Windows;
using System.Windows.Media;
using MiruDock.App.ViewModels;
using MiruDock.Shell;

namespace MiruDock.App.Views;

/// <summary>
/// クイックルック（DESIGN 4.15）: クイックルック用のインスタンス（渡された項目を出す。中身を出さない種類は大きなアイコンと名前）と、
/// 開いている間のプレビュー パネルの一時停止。
/// </summary>
public partial class PreviewPanel
{
    private readonly bool _quickLook;
    private FileItemViewModel? _quickLookItem;
    private bool _suspended;

    /// <summary>
    /// クイックルック用: その項目を出す。immediate=false なら選択の変化と同じく 120ms まとめる
    /// （矢印キーを押し続けたときに途中の項目を読み込まない）。
    /// </summary>
    internal void ShowQuickLookItem(FileItemViewModel? item, bool immediate)
    {
        _quickLookItem = item;
        if (!immediate)
        {
            ScheduleUpdate();
            return;
        }
        _debounce.Stop();
        UpdatePreview();
    }

    /// <summary>
    /// 一覧のプレビュー パネル: クイックルックを開いている間 true。再生を一時停止し（同時に鳴らさない）、選択の変化を読み込まない。
    /// false に戻したら、その間に変わった選択を読み直す。
    /// </summary>
    internal bool Suspended
    {
        get => _suspended;
        set
        {
            if (_suspended == value) return;
            _suspended = value;
            if (value)
            {
                _debounce.Stop();
                PausePlayback();
                _gif?.Pause();
            }
            else
            {
                _gif?.Attach(PictureImage);
                if (_dirty) ScheduleUpdate();
            }
        }
    }

    /// <summary>中身を出さない種類: パネルは何も出さない、クイックルックは大きなアイコンと名前。</summary>
    private async Task ShowNoPreviewAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        if (_quickLook) await ShowIconAsync(item, gen, ct);
    }

    private async Task ShowIconAsync(FileItemViewModel item, int gen, CancellationToken ct)
    {
        IconNameText.Text = item.Name;
        IconPanel.Visibility = Visibility.Visible;
        ImageSource? icon;
        try
        {
            // シェルの大きな画像（サムネイルが無ければその種類の大きなアイコン）
            var dpi = VisualTreeHelper.GetDpi(this);
            icon = await _services.Thumbnails.GetThumbnailAsync(item.FullPath, (int)Math.Ceiling(IconImage.Width * dpi.DpiScaleX), ct);
            if (icon is null && IsCurrent(gen)) icon = await _services.Icons.GetIconAsync(item.FullPath, item.IsDirectory, IconSize.Large);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (IsCurrent(gen)) IconImage.Source = icon;
    }

    private void ClearIcon()
    {
        IconPanel.Visibility = Visibility.Collapsed;
        IconImage.Source = null;
        IconNameText.Text = string.Empty;
    }
}
