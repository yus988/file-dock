using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Services;

/// <summary>一覧の ▶ で再生を頼まれた項目（その項目を選んだタブと一緒に）。</summary>
public sealed record MediaPlayRequest(FolderView View, FileItemViewModel Item);

/// <summary>
/// 一覧の ▶ / ■ ボタン（MediaPlayButton）とプレビュー パネルの橋渡し（DESIGN 4.14）。
/// プレビューは再生状態が変わるたびに SetPlaying を呼び、ボタンは PlayingChanged で ▶ / ■ を切り替える。
/// ボタンは PlayRequested / StopRequested を出し、MainWindow がプレビューに伝える（隠れていれば表示する）。UI スレッド専用。
/// </summary>
public static class MediaPlaybackHub
{
    /// <summary>再生中のファイル（止まっていれば null）。</summary>
    public static string? PlayingPath { get; private set; }

    /// <summary>キャプチャ用: マウスを載せたのと同じ表示にする項目のパス。</summary>
    public static string? ForcedHoverPath { get; private set; }

    public static event EventHandler? PlayingChanged;

    public static event EventHandler<MediaPlayRequest>? PlayRequested;

    public static event EventHandler? StopRequested;

    public static void SetPlaying(string? path)
    {
        if (string.Equals(PlayingPath, path, StringComparison.OrdinalIgnoreCase)) return;
        PlayingPath = path;
        PlayingChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void RequestPlay(FolderView view, FileItemViewModel item) => PlayRequested?.Invoke(null, new MediaPlayRequest(view, item));

    public static void RequestStop() => StopRequested?.Invoke(null, EventArgs.Empty);

    internal static void SetForcedHover(string? path)
    {
        ForcedHoverPath = path;
        PlayingChanged?.Invoke(null, EventArgs.Empty);
    }

    public static bool IsPlaying(string path) => PlayingPath is { } p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase);
}
