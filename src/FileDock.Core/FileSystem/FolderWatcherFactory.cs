namespace FileDock.Core.FileSystem;

/// <summary>FolderWatcher を作る。スレッドセーフ。</summary>
/// <param name="pollingInterval">
/// ポーリング間隔の取得。各ポーリングの後に呼ぶので、設定（AppSettings.PollingIntervalSeconds）の変更が次回から反映される。
/// 例: <c>new FolderWatcherFactory(() =&gt; TimeSpan.FromSeconds(settings.PollingIntervalSeconds))</c>。null なら 3 秒。
/// </param>
public sealed class FolderWatcherFactory(Func<TimeSpan>? pollingInterval = null) : IFolderWatcherFactory
{
    public IFolderWatcher Create(string folderPath) => new FolderWatcher(folderPath, pollingInterval);
}
