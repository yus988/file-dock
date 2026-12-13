using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows.Threading;
using FileDock.Core.Updates;

namespace FileDock.App.Services;

/// <summary>更新の確認の結果。Error があれば確認できなかった（Status は null）。</summary>
public sealed record UpdateCheckResult(UpdateStatus? Status, ReleaseInfo? Release, string? Error)
{
    /// <summary>「更新」を押せるか（インストーラーが付いたリリースがあり、新しいか版が分からない）。</summary>
    public bool CanUpdate => Release?.Setup is not null && Status is UpdateStatus.Available or UpdateStatus.UnknownInstalled;
}

/// <summary>
/// 更新の確認とインストーラーの取得（DESIGN 8.1）。GitHub Releases の最新のリリース（認証なし）を読み、
/// 新しければ FileDock-Setup.exe を %TEMP%\FileDock-Update に落として照合する。起動は呼び出し側（更新の窓）。
/// </summary>
public sealed class UpdateService : IDisposable
{
    // 公開する repo（owner/repo）はここだけで決める
    public const string RepositoryOwner = "yus988";
    public const string RepositoryName = "file-dock";

    private static readonly Uri LatestReleaseUri = new($"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest");
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    private readonly Dispatcher _dispatcher;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _lifetime = new();

    public UpdateService(Dispatcher dispatcher, BuildInfo installed)
    {
        _dispatcher = dispatcher;
        Installed = installed;
        _http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = Timeout.InfiniteTimeSpan };
        // GitHub の API は User-Agent が必須。個人を特定する情報は入れない
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FileDock-UpdateCheck", "1.0"));
    }

    /// <summary>入っている版（exe と同じフォルダーの version.txt・source.json）。</summary>
    public BuildInfo Installed { get; }

    /// <summary>最後の確認の結果（まだなら null）。</summary>
    public UpdateCheckResult? LastResult { get; private set; }

    /// <summary>新しい版が見つかった（UI スレッドで呼ぶ）。</summary>
    public event EventHandler? UpdateFound;

    public static string DownloadDirectory => Path.Combine(Path.GetTempPath(), "FileDock-Update");

    /// <summary>起動して少し後に確かめる。失敗はログだけ（DESIGN 8.1）。</summary>
    public void ScheduleStartupCheck()
    {
        var ct = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(StartupDelay, ct).ConfigureAwait(false);
                var result = await CheckAsync(ct).ConfigureAwait(false);
                if (result.Error is not null) AppLog.Info($"更新の確認（起動時）: {result.Error}");
                else AppLog.Info($"更新の確認（起動時）: {result.Status}（入っている版 {Installed.Display ?? "不明"}、最新 {result.Release?.TagName}）");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLog.Error("更新の確認（起動時）に失敗", ex);
            }
        }, ct);
    }

    /// <summary>最新のリリースを読んで比べる。UI スレッドの外で動く。ネットワークの失敗は Error に入れて返す（投げない）。</summary>
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct)
    {
        UpdateCheckResult result;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                result = new UpdateCheckResult(null, null, "リリースが見つかりません（HTTP 404。公開されたリリースがまだ無いか、repo が非公開です）。");
            }
            else if (!response.IsSuccessStatusCode)
            {
                result = new UpdateCheckResult(null, null, $"GitHub が応答しませんでした（HTTP {(int)response.StatusCode}）。");
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                result = ReleaseInfo.Parse(json) is { } release
                    ? new UpdateCheckResult(UpdateDecision.Evaluate(Installed, release), release, null)
                    : new UpdateCheckResult(null, null, "GitHub の応答を読めませんでした。");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            result = new UpdateCheckResult(null, null, $"時間内に応答がありませんでした（{CheckTimeout.TotalSeconds:0} 秒）。");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            result = new UpdateCheckResult(null, null, $"接続できませんでした（{ex.Message}）。");
        }

        if (result.Error is null)
        {
            LastResult = result;
            if (result.Status is { } status && UpdateDecision.ShouldNotify(status))
                _ = _dispatcher.InvokeAsync(() => UpdateFound?.Invoke(this, EventArgs.Empty));
        }
        return result;
    }

    /// <summary>
    /// インストーラーを DownloadDirectory に落として照合し、そのパスを返す。照合できなければ消して InvalidDataException。
    /// progress は（受け取ったバイト数, 全体のバイト数。分からなければ null）。
    /// </summary>
    public async Task<string> DownloadSetupAsync(ReleaseAsset asset, IProgress<(long Received, long? Total)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(DownloadDirectory);
        var path = Path.Combine(DownloadDirectory, ReleaseInfo.SetupAssetName);
        var partial = path + ".partial";
        if (File.Exists(partial)) File.Delete(partial);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        try
        {
            using (var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : null);
                await using var source = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
                await using var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                var lastReport = Stopwatch.StartNew();
                while ((read = await source.ReadAsync(buffer, linked.Token).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), linked.Token).ConfigureAwait(false);
                    received += read;
                    if (lastReport.ElapsedMilliseconds >= 100)
                    {
                        progress.Report((received, total));
                        lastReport.Restart();
                    }
                }
                progress.Report((received, total));
            }

            if (SetupDownloadVerifier.Verify(partial, asset) is { } problem) throw new InvalidDataException(problem);
            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
            return path;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 次に落とすときにもう一度消す
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _http.Dispose();
        // _lifetime は Dispose しない（動いている確認が Token を読むことがある。タイマーを持たないので漏れは無い）
    }
}
