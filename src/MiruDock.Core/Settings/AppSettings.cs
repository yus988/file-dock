using MiruDock.Core.Paths;

namespace MiruDock.Core.Settings;

public sealed record FavoriteFolder(string Name, string Path);

/// <summary>settings.json に保存する設定。未知のキーは無視、欠けたキーは既定値。</summary>
public sealed class AppSettings
{
    public bool RestoreSessionOnStartup { get; set; } = true;
    public bool ShowHiddenFiles { get; set; }
    public bool ShowFileExtensions { get; set; } = true;

    /// <summary>タブ名の最大幅（半角換算の文字数。全角は 2）。超えたら中央を「…」で省略。</summary>
    public int TabTitleMaxUnits { get; set; } = 24;

    /// <summary>
    /// タブの幅の目安（DIP）。すべてのタブが同じ幅で、開いても閉じても変わらない（2026-12-27 ユーザー指示。DESIGN 4.1）。
    /// 帯の右端がそろうように、実際は少し広がる。
    /// </summary>
    public int TabWidth { get; set; } = 140;

    /// <summary>タブ帯に収まらないとき、複数行に折り返す（false なら 1 行で横スクロール。DESIGN 4.1）。</summary>
    public bool WrapTabs { get; set; } = true;

    /// <summary>折り返すときの最大行数（1〜5）。超えたらその行数のまま横スクロール。</summary>
    public int MaxTabRows { get; set; } = 3;

    /// <summary>外から渡されたフォルダ・パネルのクリックで新しいタブになるとき、同じフォルダのタブが開いていればそれを使う（DESIGN 4.10）。</summary>
    public bool ReuseOpenFolderTab { get; set; } = true;

    /// <summary>
    /// 日時（更新日時・作成日時）とサイズの列は、最初のクリックで新しい順・大きい順（降順）にする（2026-10-19 ユーザー指示。
    /// 最近変えたものを上へ出すために押すため）。false なら名前などと同じく昇順から。
    /// </summary>
    public bool DateAndSizeSortDescendingFirst { get; set; } = true;

    /// <summary>一覧のフォントサイズ（WPF の DIP）。</summary>
    public double ListFontSize { get; set; } = 13;

    public PathCopyFormat DefaultPathCopyFormat { get; set; } = PathCopyFormat.Plain;

    /// <summary>null なら DataDirectory\tags.db。</summary>
    public string? TagDatabasePath { get; set; }

    public List<FavoriteFolder> Favorites { get; set; } = [];

    /// <summary>ポーリング（FileSystemWatcher の保険）の間隔。ネットワークドライブ・監視失敗時のみ使う。</summary>
    public int PollingIntervalSeconds { get; set; } = 3;

    /// <summary>空なら %USERPROFILE%。</summary>
    public string? StartupFolder { get; set; }

    /// <summary>起動して少し後に、GitHub Releases に新しい版があるかを確かめる（DESIGN 8.1）。</summary>
    public bool CheckUpdatesOnStartup { get; set; } = true;

    /// <summary>GPU で描画する。既定はソフトウェア描画（環境によってハードウェア描画で表示が乱れたため）。再起動で反映。</summary>
    public bool UseHardwareRendering { get; set; }

    /// <summary>表示モードを記憶していないフォルダの表示モード（DESIGN 4.3.1）。</summary>
    public ViewMode DefaultViewMode { get; set; } = ViewMode.Details;

    /// <summary>一覧の空き部分のダブルクリックで上の階層へ。</summary>
    public bool DoubleClickBackgroundGoesUp { get; set; } = true;

    /// <summary>プレビューで動画・音声を選んだら自動再生する（DESIGN 4.14）。</summary>
    public bool PreviewAutoPlay { get; set; } = true;

    /// <summary>プレビューの音量（0〜1）。</summary>
    public double PreviewVolume { get; set; } = 0.5;

    public bool PreviewMuted { get; set; }

    /// <summary>Markdown のプレビューを描画した表示で出す（false ならソース。DESIGN 4.14）。最後に選んだ方を覚える。</summary>
    public bool MarkdownPreviewRendered { get; set; } = true;

    /// <summary>HTML・SVG のプレビューを描画した表示で出す（false ならソース。DESIGN 4.14.4）。最後に選んだ方を覚える。</summary>
    public bool HtmlPreviewRendered { get; set; } = true;

    /// <summary>CSV・TSV を表で出す（false ならテキスト。DESIGN 4.14.5）。最後に選んだ方を覚える。</summary>
    public bool CsvPreviewAsTable { get; set; } = true;

    /// <summary>ページのある文書で、ページの一覧を出す（プレビュー パネル。狭いので既定はオフ。DESIGN 4.14.3）。</summary>
    public bool PreviewPageList { get; set; }

    /// <summary>ページのある文書で、ページの一覧を出す（クイックルック）。</summary>
    public bool QuickLookPageList { get; set; } = true;

    /// <summary>
    /// Word・PowerPoint の文書を、入っている Office で変換した「原本どおり」の表示に自動で切り替える（DESIGN 4.14.7）。
    /// オフなら MiruDock が描いた簡易表示のままで、押したときだけ変換する（Office を裏で起動する分の負荷を避けたいとき用）。
    /// </summary>
    public bool AutoConvertDocuments { get; set; } = true;

    /// <summary>
    /// インターネットから入手した印のある Office などの文書も、確かめずに変換して表示する（DESIGN 4.14.4）。
    /// 既定はオフ: 変換では Office の保護ビューのような隔離が無いので、ボタンを押したときだけ変換する。
    /// </summary>
    public bool ConvertInternetDocuments { get; set; }

    /// <summary>一覧の Space で大きなプレビュー（クイックルック、DESIGN 4.15）を開く。オフなら Space は一覧の既定の動作。</summary>
    public bool QuickLookOnSpace { get; set; } = true;

    /// <summary>
    /// クイックルックを一覧のあるウィンドウいっぱい（タイトル バーの下）に出す。false なら周りを暗くして一回り小さく重ねる
    /// （2026-10-23 ユーザー指示: ビューアとして大きく見たい。画面全体ではなくウィンドウの中で最大）。
    /// </summary>
    public bool QuickLookFillWindow { get; set; } = true;

    /// <summary>クイックアクセス パネルで折りたたんだ区分のキー。</summary>
    public List<string> CollapsedQuickAccessSections { get; set; } = [];

    /// <summary>右クリックメニューのシェル項目を規則で整理する（DESIGN 4.6.1）。Shift+右クリックは常に整理しない。</summary>
    public bool CurateContextMenu { get; set; } = true;

    /// <summary>右クリックメニューの整理規則。null なら既定の規則。</summary>
    public List<ContextMenuRule>? ContextMenuRules { get; set; }

    /// <summary>遅いシェル拡張の読み込み方（DESIGN 4.6.2）。null なら既定（ContextMenuCurator.DefaultHandlerRules）。</summary>
    public List<ContextMenuHandlerRule>? ContextMenuHandlerRules { get; set; }

    /// <summary>詳細表示の列（並び順 = リストの順）。null なら既定（DESIGN 4.3）。</summary>
    public List<ListColumnSetting>? ListColumns { get; set; }

    /// <summary>一覧で右ボタンを押したまま動かすジェスチャー（DESIGN 4.16）。</summary>
    public bool MouseGesturesEnabled { get; set; } = true;

    /// <summary>ジェスチャーの割り当て。null なら既定（MouseGestures.Defaults）。</summary>
    public List<MouseGestureBinding>? MouseGestureBindings { get; set; }

    /// <summary>テーマ（DESIGN 4.12）。System はシステムのアプリのモード（AppsUseLightTheme）に合わせる。</summary>
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>アクティブなペインの枠の色（DESIGN 4.1。タブの上の青い線と見分けるため既定は紫）。</summary>
    public PaneFrameColor ActivePaneFrameColor { get; set; } = PaneFrameColor.Purple;
}

/// <summary>
/// 右クリックメニューの整理規則（DESIGN 4.6.1）。
/// Match: 表示名の部分一致（大文字小文字無視）、"verb:動詞" は正規動詞の完全一致、"re:正規表現" は表示名の正規表現。
/// Target: "top"（上に表示）、"hidden"（非表示）、それ以外はサブメニュー名（"開く" "Git" "Dropbox" "その他" など）。
/// </summary>
public sealed record ContextMenuRule(string Match, string Target);

/// <summary>
/// シェル拡張 1 つの読み込み方（DESIGN 4.6.2）。Clsid は ContextMenuHandlers の CLSID、Name は表示名。
/// Target: "skip"（読み込まない）、"load"（毎回読み込む）、それ以外はサブメニュー名（そのサブメニューを開いたときに読み込む）。
/// </summary>
public sealed record ContextMenuHandlerRule(string Clsid, string Name, string Target);

/// <summary>詳細表示の列。Key: name modified created type size tags extension location。Width は DIP（0 以下なら既定幅）。</summary>
public sealed record ListColumnSetting(string Key, bool Visible, double Width);

/// <summary>一覧の表示モード（DESIGN 4.3.1）。</summary>
public enum ViewMode { Details, Tiles, MediumIcons, LargeIcons, ExtraLargeIcons }

/// <summary>テーマ（DESIGN 4.12）。</summary>
public enum AppTheme { System, Light, Dark }

/// <summary>アクティブなペインの枠の色（DESIGN 4.1）。None は枠を出さない。</summary>
public enum PaneFrameColor { Purple, Orange, Yellow, Red, Blue, None }
