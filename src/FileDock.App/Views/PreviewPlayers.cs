using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.Core.Preview;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Storage;
using WinRtPlayer = Windows.Media.Playback.MediaPlayer;

namespace FileDock.App.Views;

/// <summary>
/// プレビューの再生エンジン（DESIGN 4.14）。MediaElement（WpfPreviewPlayer）で開けないときに WinRT の MediaPlayer
/// （WinRtPreviewPlayer）で開き直す。イベントは UI スレッドで出す。
/// </summary>
internal interface IPreviewPlayer
{
    event EventHandler? Opened;
    event EventHandler<string?>? Failed;
    event EventHandler? Ended;

    /// <summary>ファイルを開く（開けたら Opened、開けなければ Failed）。</summary>
    void Open(string path);

    /// <summary>止めてファイルを手放す。</summary>
    void Close();

    void Play();
    void Pause();

    /// <summary>止めて先頭へ（ファイルは開いたまま）。</summary>
    void Stop();

    TimeSpan Position { get; set; }
    TimeSpan? Duration { get; }
    double Volume { get; set; }
    bool IsMuted { get; set; }
}

/// <summary>MediaElement（WPF の再生）。</summary>
internal sealed class WpfPreviewPlayer : IPreviewPlayer
{
    private readonly MediaElement _media;

    public WpfPreviewPlayer(MediaElement media)
    {
        _media = media;
        _media.MediaOpened += (_, _) => Opened?.Invoke(this, EventArgs.Empty);
        _media.MediaFailed += (_, e) => Failed?.Invoke(this, e.ErrorException?.Message);
        _media.MediaEnded += (_, _) => Ended?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Opened;
    public event EventHandler<string?>? Failed;
    public event EventHandler? Ended;

    public bool ScrubbingEnabled
    {
        set => _media.ScrubbingEnabled = value;
    }

    // ファイル名の "%41" などを文字に戻さない URI（new Uri(path) だと別のファイルを開こうとする）
    public void Open(string path) => _media.Source = PreviewFormat.FileUri(path);

    public void Close()
    {
        if (_media.Source is null) return;
        _media.Stop();
        _media.Close();
        _media.Source = null;
    }

    public void Play() => _media.Play();
    public void Pause() => _media.Pause();
    public void Stop() => _media.Stop();

    public TimeSpan Position
    {
        get => _media.Position;
        set => _media.Position = value;
    }

    public TimeSpan? Duration => _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan : null;

    public double Volume
    {
        get => _media.Volume;
        set => _media.Volume = value;
    }

    public bool IsMuted
    {
        get => _media.IsMuted;
        set => _media.IsMuted = value;
    }
}

/// <summary>
/// WinRT の MediaPlayer（Media Foundation の新しい経路）。MediaElement が開けない動画（iPhone の空間オーディオ（APAC）の
/// トラック付きの .mov など）を開ける。映像はフレームサーバーで 1 コマずつ GPU の面へ写し、縮めて WriteableBitmap に描く
/// （最大 1920x1080。前のコマを描き終えるまで次のコマは捨てる）。開くたびに MediaPlayer を作り直す。
/// </summary>
internal sealed class WinRtPreviewPlayer(Image target, Dispatcher dispatcher) : IPreviewPlayer
{
    private const int MaxWidth = 1920;
    private const int MaxHeight = 1080;

    private WinRtPlayer? _player;
    private MediaSource? _source;
    private Windows.Media.VideoFrame? _surface;
    private WriteableBitmap? _bitmap;
    private byte[] _pixels = [];
    private int _busy;
    private int _openGeneration;
    private bool _video;
    private double _volume = 0.5;
    private bool _muted;

    public event EventHandler? Opened;
    public event EventHandler<string?>? Failed;
    public event EventHandler? Ended;

    /// <summary>映像を描くか（音声だけなら false）。Open の前に決める。</summary>
    public bool IsVideo
    {
        set => _video = value;
    }

    public void Open(string path)
    {
        Close();
        var gen = ++_openGeneration;
        var player = new WinRtPlayer { AutoPlay = false, Volume = _volume, IsMuted = _muted, IsVideoFrameServerEnabled = _video };
        _player = player;
        player.MediaOpened += (_, _) => Post(gen, () => Opened?.Invoke(this, EventArgs.Empty));
        player.MediaFailed += (_, e) => Post(gen, () => Failed?.Invoke(this, e.ErrorMessage));
        player.MediaEnded += (_, _) => Post(gen, () => Ended?.Invoke(this, EventArgs.Empty));
        if (_video) player.VideoFrameAvailable += (p, _) => OnFrameAvailable(p, gen);
        _ = OpenAsync(player, path, gen);
    }

    private async Task OpenAsync(WinRtPlayer player, string path, int gen)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (gen != _openGeneration) return;
            _source = MediaSource.CreateFromStorageFile(file);
            player.Source = _source;
        }
        catch (Exception ex)
        {
            Post(gen, () => Failed?.Invoke(this, ex.Message));
        }
    }

    public void Close()
    {
        _openGeneration++;
        var player = _player;
        _player = null;
        if (player is not null)
        {
            try
            {
                player.Pause();
                player.Source = null;
                player.Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Error("プレビューの再生を止められません", ex);
            }
        }
        _source?.Dispose();
        _source = null;
        _surface?.Dispose();
        _surface = null;
    }

    public void Play() => _player?.Play();
    public void Pause() => _player?.Pause();

    public void Stop()
    {
        if (_player is null) return;
        _player.Pause();
        _player.PlaybackSession.Position = TimeSpan.Zero;
    }

    public TimeSpan Position
    {
        get => _player?.PlaybackSession.Position ?? TimeSpan.Zero;
        set
        {
            if (_player is not null) _player.PlaybackSession.Position = value;
        }
    }

    public TimeSpan? Duration => _player?.PlaybackSession.NaturalDuration is { Ticks: > 0 } d ? d : null;

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = value;
            if (_player is not null) _player.Volume = value;
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (_player is not null) _player.IsMuted = value;
        }
    }

    private void Post(int gen, Action action) => dispatcher.InvokeAsync(() =>
    {
        if (gen == _openGeneration) action();
    });

    // 再生エンジンのスレッドで呼ばれる
    private async void OnFrameAvailable(WinRtPlayer player, int gen)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        var handedOff = false;
        try
        {
            var session = player.PlaybackSession;
            var (w, h) = FitSize((int)session.NaturalVideoWidth, (int)session.NaturalVideoHeight);
            if (w == 0 || gen != _openGeneration) return;
            if (_surface is null || _surface.Direct3DSurface.Description.Width != w || _surface.Direct3DSurface.Description.Height != h)
            {
                _surface?.Dispose();
                _surface = Windows.Media.VideoFrame.CreateAsDirect3D11SurfaceBacked(DirectXPixelFormat.B8G8R8A8UIntNormalized, w, h);
            }
            player.CopyFrameToVideoSurface(_surface.Direct3DSurface);
            using var frame = await SoftwareBitmap.CreateCopyFromSurfaceAsync(_surface.Direct3DSurface, BitmapAlphaMode.Ignore);
            if (_pixels.Length != w * h * 4) _pixels = new byte[w * h * 4];
            frame.CopyToBuffer(_pixels.AsBuffer());
            handedOff = true;
            _ = dispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (gen != _openGeneration) return;
                    if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
                    {
                        _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                        target.Source = _bitmap;
                    }
                    _bitmap.WritePixels(new Int32Rect(0, 0, w, h), _pixels, w * 4, 0);
                }
                finally
                {
                    _busy = 0;
                }
            }, DispatcherPriority.Render);
        }
        catch (Exception ex)
        {
            AppLog.Info($"プレビューのコマを描けません: {ex.Message}");
        }
        finally
        {
            if (!handedOff) _busy = 0;
        }
    }

    /// <summary>縦横比を保って MaxWidth x MaxHeight に収める（拡大はしない）。</summary>
    internal static (int Width, int Height) FitSize(int width, int height)
    {
        if (width <= 0 || height <= 0) return (0, 0);
        var scale = Math.Min(1.0, Math.Min((double)MaxWidth / width, (double)MaxHeight / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>描いたコマを消す（別のファイルに移るとき）。</summary>
    public void ClearPicture()
    {
        _bitmap = null;
        target.Source = null;
    }
}
