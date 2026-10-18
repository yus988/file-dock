using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.Core.Preview;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの動画・音声（再生 / 一時停止・シークバー・ミュート・音量）。再生は MediaElement、開けなければ WinRT の MediaPlayer で
/// 開き直す（PreviewPlayers.cs。2026-10-18: iPhone の空間オーディオ付きの .mov が MediaElement で開けなかった）。
/// </summary>
public partial class PreviewPanel
{
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";
    private const string VolumeGlyph = "";
    private const string MuteGlyph = "";

    private static readonly Brush VideoBackground = CreateFrozen(Color.FromRgb(0x14, 0x14, 0x14));

    private DispatcherTimer _positionTimer = null!;
    private DispatcherTimer _volumeSaveTimer = null!;
    private string? _mediaPath;
    private PreviewKind _mediaKind;
    private int _mediaGeneration;
    private bool _isPlaying;
    private bool _mediaOpened;
    private bool _updatingSeek;
    private bool _seekDragging;
    private bool _resumeAfterSeek;
    // 止まっている間はファイルを閉じて手放す（再生エンジンのハンドルは他のプロセスの書き込みを拒むので、
    // 選んだままだと別のアプリでの上書き保存・同名の置き換えが失敗する）。再生でここから開き直す
    private TimeSpan? _parkedAt;

    private WpfPreviewPlayer _wpfPlayer = null!;
    private WinRtPreviewPlayer _winRtPlayer = null!;
    // 今使っている再生エンジン（開くたびに MediaElement から始める）
    private IPreviewPlayer _player = null!;

    /// <summary>再生中か（キャプチャ・確認用）。</summary>
    internal bool IsPlaying => _isPlaying;

    /// <summary>開いているメディアのパス（無ければ null）。</summary>
    internal string? MediaPath => _mediaPath;

    /// <summary>WinRT の再生で開き直したか（キャプチャ・確認用）。</summary>
    internal bool IsFallbackPlayer => ReferenceEquals(_player, _winRtPlayer);

    private void InitializeMedia()
    {
        _positionTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        _positionTimer.Tick += (_, _) => UpdatePosition();
        _volumeSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(600) };
        _volumeSaveTimer.Tick += (_, _) =>
        {
            _volumeSaveTimer.Stop();
            var volume = VolumeSlider.Value;
            var muted = _player.IsMuted;
            if (Math.Abs(_services.Settings.PreviewVolume - volume) < 0.001 && _services.Settings.PreviewMuted == muted) return;
            _services.UpdateSettings(s =>
            {
                s.PreviewVolume = volume;
                s.PreviewMuted = muted;
            });
        };

        _wpfPlayer = new WpfPreviewPlayer(Media);
        _winRtPlayer = new WinRtPreviewPlayer(FallbackVideo, Dispatcher);
        _player = _wpfPlayer;
        foreach (var player in new IPreviewPlayer[] { _wpfPlayer, _winRtPlayer })
        {
            player.Opened += OnMediaOpened;
            player.Failed += OnMediaFailed;
            player.Ended += OnMediaEnded;
        }

        VolumeSlider.Value = Math.Clamp(_services.Settings.PreviewVolume, 0, 1);
        ApplyVolume(VolumeSlider.Value);
        _player.IsMuted = _services.Settings.PreviewMuted;
        UpdateMuteButton();
        VolumeSlider.ValueChanged += (_, e) =>
        {
            ApplyVolume(e.NewValue);
            if (_player.IsMuted && e.NewValue > 0)
            {
                _player.IsMuted = false;
                UpdateMuteButton();
            }
            QueueVolumeSave();
        };

        SeekSlider.ValueChanged += OnSeekValueChanged;
        SeekSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) =>
        {
            _seekDragging = true;
            _resumeAfterSeek = _isPlaying;
            // ドラッグ中は止めて、位置ごとのコマを表示する（ScrubbingEnabled）
            if (_isPlaying) _player.Pause();
        }));
        SeekSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _seekDragging = false;
            Seek(SeekSlider.Value);
            if (_resumeAfterSeek && _mediaPath is not null) Play();
            _resumeAfterSeek = false;
        }));
    }

    // キャプチャ（検証）モードでは音を出さない。スライダーと保存値はそのままにし、実際の出力音量だけ 0 にする
    private void ApplyVolume(double volume) => _player.Volume = _services.IsCaptureMode ? 0 : volume;

    /// <summary>使う再生エンジンを替える（ミュート・音量を引き継ぎ、映像の描き先を切り替える）。</summary>
    private void UsePlayer(IPreviewPlayer player)
    {
        var muted = _player.IsMuted;
        _player = player;
        _player.IsMuted = muted;
        ApplyVolume(VolumeSlider.Value);
        var fallback = IsFallbackPlayer;
        Media.Visibility = fallback ? Visibility.Collapsed : Visibility.Visible;
        FallbackVideo.Visibility = fallback ? Visibility.Visible : Visibility.Collapsed;
        if (!fallback) _winRtPlayer.ClearPicture();
    }

    /// <summary>今の再生エンジンでファイルを開き、再生するか、最初のコマを出して止めておく。</summary>
    private void OpenWithPlayer(string path, bool play)
    {
        _player.Open(path);
        if (play) Play();
        else _player.Pause();
    }

    private void ShowMedia(string path, PreviewKind kind, int gen, CancellationToken ct)
    {
        _mediaPath = path;
        _mediaKind = kind;
        _mediaGeneration = gen;
        _mediaOpened = false;
        _parkedAt = null;
        // 音声は映像が無いので MediaElement の大きさは 0（再生画面の枠も透明にする）
        VideoFrame.Visibility = Visibility.Visible;
        VideoFrame.Background = kind == PreviewKind.Video ? VideoBackground : Brushes.Transparent;
        // 音声でスクラブを有効にすると再生が先頭で止まったままになる（MediaOpened も来ない）ため、動画だけにする
        _wpfPlayer.ScrubbingEnabled = kind == PreviewKind.Video;
        _winRtPlayer.IsVideo = kind == PreviewKind.Video;
        UsePlayer(_wpfPlayer);
        MediaBar.Visibility = Visibility.Visible;
        SetSeekRange(0);
        UpdateTimeText(TimeSpan.Zero, null);

        // 音声は波形（UI スレッド外で計算。読めなければ操作部だけ）
        if (kind == PreviewKind.Audio) StartWaveform(path, gen, ct);
        // 再生位置の縦線を滑らかに動かすため、音声は細かく更新する
        _positionTimer.Interval = TimeSpan.FromMilliseconds(kind == PreviewKind.Audio ? 50 : 200);

        try
        {
            // 一覧の ▶ で頼まれたものは自動再生の設定に関係なく再生する
            OpenWithPlayer(path, TakePlayRequest(path) || _services.Settings.PreviewAutoPlay);
        }
        catch (Exception ex)
        {
            AppLog.Error("プレビューの再生を開始できません", ex);
            OnMediaFailed(_player, ex.Message);
        }
        _positionTimer.Start();
    }

    /// <summary>再生を止めてファイルを閉じる（操作部も隠す）。</summary>
    private void StopMedia()
    {
        _positionTimer?.Stop();
        if (_mediaPath is null && Media.Source is null) return;
        try
        {
            _player.Close();
        }
        catch (Exception ex)
        {
            AppLog.Error("プレビューの再生を止められません", ex);
        }
        _mediaPath = null;
        _mediaOpened = false;
        _parkedAt = null;
        _isPlaying = false;
        _seekDragging = false;
        VideoFrame.Visibility = System.Windows.Visibility.Collapsed;
        MediaBar.Visibility = Visibility.Collapsed;
        UpdatePlayButton();
    }

    /// <summary>ウィンドウの最小化などで一時停止する（表示は残す）。</summary>
    internal void PausePlayback()
    {
        if (!_isPlaying) return;
        _player.Pause();
        _isPlaying = false;
        UpdatePlayButton();
        // 音声は止めたら手放す（動画は止めたコマを表示しておくため開いたまま）
        if (_mediaKind == PreviewKind.Audio) Park(_player.Position);
    }

    /// <summary>止まっているメディアを閉じてファイルを手放す（表示と位置は残す）。</summary>
    private void Park(TimeSpan position)
    {
        if (_mediaPath is null || !_mediaOpened || _isPlaying) return;
        try
        {
            _player.Close();
        }
        catch (Exception ex)
        {
            AppLog.Error("プレビューの再生を止められません", ex);
        }
        _mediaOpened = false;
        _parkedAt = position;
        UpdateTimeText(position, SeekSlider.IsEnabled ? TimeSpan.FromSeconds(SeekSlider.Maximum) : null);
    }

    private void Play()
    {
        // 手放していたら開き直す（位置は MediaOpened で戻す）
        if (_parkedAt is not null && _mediaPath is { } path) _player.Open(path);
        _player.Play();
        _isPlaying = true;
        UpdatePlayButton();
    }

    internal void TogglePlayPause()
    {
        if (_mediaPath is null) return;
        if (_isPlaying) PausePlayback();
        else Play();
    }

    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlayPause();

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        _player.IsMuted = !_player.IsMuted;
        UpdateMuteButton();
        QueueVolumeSave();
    }

    private void QueueVolumeSave()
    {
        _volumeSaveTimer.Stop();
        _volumeSaveTimer.Start();
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _player) || _mediaPath is null || _mediaGeneration != _generation) return;
        _mediaOpened = true;
        if (_parkedAt is { } resumeAt)
        {
            // 手放した後の開き直し: 長さ・大きさは表示済み。位置だけ戻す
            _parkedAt = null;
            _player.Position = resumeAt;
            UpdatePosition();
            // 開き直している間に止められた（Space・一覧の ■・最小化）: もう一度手放す
            if (_mediaKind == PreviewKind.Audio && !_isPlaying) Park(resumeAt);
            return;
        }
        var duration = _player.Duration;
        SetSeekRange(duration?.TotalSeconds ?? 0);
        UpdatePosition();
        // 自動再生しない音声は、長さを読んだら手放す
        if (_mediaKind == PreviewKind.Audio && !_isPlaying) Park(TimeSpan.Zero);
    }

    private void OnMediaFailed(object? sender, string? message)
    {
        if (!ReferenceEquals(sender, _player) || _mediaPath is not { } path || _mediaGeneration != _generation) return;
        var fromWpf = ReferenceEquals(sender, _wpfPlayer);
        AppLog.Info($"プレビューで再生できません（{(fromWpf ? "MediaElement" : "WinRT")}）: {path}: {message}");
        if (fromWpf)
        {
            // WinRT の再生で開き直す（再生中かはそのまま）。MediaElement は開いて 2 秒ほど再生してから失敗することがあるので、
            // 開けていた場合はその位置から続ける（開き直しの OnMediaOpened が _parkedAt の位置へ戻す）
            try
            {
                if (_mediaOpened && _parkedAt is null && _wpfPlayer.Position > TimeSpan.Zero) _parkedAt = _wpfPlayer.Position;
                _mediaOpened = false;
                _wpfPlayer.Close();
                UsePlayer(_winRtPlayer);
                _player.Open(path);
                if (_isPlaying) _player.Play();
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error("プレビューを WinRT の再生で開けません", ex);
            }
        }
        StopMedia();
        ClearWaveform();
        ShowMessage("この形式は再生できません");
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _player)) return;
        // 終わったら先頭で止めて、ファイルを手放す
        _player.Stop();
        _isPlaying = false;
        UpdatePlayButton();
        UpdatePosition();
        Park(TimeSpan.Zero);
    }

    // ---- シークバー ----

    private void SetSeekRange(double seconds)
    {
        _updatingSeek = true;
        SeekSlider.Maximum = Math.Max(seconds, 0.001);
        SeekSlider.Value = 0;
        SeekSlider.IsEnabled = seconds > 0;
        SeekSlider.SmallChange = 1;
        SeekSlider.LargeChange = Math.Max(1, seconds / 10);
        _updatingSeek = false;
    }

    private void OnSeekValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSeek || _mediaPath is null) return;
        Seek(e.NewValue);
    }

    private void Seek(double seconds)
    {
        if (_parkedAt is not null)
        {
            // 手放している間は位置だけ覚えて、次の再生でそこから
            _parkedAt = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, SeekSlider.Maximum));
            UpdateTimeText(_parkedAt.Value, SeekSlider.IsEnabled ? TimeSpan.FromSeconds(SeekSlider.Maximum) : null);
            return;
        }
        if (!_mediaOpened) return;
        _player.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, SeekSlider.Maximum));
        UpdateTimeText(_player.Position, _player.Duration);
    }

    private void UpdatePosition()
    {
        // 波形をドラッグ中は、時刻の表示をドラッグ位置のままにする（ShowWaveformSeek が書く）
        if (_mediaPath is null || !_mediaOpened || _seekDragging || Waveform.IsDragging) return;
        var position = _player.Position;
        _updatingSeek = true;
        SeekSlider.Value = Math.Clamp(position.TotalSeconds, 0, SeekSlider.Maximum);
        _updatingSeek = false;
        UpdateTimeText(position, _player.Duration);
    }

    private void UpdateTimeText(TimeSpan position, TimeSpan? duration)
    {
        TimeText.Text = $"{PreviewFormat.Duration(position)} / {(duration is { } d ? PreviewFormat.Duration(d) : "-:--")}";
        // 波形の再生位置の縦線（ドラッグ中は指の位置を優先）
        if (duration is { TotalSeconds: > 0 } total) SetWaveformPlayhead(position.TotalSeconds / total.TotalSeconds);
    }

    private void UpdatePlayButton()
    {
        PlayButton.Content = _isPlaying ? PauseGlyph : PlayGlyph;
        PlayButton.ToolTip = _isPlaying ? "一時停止（Space）" : "再生（Space）";
        // 一覧の ▶ / ■ の表示を合わせる
        MediaPlaybackHub.SetPlaying(_isPlaying ? _mediaPath : null);
    }

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void UpdateMuteButton()
    {
        MuteButton.Content = _player.IsMuted ? MuteGlyph : VolumeGlyph;
        MuteButton.ToolTip = _player.IsMuted ? "ミュートを解除" : "ミュート";
    }
}
