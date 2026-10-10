using System.IO;
using FileDock.Core.FileSystem;
using FileDock.Core.Paths;

namespace FileDock.App.Services;

/// <summary>
/// フォルダの合計サイズ（再帰）の数え上げを、プレビュー パネル（DESIGN 4.14）とステータスバーの選択の合計（DESIGN 4.3）で共有する。
/// 結果はセッション中キャッシュ（FolderSizeCache。フォルダの更新日時が変わったら無効）。同じフォルダを同時に頼まれたら 1 回だけ数え、
/// 途中経過は頼んだ全員へ渡す。頼んだ全員が取り消したら数え上げも止める。UI スレッドから呼ぶ。
/// </summary>
public sealed class FolderSizeService
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(150);

    private readonly FolderSizeCache _cache = new();
    private readonly Dictionary<string, Job> _running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// path 以下の合計。キャッシュにあればすぐ返す。progress には途中経過を渡す（呼んだスレッドの同期コンテキストで）。
    /// ct で取り消すと OperationCanceledException。ファイル操作のために数え上げを止めたとき（CancelOverlapping）も OperationCanceledException。
    /// </summary>
    public async Task<FolderSizeResult> GetAsync(string path, IProgress<FolderSizeResult>? progress, CancellationToken ct)
    {
        var key = Normalize(path);
        DateTime? stamp = null;
        try
        {
            stamp = await Task.Run(() => Directory.GetLastWriteTimeUtc(path), ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 更新日時が読めなければキャッシュを使わずに数える
        }
        ct.ThrowIfCancellationRequested();
        if (stamp is { } s && _cache.TryGet(key, s, out var cached)) return cached;

        if (!_running.TryGetValue(key, out var job))
        {
            job = new Job(key, stamp);
            _running[key] = job;
            job.Start(this);
        }
        job.Subscribe(progress);
        try
        {
            return await job.Task.WaitAsync(ct);
        }
        finally
        {
            job.Unsubscribe(progress);
            // 誰も待っていなければ止める（選択が移った・プレビューを閉じた）
            if (job.Subscribers == 0 && !job.Task.IsCompleted) Stop(job);
        }
    }

    /// <summary>
    /// paths（とその配下・その祖先）を数えている途中なら止める（名前変更・移動・削除の前。数え上げがフォルダを開いたままにしないように）。
    /// 止めたら true。
    /// </summary>
    public bool CancelOverlapping(IReadOnlyList<string> paths)
    {
        var stopped = false;
        foreach (var job in _running.Values.ToList())
        {
            if (!paths.Any(p => PathUtil.IsSameOrDescendant(p, job.Path) || PathUtil.IsSameOrDescendant(job.Path, p))) continue;
            Stop(job);
            stopped = true;
        }
        return stopped;
    }

    /// <summary>確認用: 数えている途中のフォルダの数。</summary>
    internal int RunningCount => _running.Count;

    private void Stop(Job job)
    {
        job.Cancel();
        if (_running.TryGetValue(job.Path, out var current) && ReferenceEquals(current, job)) _running.Remove(job.Path);
    }

    private void Completed(Job job, FolderSizeResult result)
    {
        if (_running.TryGetValue(job.Path, out var current) && ReferenceEquals(current, job)) _running.Remove(job.Path);
        if (job.Stamp is { } stamp) _cache.Set(job.Path, stamp, result);
    }

    private static string Normalize(string path) => path.TrimEnd('\\', '/');

    /// <summary>1 つのフォルダの数え上げと、途中経過を受け取る相手。</summary>
    private sealed class Job(string path, DateTime? stamp) : IProgress<FolderSizeResult>
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly List<IProgress<FolderSizeResult>?> _subscribers = [];
        private FolderSizeResult? _latest;
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public string Path { get; } = path;
        public DateTime? Stamp { get; } = stamp;
        public Task<FolderSizeResult> Task { get; private set; } = System.Threading.Tasks.Task.FromResult(FolderSizeResult.Empty);
        public int Subscribers
        {
            get
            {
                lock (_subscribers) return _subscribers.Count;
            }
        }

        public void Start(FolderSizeService owner)
        {
            var token = _cts.Token;
            Task = RunAsync(owner, token);
        }

        private async Task<FolderSizeResult> RunAsync(FolderSizeService owner, CancellationToken token)
        {
            var result = await System.Threading.Tasks.Task.Run(() => FolderSizeCalculator.Calculate(Path, this, ReportInterval, token), token);
            owner.Completed(this, result);
            return result;
        }

        public void Subscribe(IProgress<FolderSizeResult>? progress)
        {
            lock (_subscribers) _subscribers.Add(progress);
            // 途中から加わった相手にも、ここまでの経過をすぐ見せる
            if (progress is not null && _latest is { } latest) progress.Report(latest);
        }

        public void Unsubscribe(IProgress<FolderSizeResult>? progress)
        {
            lock (_subscribers) _subscribers.Remove(progress);
        }

        public void Cancel() => _cts.Cancel();

        /// <summary>数え上げのスレッドから呼ばれる。相手の一覧は UI スレッドで触るので、そちらへ移してから配る。</summary>
        void IProgress<FolderSizeResult>.Report(FolderSizeResult value)
        {
            if (_context is null)
            {
                Deliver(value);
                return;
            }
            _context.Post(_ => Deliver(value), null);
        }

        private void Deliver(FolderSizeResult value)
        {
            if (_cts.IsCancellationRequested || Task.IsCompleted) return;
            _latest = value;
            List<IProgress<FolderSizeResult>?> targets;
            lock (_subscribers) targets = [.. _subscribers];
            foreach (var s in targets) s?.Report(value);
        }
    }
}
