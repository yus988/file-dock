using System.IO;
using System.Windows.Threading;
using FileDock.Core.FileSystem;
using FileDock.Core.Settings;
using FileDock.Core.Tags;
using FileDock.Core.Updates;
using FileDock.Documents.Conversion;
using FileDock.Shell;

namespace FileDock.App.Services;

/// <summary>
/// コンポジションルート。サービスはすべてここで 1 回だけ作り、App 終了時に Dispose する。
/// UI からは App.Services（または コンストラクタ引数）で参照する。
/// </summary>
public sealed partial class AppServices : IDisposable
{
    private readonly List<IDisposable> _disposables = [];

    private AppServices(Dispatcher dispatcher, string? dataDirectoryOverride, bool isCaptureMode)
    {
        Dispatcher = dispatcher;
        IsCaptureMode = isCaptureMode;

        SettingsStore = new JsonSettingsStore(dataDirectoryOverride);
        AppLog.Initialize(SettingsStore.DataDirectory);
        Settings = SettingsStore.Load();
        Theme = Track(new ThemeManager(this));

        var dbPath = string.IsNullOrWhiteSpace(Settings.TagDatabasePath)
            ? Path.Combine(SettingsStore.DataDirectory, "tags.db")
            : Settings.TagDatabasePath!;
        var tagStore = Track(new SqliteTagStore(dbPath));
        TagStore = tagStore;
        Tags = Track(new TagCatalog(TagStore, dispatcher));
        // filedock-tag.exe など他プロセスの書き込みを拾う（DESIGN 4.13）。停止は Dispose（終了時）
        tagStore.StartExternalChangeMonitoring(TimeSpan.FromSeconds(1));

        DirectoryLister = new DirectoryLister();
        WatcherFactory = new FolderWatcherFactory(() => TimeSpan.FromSeconds(Math.Max(1, Settings.PollingIntervalSeconds)));

        var shellIcons = new IconProvider();
        Track(shellIcons);
        Icons = isCaptureMode && Capture.PlainIconProvider.Enabled ? new Capture.PlainIconProvider(shellIcons) : shellIcons;
        var thumbs = new ThumbnailProvider();
        Thumbnails = Track(thumbs);
        var clipboard = new ClipboardService();
        Clipboard = Track(clipboard);
        ContextMenu = new ShellContextMenu();
        // 元に戻す（Ctrl+Z）の記録は FolderView の操作だけ。戻す操作そのものは記録しない（inner を直接使う）
        var fileOperations = new LockReleasingFileOperations(new FileOperations(), this);
        Undo = new UndoService(fileOperations);
        FileOperations = new UndoRecordingFileOperations(fileOperations, Undo);
        Launcher = new ShellLauncher();
        KnownLocations = new KnownLocations();
        FolderSizes = new FolderSizeService();
        // 既定のキャッシュは %LOCALAPPDATA%。データの場所を変えて起動したとき（検証など）は、その中に置く
        Documents = Track(new DocumentConverter(dataDirectoryOverride is null ? null : Path.Combine(SettingsStore.DataDirectory, "doc-cache"), AppLog.Info));
        Updates = Track(new UpdateService(dispatcher, BuildInfo.Load(AppContext.BaseDirectory)));
        // 名前変更・移動・削除の前に、そのフォルダ（の配下・祖先）を数えている途中なら止める（開いたままにしない）
        FileLocksReleaseRequested += (_, e) =>
        {
            if (FolderSizes.CancelOverlapping(e.Paths)) e.Released = true;
        };
    }

    public static AppServices Create(Dispatcher dispatcher, string? dataDirectoryOverride, bool isCaptureMode)
        => new(dispatcher, dataDirectoryOverride, isCaptureMode);

    public Dispatcher Dispatcher { get; }

    /// <summary>キャプチャモード（DESIGN 6）。設定・セッションを保存しない。</summary>
    public bool IsCaptureMode { get; }

    public ISettingsStore SettingsStore { get; }
    public AppSettings Settings { get; }

    /// <summary>テーマ（DESIGN 4.12）。App・キャプチャモードが Attach してから使う。</summary>
    public ThemeManager Theme { get; }
    public ITagStore TagStore { get; }
    public TagCatalog Tags { get; }
    public IDirectoryLister DirectoryLister { get; }
    public IFolderWatcherFactory WatcherFactory { get; }
    public IIconProvider Icons { get; }
    public IThumbnailProvider Thumbnails { get; }
    public IShellContextMenu ContextMenu { get; }
    public IFileOperations FileOperations { get; }

    /// <summary>元に戻す・やり直す（DESIGN 4.6）。</summary>
    internal UndoService Undo { get; }
    public IClipboardService Clipboard { get; }
    public IShellLauncher Launcher { get; }
    public IKnownLocations KnownLocations { get; }

    /// <summary>フォルダの合計サイズ（プレビューとステータスバーで共有。DESIGN 4.3 / 4.14）。</summary>
    public FolderSizeService FolderSizes { get; }

    /// <summary>文書を見るための変換（Office・LibreOffice・Edge。DESIGN 4.14.4）。</summary>
    public DocumentConverter Documents { get; }

    /// <summary>更新の確認（DESIGN 8.1）。起動時の確認は App が通常の起動のときだけ始める。</summary>
    public UpdateService Updates { get; }

    /// <summary>設定が変わった（UI スレッド）。全 FolderView が購読して表示へ即時反映する。</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>
    /// タグ付きの項目がフォルダの一覧から消えた（削除・外部での移動。UI スレッド）。
    /// タグのタブはファイルを監視しないので、これで読み直して実体の無い項目をすぐ灰色にする。
    /// </summary>
    public event EventHandler<IReadOnlyList<string>>? TaggedPathsRemoved;

    public void NotifyTaggedPathsRemoved(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0) TaggedPathsRemoved?.Invoke(this, paths);
    }

    /// <summary>
    /// エクスプローラーのピン留めが変わったかもしれない（FileDock のシェルのメニューで「クイック アクセスにピン留めする」などを選んだ。UI スレッド）。
    /// メニューは FileDock のウィンドウの中なので、アプリの切り替えによる読み直しが起きない。
    /// </summary>
    public event EventHandler? QuickAccessPinsMayHaveChanged;

    public void NotifyQuickAccessPinsMayHaveChanged() => QuickAccessPinsMayHaveChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>設定を変更して保存し、SettingsChanged を発火する。UI スレッドから呼ぶ。</summary>
    public void UpdateSettings(Action<AppSettings> mutate)
    {
        mutate(Settings);
        SaveSettings();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SaveSettings()
    {
        if (IsCaptureMode) return;
        try
        {
            SettingsStore.Save(Settings);
        }
        catch (Exception ex)
        {
            AppLog.Error("設定の保存に失敗", ex);
        }
    }

    public void ToggleHiddenFiles() => UpdateSettings(s => s.ShowHiddenFiles = !s.ShowHiddenFiles);

    public void ToggleFileExtensions() => UpdateSettings(s => s.ShowFileExtensions = !s.ShowFileExtensions);

    /// <summary>PathInput に渡す shell: 形式の解決。</summary>
    public string? ResolveShellPath(string input) => KnownLocations.ResolveShellPath(input);

    private T Track<T>(T item) where T : IDisposable
    {
        _disposables.Add(item);
        return item;
    }

    public void Dispose()
    {
        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try
            {
                _disposables[i].Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Error("サービスの破棄に失敗", ex);
            }
        }
        _disposables.Clear();
    }
}
