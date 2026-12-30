using FileDock.App.ViewModels;

namespace FileDock.App.Views;

/// <summary>一覧の ▶ / ■（MediaPlayButton、DESIGN 4.14）からの再生・停止。</summary>
public partial class PreviewPanel
{
    // ▶ で頼まれた項目。選択の反映（120ms まとめる）で表示されたら、自動再生の設定に関係なく再生する
    private string? _playRequestPath;
    private long _playRequestAt;

    /// <summary>
    /// ▶ の頼みが、表示（ShowItem）まで残っていてよい時間。プレビューが隠れたままで表示されなかった頼みが、
    /// 後でプレビューを出したときに（自動再生の設定に関係なく）勝手に再生しないように捨てる。
    /// </summary>
    private const long PlayRequestLifetimeMs = 3000;

    /// <summary>古くなった ▶ の頼みを捨てる。</summary>
    private void ExpirePlayRequest()
    {
        if (_playRequestPath is not null && Environment.TickCount64 - _playRequestAt > PlayRequestLifetimeMs) _playRequestPath = null;
    }

    /// <summary>その項目を選んで再生する（MainWindow がプレビューを表示してから呼ぶ）。</summary>
    internal void RequestPlay(FolderView view, FileItemViewModel item)
    {
        if (!ReferenceEquals(_tabs.ActiveFolderView, view)) _tabs.ActivateTab(view);
        _playRequestPath = item.FullPath;
        _playRequestAt = Environment.TickCount64;
        view.SelectForPlayback(item);
        // 既にこの項目を表示していれば、選択は変わらないので、ここで再生する
        if (ReferenceEquals(item, _item) && _mediaPath is not null) ConsumePlayRequest();
        else ScheduleUpdate();
    }

    /// <summary>キャプチャ用: 再生位置を秒で移す。</summary>
    internal void SeekForCapture(double seconds)
    {
        if (_mediaPath is null) return;
        Seek(seconds);
        UpdatePosition();
    }

    /// <summary>キャプチャ用: 遅い速さで再生する（1 コマずつ描く間に、再生が先へ進まないように）。</summary>
    internal void StartSlowPlaybackForCapture(double rate)
    {
        if (!_isPlaying) Play();
        Media.SpeedRatio = rate;
    }

    /// <summary>キャプチャ用: 動画・音声を開き終えた（出していなければ true）。</summary>
    internal bool IsMediaReadyForCapture => _mediaPath is null || _mediaOpened;

    internal TimeSpan PlaybackPositionForCapture => _player.Position;

    internal void UpdatePositionForCapture() => UpdatePosition();

    /// <summary>一覧の ■: 再生を止める（位置はそのまま）。</summary>
    internal void StopFromList() => PausePlayback();

    /// <summary>今表示しようとしているのが ▶ で頼まれた項目なら true（頼みは使い切る）。</summary>
    private bool TakePlayRequest(string path)
    {
        if (_playRequestPath is not { } requested) return false;
        _playRequestPath = null;
        return string.Equals(requested, path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>表示中のメディアが ▶ で頼まれた項目なら再生する。</summary>
    private void ConsumePlayRequest()
    {
        if (_mediaPath is not { } path || !TakePlayRequest(path)) return;
        if (!_isPlaying) Play();
    }
}
