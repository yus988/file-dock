using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace FileDock.App.Services;

/// <summary>
/// 単一インスタンス（DESIGN 4.10）。名前付きミューテックスで既存のインスタンスを見つけ、
/// 名前付きパイプで開く場所（解釈済みの フォルダ + 選択項目）を渡す。名前はユーザー単位。
/// </summary>
public sealed class SingleInstance : IDisposable
{
    // パイプ名はマシン全体で共有されるので、ユーザーの SID で分ける
    private static readonly string Suffix = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
    private static readonly string MutexName = @"Local\FileDock.SingleInstance." + Suffix;
    private static readonly string PipeName = "FileDock.Open." + Suffix;

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    private SingleInstance(Mutex mutex)
    {
        _mutex = mutex;
    }

    /// <summary>1 つ目のインスタンスなら所有権を取って返す。既に起動していれば null。</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (createdNew) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// 既存のインスタンスへ開く場所を送る（空なら前面化だけ）。送れたら true。
    /// 相手が応答しない（終了処理中など）ときは false（呼び出し側は自分で起動を続ける）。
    /// </summary>
    public static bool SendToExisting(IReadOnlyList<(string Folder, string? Select)> targets)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var payload = JsonSerializer.Serialize(targets.Select(t => new[] { t.Folder, t.Select }).ToList());
            var bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("既存のインスタンスへ送れませんでした", ex);
            return false;
        }
    }

    /// <summary>受信を始める。received はスレッドプールで呼ばれる（UI へは呼び出し側で戻す）。</summary>
    public void StartListening(Action<IReadOnlyList<(string Folder, string? Select)>> received)
    {
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    received(Parse(text));
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLog.Error("単一インスタンスの受信に失敗", ex);
                    try
                    {
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }, ct);
    }

    private static IReadOnlyList<(string Folder, string? Select)> Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try
        {
            var raw = JsonSerializer.Deserialize<List<string?[]>>(text) ?? [];
            return raw.Where(r => r.Length >= 1 && !string.IsNullOrEmpty(r[0]))
                .Select(r => (r[0]!, r.Length > 1 ? r[1] : null))
                .ToList();
        }
        catch (JsonException ex)
        {
            AppLog.Error("単一インスタンスの受信データを解釈できません", ex);
            return [];
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // 別スレッドから呼ばれた等で所有していない
        }
        _mutex.Dispose();
        _cts.Dispose();
    }
}
