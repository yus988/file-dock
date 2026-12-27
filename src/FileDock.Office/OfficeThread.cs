using System.Windows.Threading;

namespace FileDock.Office;

/// <summary>
/// 文書を組んで描く専用のスレッド（1 本）。WPF の描画の部品は作ったスレッドでしか使えず、スレッドを使い捨てると Dispatcher が残るため、
/// 1 本を使い続ける。初めて使うときに起動し、アプリの終了は妨げない。
/// </summary>
internal static class OfficeThread
{
    // 入れ子の深い文書でも、再帰でスタックを使い切らない大きさ（深さの上限は、それぞれの読み取りで決めている）
    private const int StackBytes = 16 * 1024 * 1024;

    private static readonly Lazy<Dispatcher> Current = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }, StackBytes) { IsBackground = true, Name = "FileDock.Office", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.Result;
    });

    /// <summary>描画のスレッドで実行する。実行中の取り消しは、action の中で見る。</summary>
    public static Task<T> Run<T>(Func<T> action, CancellationToken cancellationToken = default) =>
        Current.Value.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken).Task;
}
