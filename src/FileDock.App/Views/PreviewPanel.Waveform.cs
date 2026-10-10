using System.Windows;
using FileDock.App.Services;

namespace FileDock.App.Views;

/// <summary>プレビューの音声の波形（DESIGN 4.14）: UI スレッド外で計算、再生位置の縦線、クリック・ドラッグでシークして再生。</summary>
public partial class PreviewPanel
{
    private string? _waveformPath;
    private bool _waveformLoading;
    private TimeSpan? _waveformDuration;

    /// <summary>波形の計算でファイルを読んでいる間だけ、そのパス。</summary>
    private string? WaveformBusyPath => _waveformLoading ? _waveformPath : null;

    /// <summary>波形が出ているか（キャプチャ・確認用）。</summary>
    internal bool HasWaveform => Waveform.Visibility == Visibility.Visible && Waveform.Peaks.Length > 0;

    private void InitializeWaveform()
    {
        Waveform.Seeking += (_, fraction) => ShowWaveformSeek(fraction);
        Waveform.SeekCompleted += (_, fraction) => SeekFromWaveform(fraction);
    }

    private void StartWaveform(string path, int gen, CancellationToken ct)
    {
        _waveformPath = path;
        _waveformLoading = true;
        _ = LoadWaveformAsync(path, gen, ct);
    }

    private async Task LoadWaveformAsync(string path, int gen, CancellationToken ct)
    {
        WaveformData? waveform;
        try
        {
            waveform = await Task.Run(() => WaveformDecoder.Load(path, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (IsCurrent(gen)) _waveformLoading = false;
        }
        if (!IsCurrent(gen) || waveform is null || waveform.Peaks.Length == 0) return;
        _waveformDuration = waveform.Duration;
        Waveform.Peaks = waveform.Peaks;
        Waveform.Position = CurrentFraction();
        Waveform.Visibility = Visibility.Visible;
        // 再生エンジンがまだ長さを読んでいなければ、波形の長さでシークできるようにする
        if (!SeekSlider.IsEnabled && waveform.Duration > TimeSpan.Zero)
        {
            SetSeekRange(waveform.Duration.TotalSeconds);
            UpdateTimeText(_parkedAt ?? TimeSpan.Zero, waveform.Duration);
        }
    }

    private void ClearWaveform()
    {
        _waveformPath = null;
        _waveformLoading = false;
        _waveformDuration = null;
        Waveform.Peaks = [];
        Waveform.Position = -1;
        Waveform.Visibility = Visibility.Collapsed;
    }

    private void SetWaveformPlayhead(double fraction)
    {
        if (Waveform.Visibility == Visibility.Visible) Waveform.Position = fraction;
    }

    /// <summary>今の再生位置の比（長さが分からなければ 0）。</summary>
    private double CurrentFraction()
    {
        var total = SeekSlider.IsEnabled ? SeekSlider.Maximum : _waveformDuration?.TotalSeconds ?? 0;
        if (total <= 0) return 0;
        var position = _parkedAt?.TotalSeconds ?? (_mediaOpened ? Media.Position.TotalSeconds : 0);
        return Math.Clamp(position / total, 0, 1);
    }

    private double TotalSeconds() => SeekSlider.IsEnabled ? SeekSlider.Maximum : _waveformDuration?.TotalSeconds ?? 0;

    /// <summary>ドラッグ中: 時刻の表示だけ追従させる（離したときにシークして再生）。</summary>
    private void ShowWaveformSeek(double fraction)
    {
        var total = TotalSeconds();
        if (total <= 0) return;
        TimeText.Text = $"{Core.Preview.PreviewFormat.Duration(TimeSpan.FromSeconds(fraction * total))} / {Core.Preview.PreviewFormat.Duration(TimeSpan.FromSeconds(total))}";
    }

    /// <summary>キャプチャ用: 波形をクリックしたのと同じ。</summary>
    internal void ClickWaveformForCapture(double fraction)
    {
        Waveform.Position = fraction;
        SeekFromWaveform(fraction);
    }

    private void SeekFromWaveform(double fraction)
    {
        if (_mediaPath is null) return;
        var total = TotalSeconds();
        if (total <= 0) return;
        if (!SeekSlider.IsEnabled) SetSeekRange(total);
        var seconds = fraction * total;
        // 手放している（止まっている）ときは位置を覚えて、再生で開き直してからそこへ
        Seek(seconds);
        if (!_mediaOpened && _parkedAt is null) _parkedAt = TimeSpan.FromSeconds(seconds);
        _updatingSeek = true;
        SeekSlider.Value = Math.Clamp(seconds, 0, SeekSlider.Maximum);
        _updatingSeek = false;
        if (!_isPlaying) Play();
    }
}
