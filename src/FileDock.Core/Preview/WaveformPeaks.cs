namespace FileDock.Core.Preview;

/// <summary>
/// 音声の波形（全体のピーク）を、決まった数のバケットに集める（DESIGN 4.14）。
/// 長さ（フレーム数）が分かっていればその比で振り分け、分からなければ（推定より長かったら）最後のバケットに寄せる。
/// チャンネルは合成（各フレームの全チャンネルの絶対値の最大）。
/// </summary>
public sealed class WaveformPeakBuilder
{
    private readonly float[] _peaks;
    private readonly int _channels;
    private readonly long _totalFrames;
    private long _frame;
    private int _channel;
    private float _framePeak;

    /// <param name="bucketCount">バケット数（1 以上）。</param>
    /// <param name="channels">インターリーブのチャンネル数（1 以上）。</param>
    /// <param name="totalFrames">全フレーム数の見込み（0 以下なら不明。そのときは全体が 1 つのバケットになる）。</param>
    public WaveformPeakBuilder(int bucketCount, int channels, long totalFrames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bucketCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        _peaks = new float[bucketCount];
        _channels = channels;
        _totalFrames = totalFrames;
    }

    /// <summary>今までに入れたフレーム数。</summary>
    public long Frames => _frame;

    /// <summary>インターリーブされたサンプル（-1〜1）を足す。区切りはフレームの途中でもよい。</summary>
    public void Add(ReadOnlySpan<float> samples)
    {
        foreach (var s in samples)
        {
            var a = s < 0 ? -s : s;
            if (float.IsNaN(a)) a = 0;
            if (a > _framePeak) _framePeak = a;
            if (++_channel < _channels) continue;
            _channel = 0;
            var bucket = BucketOf(_frame);
            if (_framePeak > _peaks[bucket]) _peaks[bucket] = _framePeak;
            _framePeak = 0;
            _frame++;
        }
    }

    private int BucketOf(long frame)
    {
        if (_totalFrames <= 0) return 0;
        var b = (long)((double)frame / _totalFrames * _peaks.Length);
        return (int)Math.Clamp(b, 0, _peaks.Length - 1);
    }

    /// <summary>
    /// 0〜1 のピーク列。推定より短く終わったら、実際に入った分だけに切り詰める（末尾が平らに見えないように）。
    /// </summary>
    public float[] Build()
    {
        if (_totalFrames <= 0 || _frame == 0) return _frame == 0 ? [] : [Math.Min(_peaks[0], 1f)];
        var used = _frame >= _totalFrames ? _peaks.Length : Math.Max(1, BucketOf(_frame - 1) + 1);
        var result = new float[used];
        for (var i = 0; i < used; i++) result[i] = Math.Min(_peaks[i], 1f);
        return result;
    }
}
