using System.Windows;
using System.Windows.Media;

namespace MiruDock.Shell;

public enum IconSize
{
    /// <summary>16x16 DIP（詳細表示）</summary>
    Small,
    /// <summary>32x32 DIP</summary>
    Large,
}

/// <summary>シェルのアイコン。抽出は専用の STA ワーカースレッドで行い、UI を止めない。</summary>
public interface IIconProvider
{
    /// <summary>キャッシュ済みなら即返す。無ければ null（シェルは呼ばない）。</summary>
    ImageSource? TryGetCached(string path, bool isDirectory, IconSize size);

    /// <summary>
    /// 返す ImageSource は Freeze 済み。例外は投げず、失敗時は汎用アイコンを返す。
    /// キャッシュ: 一般ファイルは拡張子単位、.exe .lnk .ico .url .cur .ani .msc .appref-ms は パス単位、
    /// フォルダは ReadOnly/System 属性（= desktop.ini でカスタム化されうる）ならパス単位、それ以外は共通のフォルダアイコン。
    /// </summary>
    Task<ImageSource> GetIconAsync(string path, bool isDirectory, IconSize size);

    /// <summary>種類の表示名（"テキスト ドキュメント"、"ファイル フォルダー"）。拡張子単位でキャッシュ。UI スレッドから同期で呼んでよい速さにすること。</summary>
    string GetTypeName(string path, bool isDirectory);
}

/// <summary>サムネイル（IShellItemImageFactory）。大アイコン表示用。</summary>
public interface IThumbnailProvider
{
    /// <summary>Freeze 済み。取得できなければ null。</summary>
    Task<ImageSource?> GetThumbnailAsync(string path, int sizePx, CancellationToken cancellationToken = default);

    /// <summary>
    /// 実物のサムネイルだけ（Office・PSD・STL など、シェルのサムネイル ハンドラーが作る画像）。
    /// サムネイルが無くアイコンしか無い種類は null（アイコンを大きく引き伸ばさない）。Freeze 済み。
    /// </summary>
    Task<ImageSource?> GetThumbnailOnlyAsync(string path, int sizePx, CancellationToken cancellationToken = default);
}

/// <summary>
/// ネイティブのコンテキストメニューの先頭に差し込む独自項目。
/// LazyShellGroup・LazyCommands はサブメニューを最初に開いたときに中身を入れる（DESIGN 4.6.3。ShowLazy だけで使う）:
/// LazyShellGroup は整理したシェルのメニューのそのサブメニュー名の中身（"*" は、ほかの LazyShellGroup に取られていない残り全部）、
/// LazyCommands は IExplorerCommand の CLSID（表示名・状態は開いたときに各コマンドに聞く）。
/// </summary>
public sealed record ShellMenuItem(
    string Text,
    Action? OnClick = null,
    IReadOnlyList<ShellMenuItem>? Children = null,
    bool IsChecked = false,
    bool IsEnabled = true,
    Color? DotColor = null,
    bool IsDefault = false,
    string? LazyShellGroup = null,
    IReadOnlyList<Guid>? LazyCommands = null)
{
    /// <summary>LazyShellGroup に入れると、ほかの LazyShellGroup に取られていない残り全部。</summary>
    public const string RestOfShellMenu = "*";

    public static ShellMenuItem Separator { get; } = new("-");
    public bool IsSeparator => Text == "-";
}

public interface IShellContextMenu
{
    /// <summary>
    /// エクスプローラーと同じコンテキストメニュー（シェル拡張込み）を表示し、選ばれたコマンドを実行してから戻る。
    /// extraItems は先頭に挿入し、区切り線を挟んでシェルの項目を続ける。UI（STA）スレッドから呼ぶ。
    /// screenPoint は物理ピクセルのスクリーン座標（Visual.PointToScreen の戻り値）。
    /// extended=true は Shift+右クリック相当（CMF_EXTENDEDVERBS）。
    /// paths が複数フォルダにまたがる場合も表示できること（IShellItemArray 経由）。
    /// onVerb: シェルの項目が選ばれたとき、実行前にその正規動詞（GetCommandString(GCS_VERBW)。
    /// "open" "explore" "rename" "delete" "cut" "copy" "paste" "properties" など。取れなければ空文字）を渡す。
    /// true を返したらシェルでは実行しない（App 側で処理する。例: rename はインライン名前変更、フォルダの open はアプリ内で移動）。
    /// curation: シェルの項目を規則で振り分ける（DESIGN 4.6.1）。null か extended=true なら整理しない。
    /// </summary>
    void ShowForItems(Window owner, IReadOnlyList<string> paths, Point screenPoint,
        IReadOnlyList<ShellMenuItem>? extraItems = null, bool extended = false, Func<string, bool>? onVerb = null,
        ShellMenuCuration? curation = null);

    /// <summary>フォルダの背景（何も無い所）のメニュー。「新規作成」「貼り付け」「プロパティ」など。onVerb は ShowForItems と同じ。</summary>
    void ShowForFolderBackground(Window owner, string folderPath, Point screenPoint,
        IReadOnlyList<ShellMenuItem>? extraItems = null, bool extended = false, Func<string, bool>? onVerb = null,
        ShellMenuCuration? curation = null);

    /// <summary>path の項目メニューにある正規動詞（例: フォルダの "paste"）をメニューを出さずに実行する。その動詞が無ければ false。</summary>
    bool InvokeVerb(Window owner, string path, string verb);

    /// <summary>
    /// 独自項目だけのメニューをすぐに出す（シェルの拡張は読まない）。LazyShellGroup・LazyCommands の項目は、そのサブメニューを
    /// 最初に開いたときにシェルのメニューを組み立てて（または IExplorerCommand を作って）中身を入れる（DESIGN 4.6.3）。
    /// background=true なら paths[0] のフォルダーの背景のメニュー。onVerb・curation は ShowForItems と同じ。
    /// </summary>
    void ShowLazy(Window owner, IReadOnlyList<string> paths, bool background, Point screenPoint,
        IReadOnlyList<ShellMenuItem> items, Func<string, bool>? onVerb = null, ShellMenuCuration? curation = null);

    /// <summary>
    /// IExplorerCommand（パッケージのアプリ・クラウドの同期の項目。例: Dropbox リンクをコピー）を paths に対して実行する。
    /// サブメニューから選んだときと同じく GetState・GetTitle を聞いてから Invoke する。できなければ false と、failure に理由（記録用）。
    /// </summary>
    bool InvokeExplorerCommand(Guid clsid, IReadOnlyList<string> paths, out string? failure);

    /// <summary>
    /// targets（パスと、フォルダーの背景か）のシェルのメニューを裏（別の STA スレッド）で組み立てて捨てる。起動後に 1 回呼ぶ（DESIGN 4.6.3）。
    /// 拡張の DLL の読み込みと、パッケージのアプリの項目（Code で開く など。プロセスで最初の組み立てでは欠ける）の読み込みを先に済ませる。
    /// </summary>
    void WarmUp(IReadOnlyList<(string Path, bool Background)> targets, ShellMenuCuration? curation);
}

public enum FileOperationKind { Copy, Move, Rename, Delete, Create }

/// <summary>実際に確定したパス（衝突時の自動リネーム後）。Delete では DestinationPath=null。</summary>
public sealed record PathMapping(FileOperationKind Kind, string SourcePath, string? DestinationPath);

public sealed record FileOperationResult(
    bool Succeeded,
    bool Aborted,
    IReadOnlyList<PathMapping> Mappings,
    string? ErrorMessage = null);

/// <summary>
/// IFileOperation によるファイル操作。エクスプローラーと同じ進捗・衝突ダイアログ、元に戻す記録（FOFX_ADDUNDORECORD / FOF_ALLOWUNDO）付き。
/// UI（STA）スレッドから呼ぶ（owner の HWND をそこで読む）。実際の操作は専用の STA スレッドで行い、UI を止めない。
/// Mappings は IFileOperationProgressSink の Post* コールバックから作る。
/// 見つからない元の項目は飛ばして残りを処理し、飛ばしたものは ErrorMessage で知らせる（Succeeded=true でも入りうる）。
/// </summary>
public interface IFileOperations
{
    /// <summary>コピー先がコピー元と同じフォルダなら自動で「- コピー」名にする（FOF_RENAMEONCOLLISION）。</summary>
    Task<FileOperationResult> CopyAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder);
    Task<FileOperationResult> MoveAsync(Window owner, IReadOnlyList<string> sources, string destinationFolder);

    /// <summary>permanent=false はごみ箱へ。</summary>
    Task<FileOperationResult> DeleteAsync(Window owner, IReadOnlyList<string> paths, bool permanent);
    Task<FileOperationResult> RenameAsync(Window owner, string path, string newName);

    /// <summary>重複しない名前（"新しいフォルダー (2)"）で作成し、そのフルパスを返す。</summary>
    string CreateFolder(string parentFolder, string baseName = "新しいフォルダー");
    string CreateFile(string parentFolder, string baseName = "新しいテキスト ドキュメント.txt");
}

public sealed record ClipboardFiles(IReadOnlyList<string> Paths, bool IsCut);

/// <summary>
/// クリップボード。テキストは Win32 API を直接使い、遅延レンダリングをせず、読み戻して確認する。
/// 他アプリがクリップボードを開いている間は短い間隔で再試行する（合計 1 秒程度）。
/// </summary>
public interface IClipboardService
{
    /// <summary>CF_UNICODETEXT のみを即時に設定し、読み戻しで一致を確認する。失敗したら false。</summary>
    bool SetText(string text);
    string? GetText();

    /// <summary>エクスプローラー互換（CF_HDROP + "Preferred DropEffect"）。cut=true は切り取り。</summary>
    bool SetFiles(IReadOnlyList<string> paths, bool cut);

    /// <summary>ファイル一覧が無ければ null。</summary>
    ClipboardFiles? GetFiles();
    bool ContainsFiles();

    /// <summary>切り取りの貼り付け後に呼ぶ。クリップボードにまだ pasted と同じ内容が入っているときだけ空にする（他アプリの新しい内容は消さない）。</summary>
    bool ClearIfCurrent(ClipboardFiles pasted);

    /// <summary>シェルが貼り付けられる内容（CF_HDROP、FileGroupDescriptorW、Shell IDList Array）があるか。</summary>
    bool ContainsShellPasteData();
}

/// <summary>一覧の並べ替えの列に当たるシェルのプロパティ（FolderViewInfo）。</summary>
public enum ShellSortProperty { Name, DateModified, DateCreated, Type, Size, Extension }

/// <summary>
/// 項目を開いた一覧の状態。ItemPaths は FolderPath 直下の項目を一覧の表示順で、FocusedIndex は開く項目の位置。
/// 起動先（フォト等）が前後のファイルの並びを作るのに使う（DESIGN 4.3）。
/// </summary>
public sealed record FolderViewInfo(string FolderPath, IReadOnlyList<string> ItemPaths, int FocusedIndex, ShellSortProperty Sort, bool Descending);

public interface IShellLauncher
{
    /// <summary>既定の動作で開く（ShellExecuteEx）。失敗時はメッセージを出す。フォルダの移動は App 側で行い、ここには渡さない。</summary>
    void Open(Window owner, string path);

    /// <summary>
    /// エクスプローラーの一覧から開いたときと同じく、項目のコンテキスト メニューの既定の動詞を、一覧の状態（view）を site に付けて実行する。
    /// 実行できたら true（利用者の取り消しも true）。失敗したら false と理由（呼び出し側が Open で開き直す）。メッセージは出さない。UI（STA）スレッドから呼ぶ。
    /// </summary>
    bool TryOpenFromFolderView(Window owner, string path, FolderViewInfo view, out string? failure);
    void OpenWith(Window owner, string path);
    void ShowProperties(Window owner, IReadOnlyList<string> paths);

    /// <summary>explorer.exe /select,"path"（フォルダなら そのフォルダを開く）。</summary>
    void RevealInExplorer(string path);

    /// <summary>Windows Terminal（wt.exe -d）で開く。無ければ PowerShell。</summary>
    void OpenTerminal(string folderPath);

    /// <summary>
    /// targetPath へのショートカットを folder に作り、そのパスを返す（エクスプローラーと同じ「名前 - ショートカット.lnk」。重なれば「 (2)」）。
    /// 作れなければ例外。
    /// </summary>
    string CreateShortcut(string targetPath, string folder);

    /// <summary>.lnk の参照先。解決できなければ null。フォルダへのショートカットをアプリ内で開くために使う。</summary>
    string? TryResolveShortcut(string lnkPath);

    /// <summary>
    /// TryResolveShortcut と同じ。targetIsDirectory はリンクに記録された参照先の属性（ディスクを見ない。記録が無ければ null）。
    /// 参照先がネットワーク上のとき、届かないサーバーで止まらずにフォルダかどうかを決めるために使う。
    /// </summary>
    string? TryResolveShortcut(string lnkPath, out bool? targetIsDirectory);
}

public enum LocationKind
{
    KnownFolder,
    Drive,
    Cloud,

    /// <summary>エクスプローラーのクイックアクセスにピン留めされたフォルダ。</summary>
    Pinned,
}

/// <summary>Space はドライブの容量（取れないドライブ・ドライブ以外は null）。</summary>
public sealed record LocationEntry(string DisplayName, string Path, LocationKind Kind, string? Detail = null, DriveSpace? Space = null);

/// <summary>ドライブの空き容量・合計（バイト）とファイル システム名（"NTFS" など。取れなければ null）。</summary>
public sealed record DriveSpace(long FreeBytes, long TotalBytes, string? FileSystem)
{
    /// <summary>使用量（合計 − 空き）。</summary>
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

public interface IKnownLocations
{
    /// <summary>デスクトップ・ダウンロード・ドキュメント・ピクチャ・ビデオ・ミュージック・ユーザーフォルダ・Dropbox・OneDrive（存在するものだけ）。</summary>
    IReadOnlyList<LocationEntry> GetQuickAccess();

    /// <summary>準備できているドライブ。DisplayName はシェル表示名（"ローカル ディスク (C:)"）、Space は容量（表示の整形は呼び出し側）。</summary>
    IReadOnlyList<LocationEntry> GetDrives();

    /// <summary>"shell:Downloads" "shell:Desktop" 等を実パスへ。未対応・失敗は null。</summary>
    string? ResolveShellPath(string input);

    /// <summary>Dropbox のフォルダー（info.json の personal / business の path。無ければ空）。</summary>
    IReadOnlyList<string> GetDropboxRoots();

    /// <summary>
    /// エクスプローラーのクイックアクセス（ホーム）にピン留めされたフォルダを、エクスプローラーの並び順で（Kind=Pinned）。
    /// よく使うフォルダ・最近のファイル・ピン留めしたファイル・ファイルシステム外の項目は含めない。
    /// シェル専用の STA スレッドで列挙し、呼び出し元はそれを待つ（UI スレッドからは GetExplorerPinnedAsync を使う）。
    /// 列挙できなければ（Windows 10 などピン留めの印が無い環境を含む）GetQuickAccess() を返す。
    /// </summary>
    IReadOnlyList<LocationEntry> GetExplorerPinned();

    /// <summary>GetExplorerPinned の非同期版。UI スレッドを止めない。</summary>
    Task<IReadOnlyList<LocationEntry>> GetExplorerPinnedAsync(CancellationToken cancellationToken = default);
}
