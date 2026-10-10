using System.IO;
using FileDock.Core.Preview;
using NAudio.Wave;

namespace FileDock.App.Services;

/// <summary>音声の波形（0〜1 のピーク列）と長さ。</summary>
public sealed record WaveformData(float[] Peaks, TimeSpan Duration);

/// <summary>
/// 音声ファイルの波形を作る（DESIGN 4.14）。NAudio の MediaFoundationReader（Media Foundation で読める形式:
/// mp3 wav m4a aac wma flac など）で全体をデコードしてピークを集める。呼び出したスレッドで同期的に動く（UI からは Task.Run で）。
/// 結果はパス + サイズ + 更新日時をキーにキャッシュする。読めなければ null。
/// </summary>
public static class WaveformDecoder
{
    /// <summary>ピークのバケット数（パネル幅の 1〜2 倍程度）。</summary>
    public const int DefaultBuckets = 1600;

    private const int CacheCapacity = 64;
    private static readonly object CacheLock = new();
    private static readonly LinkedList<(string Key, WaveformData Value)> CacheOrder = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, WaveformData Value)>> CacheMap = new(StringComparer.OrdinalIgnoreCase);

    public static WaveformData? Load(string path, CancellationToken cancellationToken, int buckets = DefaultBuckets)
    {
        string key;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{buckets}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        if (TryGetCached(key, out var cached)) return cached;

        var result = Decode(path, buckets, cancellationToken);
        if (result is not null) AddCached(key, result);
        return result;
    }

    /// <summary>キャッシュを使わずにデコードする（テスト用にも公開）。</summary>
    internal static WaveformData? Decode(string path, int buckets, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings
            {
                RequestFloatOutput = true,
                SingleReaderObject = true,
                RepositionInRead = false,
            });
            var format = reader.WaveFormat;
            var channels = Math.Max(1, format.Channels);
            var totalFrames = format.BlockAlign > 0 ? reader.Length / format.BlockAlign : 0;
            var builder = new WaveformPeakBuilder(buckets, channels, totalFrames);
            var samples = reader.ToSampleProvider();
            var buffer = new float[format.SampleRate * channels / 4 + channels]; // 約 0.25 秒ずつ
            int read;
            while ((read = samples.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                builder.Add(buffer.AsSpan(0, read));
            }
            var duration = format.SampleRate > 0 ? TimeSpan.FromSeconds((double)builder.Frames / format.SampleRate) : reader.TotalTime;
            return new WaveformData(builder.Build(), duration);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 読めない形式・壊れたファイル: 波形なし（操作部だけ）
            AppLog.Info($"波形を作れません: {path}: {ex.Message}");
            return null;
        }
    }

    private static bool TryGetCached(string key, out WaveformData? value)
    {
        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var node))
            {
                CacheOrder.Remove(node);
                CacheOrder.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    private static void AddCached(string key, WaveformData value)
    {
        lock (CacheLock)
        {
            if (CacheMap.ContainsKey(key)) return;
            CacheMap[key] = CacheOrder.AddFirst((key, value));
            while (CacheMap.Count > CacheCapacity && CacheOrder.Last is { } last)
            {
                CacheOrder.RemoveLast();
                CacheMap.Remove(last.Value.Key);
            }
        }
    }
}
