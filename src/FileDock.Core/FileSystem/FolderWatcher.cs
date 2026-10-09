using FileDock.Core.Paths;

namespace FileDock.Core.FileSystem;

/// <summary>監視の方式。ステータスバーの「自動更新 / ポーリング / 監視停止」に対応する。</summary>
public enum FolderWatchMode { NotStarted, Watching, Polling, Stopped }

/// <summary>IFolderWatcher の監視状態（FolderWatcher が実装。App は `watcher as IFolderWatcherStatus` で参照する）。</summary>
public interface IFolderWatcherStatus
{
    FolderWatchMode Mode { get; }

    /// <summary>Mode が変わったとき。バックグラウンドスレッドで発火する。</summary>
    event EventHandler? ModeChanged;
}

/// <summary>
/// 1 フォルダ（直下のみ）の変更監視。FileSystemWatcher を使い、ネットワーク上のパスと
/// 監視の開始に失敗したときはポーリングで補う。
/// Changed は同じインスタンスについて同時に発火しない（直列化）。Dispose 後は新たに発火しない。
/// </summary>
public sealed class FolderWatcher : IFolderWatcher, IFolderWatcherStatus
{
    internal static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(150);
    internal static readonly TimeSpan MaxLatency = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan ExistenceCheckInterval = TimeSpan.FromSeconds(2);
    private const int MaxPendingChanges = 5000;

    private readonly Func<TimeSpan> _pollingInterval;
    private readonly bool _forcePolling;
    private readonly object _gate = new();
    private readonly object _raiseGate = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private Timer? _existenceTimer;
    private Timer? _pollTimer;

    private List<FolderChange> _pending = [];
    private bool _pendingRescan;
    private DateTime _firstPendingUtc;
    private (long Count, long Sum, long Xor)? _lastSignature;
    private bool _started;
    private volatile bool _disposed;
    private bool _missingReported;
    private FolderWatchMode _mode = FolderWatchMode.NotStarted;

    /// <param name="folderPath">監視するフォルダ。</param>
    /// <param name="pollingInterval">ポーリング間隔の取得（ポーリングのたびに呼ぶので設定変更が反映される）。null なら 3 秒。</param>
    public FolderWatcher(string folderPath, Func<TimeSpan>? pollingInterval = null)
        : this(folderPath, pollingInterval, forcePolling: false)
    {
    }

    internal FolderWatcher(string folderPath, Func<TimeSpan>? pollingInterval, bool forcePolling)
    {
        ArgumentException.ThrowIfNullOrEmpty(folderPath);
        FolderPath = PathUtil.NormalizeFullPath(folderPath);
        _pollingInterval = pollingInterval ?? (() => TimeSpan.FromSeconds(3));
        _forcePolling = forcePolling;
    }

    public string FolderPath { get; }

    public event EventHandler<FolderChangeBatch>? Changed;

    public event EventHandler? ModeChanged;

    public FolderWatchMode Mode
    {
        get { lock (_gate) return _mode; }
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
            _debounceTimer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);

            if (_forcePolling || PathUtil.IsNetworkPath(FolderPath) || !TryStartWatcher())
            {
                StartPolling();
            }
            else
            {
                _existenceTimer = new Timer(_ => CheckExistence(), null, ExistenceCheckInterval, ExistenceCheckInterval);
            }
        }
        RaiseModeChanged();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _mode = FolderWatchMode.Stopped;
            StopAllLocked();
        }
    }

    // ---- FileSystemWatcher ----

    // _gate を保持して呼ぶ
    private bool TryStartWatcher()
    {
        try
        {
            var w = new FileSystemWatcher(FolderPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                               | NotifyFilters.Size | NotifyFilters.Attributes,
                InternalBufferSize = 64 * 1024,
            };
            w.Created += (_, e) => Enqueue(new FolderChange(FolderChangeKind.Created, e.FullPath));
            w.Deleted += (_, e) => Enqueue(new FolderChange(FolderChangeKind.Deleted, e.FullPath));
            w.Changed += (_, e) => Enqueue(new FolderChange(FolderChangeKind.Changed, e.FullPath));
            w.Renamed += (_, e) => Enqueue(new FolderChange(FolderChangeKind.Renamed, e.FullPath, e.OldFullPath));
            w.Error += OnWatcherError;
            w.EnableRaisingEvents = true;
            _watcher = w;
            _mode = FolderWatchMode.Watching;
            return true;
        }
        catch (Exception)
        {
            _watcher?.Dispose();
            _watcher = null;
            return false;
        }
    }

    private void Enqueue(FolderChange change)
    {
        lock (_gate)
        {
            if (_disposed || _missingReported) return;
            if (!_pendingRescan)
            {
                if (_pending.Count >= MaxPendingChanges)
                {
                    _pendingRescan = true;
                    _pending.Clear();
                }
                else if (change.Kind != FolderChangeKind.Changed || _pending.Count == 0 || _pending[^1] != change)
                {
                    _pending.Add(change);
                }
            }
            ScheduleFlushLocked();
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        var modeChanged = false;
        lock (_gate)
        {
            if (_disposed || _missingReported || !ReferenceEquals(sender, _watcher)) return;

            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;

            if (!SafeExists(FolderPath))
            {
                ReportMissingLocked();
                return;
            }

            // バッファあふれ等。取りこぼしがあり得るので再列挙を求め、監視をやり直す
            _pendingRescan = true;
            _pending.Clear();
            if (!TryStartWatcher())
            {
                _existenceTimer?.Dispose();
                _existenceTimer = null;
                StartPolling();
                modeChanged = true;
            }
            ScheduleFlushLocked();
        }
        if (modeChanged) RaiseModeChanged();
    }

    // _gate を保持して呼ぶ
    private void ScheduleFlushLocked()
    {
        var now = DateTime.UtcNow;
        if (_firstPendingUtc == default) _firstPendingUtc = now;
        var deadline = _firstPendingUtc + MaxLatency;
        var due = now + DebounceDelay;
        if (due > deadline) due = deadline;
        var delay = due - now;
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        _debounceTimer?.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void Flush()
    {
        FolderChangeBatch? batch;
        lock (_gate)
        {
            if (_disposed || _missingReported) return;
            if (_pending.Count == 0 && !_pendingRescan) return;

            if (!SafeExists(FolderPath))
            {
                ReportMissingLocked();
                return;
            }
            batch = new FolderChangeBatch(FolderPath, _pendingRescan ? [] : _pending, _pendingRescan, false);
            _pending = [];
            _pendingRescan = false;
            _firstPendingUtc = default;
        }
        Raise(batch);
    }

    private void CheckExistence()
    {
        lock (_gate)
        {
            if (_disposed || _missingReported) return;
            if (!SafeExists(FolderPath)) ReportMissingLocked();
        }
    }

    // ---- ポーリング ----

    // _gate を保持して呼ぶ
    private void StartPolling()
    {
        _mode = FolderWatchMode.Polling;
        _lastSignature = null;
        _pollTimer = new Timer(_ => Poll(), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private void Poll()
    {
        if (_disposed) return;

        (long, long, long)? signature = null;
        var missing = false;
        try
        {
            if (SafeExists(FolderPath)) signature = ComputeSignature(FolderPath);
            else missing = true;
        }
        catch (Exception)
        {
            // 一時的な読み取り失敗（ネットワーク切断等）は次回に回す
        }

        FolderChangeBatch? batch = null;
        lock (_gate)
        {
            if (_disposed || _missingReported) return;
            if (missing)
            {
                ReportMissingLocked();
                return;
            }
            if (signature is { } sig)
            {
                if (_lastSignature is { } last && last != sig)
                    batch = new FolderChangeBatch(FolderPath, [], true, false);
                _lastSignature = sig;
            }
            var interval = SafeInterval();
            _pollTimer?.Change(interval, Timeout.InfiniteTimeSpan);
        }
        if (batch is not null) Raise(batch);
    }

    private TimeSpan SafeInterval()
    {
        try
        {
            var t = _pollingInterval();
            return t < TimeSpan.FromMilliseconds(500) ? TimeSpan.FromMilliseconds(500) : t;
        }
        catch (Exception)
        {
            return TimeSpan.FromSeconds(3);
        }
    }

    /// <summary>名前・サイズ・更新日時から順序に依存しない署名を作る。</summary>
    internal static (long Count, long Sum, long Xor) ComputeSignature(string folderPath)
    {
        long count = 0, sum = 0, xor = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var info in new DirectoryInfo(folderPath).EnumerateFileSystemInfos("*", options))
        {
            var size = info is FileInfo f ? f.Length : 0;
            var h = Mix(StringComparer.OrdinalIgnoreCase.GetHashCode(info.Name), size, info.LastWriteTimeUtc.Ticks);
            count++;
            sum = unchecked(sum + h);
            xor ^= h;
        }
        return (count, sum, xor);
    }

    private static long Mix(int nameHash, long size, long ticks)
    {
        unchecked
        {
            var h = (ulong)(uint)nameHash * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)size + 0x632BE59BD9B4E019UL + (h << 6) + (h >> 2);
            h ^= (ulong)ticks + 0x85EBCA77C2B2AE63UL + (h << 6) + (h >> 2);
            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;
            return (long)h;
        }
    }

    // ---- 共通 ----

    // _gate を保持して呼ぶ。以後は何も発火しない（消失の通知 1 回を除く）。
    private void ReportMissingLocked()
    {
        _missingReported = true;
        _mode = FolderWatchMode.Stopped;
        StopAllLocked();
        var batch = new FolderChangeBatch(FolderPath, [], false, true);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Raise(batch);
            RaiseModeChanged();
        });
    }

    // _gate を保持して呼ぶ
    private void StopAllLocked()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        _debounceTimer?.Dispose();
        _debounceTimer = null;
        _existenceTimer?.Dispose();
        _existenceTimer = null;
        _pollTimer?.Dispose();
        _pollTimer = null;
        _pending = [];
        _pendingRescan = false;
    }

    private void Raise(FolderChangeBatch batch)
    {
        // 発火を直列化する。購読側は UI スレッドへ BeginInvoke で戻すこと（Invoke で待つと Dispose と競合しうる）
        lock (_raiseGate)
        {
            if (_disposed) return;
            try
            {
                Changed?.Invoke(this, batch);
            }
            catch (Exception)
            {
                // 購読側の例外で監視スレッド（タイマー）を落とさない
            }
        }
    }

    private void RaiseModeChanged()
    {
        if (_disposed) return;
        try
        {
            ModeChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // 購読側の例外で監視を止めない
        }
    }

    private static bool SafeExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
