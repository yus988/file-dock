# FileDock 設計書

Tablacus Explorer の代わりに使う、タブ型の Windows 用ファイラー。
Unity のようにパネルを上下左右へ自由にドッキングでき、macOS Finder のようなタグを持つ。

## 1. 解決したい不満と対応する機能

| 不満（Tablacus Explorer） | FileDock での対応 |
|---|---|
| アドレス（パス）が素直にコピーできない。Ctrl+V を何度か押さないと貼れない | パスのコピーは Win32 API で即時に設定し、読み戻して確認する（遅延レンダリングをしない）。アドレスバー横のボタン・行ホバーのボタン・Ctrl+Shift+C の 1 操作でコピー。逆に、クリップボードのパスへ 1 操作で移動（Ctrl+Shift+G）。貼り付けたパスの `"…"`・`file:///`・`/` 区切り・`%ENV%` を解釈する |
| タブ名を省略できず、長いフォルダ名でタブが横長になる | タブ名を中央省略（`とても長いフォル…名前_v2`）。最大幅は設定で変更可。フルパスはツールチップ。同名タブは親フォルダ名を付けて区別 |
| ファイルが変わっても F5 を押さないと更新されない | フォルダごとに FileSystemWatcher で監視し、差分だけ即時反映（選択・スクロール位置を保つ）。ネットワークドライブ・監視失敗時はポーリングで補う |
| （要望）Unity のように上下左右へ自由に分割したい | AvalonDock。タブをドラッグして上下左右に分割、別ウィンドウへ切り離し、サイドパネルも任意の位置へ。レイアウトは終了時に保存し、次回復元 |
| （要望）Finder のタグ | 7 色 + 任意名のタグ。右クリック・Ctrl+1〜7 で付与。名前の横に色の点。タグパネルからタグを選ぶと、場所に関係なくそのタグの付いたファイルだけを一覧するタブを開く |

## 2. 技術選定

- **C# / WPF / .NET 9（net9.0-windows）**。ユーザーの既存ツール（codex-window-switcher）と同じ。シェル連携（コンテキストメニュー・ファイル操作・アイコン）は COM / P/Invoke で直接扱える。
- **ドッキング: Dirkster.AvalonDock 5.0.1**（MS-PL）+ VS2013 テーマ。Visual Studio 型のドッキング（分割・フローティング・レイアウト保存）。
  - 5.x の API は記憶で書かず、`%USERPROFILE%\.nuget\packages\dirkster.avalondock\5.0.1\lib\` の XML ドキュメントやリフレクションで確認する。
- **一覧は自前の ListView（GridView）**。エクスプローラーのビューを埋め込む方式（Tablacus と同じ）は、タグ表示・自動更新・パスコピーを制御できないため採らない。そのぶん、右クリックはシェルの IContextMenu、コピー・移動・削除は IFileOperation を使い、エクスプローラーと同じ動作（シェル拡張メニュー、進捗ダイアログ、元に戻す）を保つ。
- **タグ DB: SQLite（Microsoft.Data.Sqlite）**。ファイル本体（代替データストリーム等）には書かない（Dropbox の同期・更新日時に影響させないため）。
- MVVM: CommunityToolkit.Mvvm（App のみ）。

## 3. 構成とモジュールの担当

```
file-dock/
  FileDock.sln
  docs/DESIGN.md                 ← 本書
  src/FileDock.Core/             ← UI・COM に依存しないロジック（xUnit でテストする）
    Models/FileEntry.cs
    Tags/ITagStore.cs, TagModels.cs, SqliteTagStore.cs, FileIdentity.cs
    FileSystem/FileSystemContracts.cs, DirectoryLister.cs, FolderWatcher(.Factory).cs, ListingDiff.cs
    Paths/PathInput.cs, PathFormatter.cs, PathUtil.cs, PathModels.cs
    Settings/AppSettings.cs, ISettingsStore.cs, JsonSettingsStore.cs
    Text/TitleAbbreviator.cs, TabTitleBuilder.cs, NaturalStringComparer.cs, SizeFormatter.cs
    Navigation/NavigationHistory.cs
  src/FileDock.Shell/            ← Win32 / COM 連携（Core に依存しない）
    ShellContracts.cs            ← インターフェース一式
    Interop/…                    ← P/Invoke・COM インターフェース定義
    IconProvider.cs, ThumbnailProvider.cs, ShellContextMenu.cs, FileOperations.cs,
    ClipboardService.cs, ShellLauncher.cs, KnownLocations.cs
  src/FileDock.App/              ← WPF アプリ本体（AssemblyName=FileDock）
  tests/FileDock.Core.Tests/
```

- 契約（インターフェース・モデル・静的ヘルパーのシグネチャ）は作成済み。**契約のシグネチャは変えない**。どうしても必要なら追加（オーバーロード・新メンバー）で対応し、報告に書く。
- Core と Shell は互いに参照しない。App が両方を参照し、`AppServices`（コンポジションルート）で組み立てる。

## 4. 機能仕様

優先度: **P0** = 初版に必須、**P1** = 初版に入れる、**P2** = 余力があれば（入れなかった場合は報告に列挙）。

### 4.1 ウィンドウとドッキング（P0）

- メインウィンドウ = AvalonDock の DockingManager。
- 既定レイアウト: 左に「クイックアクセス」パネル（上）と「タグ」パネル（下）を縦に並べる。右側の文書領域にフォルダのタブ。
- タブ（LayoutDocument）1 つ = 1 つのブラウズビュー（FolderView）。
- タブを文書領域の端へドラッグして上下左右に分割、ウィンドウ外へドラッグしてフローティング。パネルも同様に移動可能。
- 文書タブの右クリックメニューは日本語の自前メニュー（AvalonDock の英語既定メニューを置き換える）:
  パスをコピー / タブを複製 / 閉じる / 他のタブを閉じる / 右側のタブを閉じる / 新しい縦グループへ移動 / 新しい横グループへ移動 / フローティング / エクスプローラーで開く / ターミナルで開く。
- 上部の小さなメニューバー: ファイル（新しいタブ・新しいウィンドウ相当は不要・設定・終了）、表示（隠しファイル・拡張子・パネルの再表示・レイアウトをリセット）。
- 終了時にレイアウト（AvalonDock の XmlLayoutSerializer）と各タブの状態（session.json）を保存し、起動時に復元（P0）。

### 4.2 タブ名（P0）

- 表示名は `TabTitleBuilder.Build`（全タブのパスから一括で計算し、タブの開閉・移動のたびに再計算）。
- 中央省略、最大幅は `AppSettings.TabTitleMaxUnits`（半角換算、既定 24）。ヘッダーにはフォルダアイコン + 表示名、ツールチップにフルパス。
- 中クリックで閉じる。閉じたタブは Ctrl+Shift+T で再度開く（直近 20 件、P1）。

### 4.3 FolderView（ブラウズビュー）（P0）

上から順に:

1. **ツールバー行**: 戻る / 進む / 上へ / 更新、アドレスバー、［パスをコピー］ボタン、［クリップボードのパスへ移動］ボタン、絞り込みボックス。
2. **アドレスバー**: 通常はパンくず（各階層をクリックで移動、右クリックでその階層のパスをコピー）。空き部分のクリック・Ctrl+L・Alt+D・F4 でテキスト編集（全選択状態）。Enter で `PathInput.TryParse` → 移動（ファイルを指していたら親を開いてそのファイルを選択）、Esc で戻す。解釈できなければ赤枠 + トースト。
3. **一覧**（ListView + GridView、仮想化必須）:
   - 列: 名前（アイコン + 名前 + タグの色点）/ 更新日時（`yyyy/MM/dd HH:mm`）/ 種類（`IIconProvider.GetTypeName`）/ サイズ（`SizeFormatter.FormatKilobytes`、フォルダは空欄）/ タグ（タグ名をカンマ区切り）。
   - ヘッダークリックで並べ替え（昇順・降順）。フォルダは常に先頭。名前は `NaturalStringComparer`。
   - 複数選択、Ctrl+A、先頭文字の入力でその名前へジャンプ（1 秒でリセット）。
   - ダブルクリック / Enter: フォルダ → 移動、フォルダへの .lnk → 参照先へ移動、ファイル → 既定のアプリで開く。Ctrl+Enter / 中クリック（フォルダ）→ 新しいタブで開く。
   - 行にマウスを載せると名前セル右端に小さな［パスをコピー］ボタンが出る（1 クリックでそのファイルのフルパスをコピー、P1）。表示は重ねて出し、行の幅・位置を動かさない。
4. **ステータスバー**（高さ固定）: 項目数、選択数と合計サイズ（`SizeFormatter.FormatShort`）、監視状態（「自動更新」/「ポーリング」/「監視停止」）。

その他:

- 隠しファイル表示（Ctrl+H）、拡張子表示の切替は設定に保存して全タブへ即時反映。
- 絞り込みボックス（Ctrl+F）: 名前の部分一致（大文字小文字無視）。タグのチップを並べ、クリックでタグ絞り込み（複数選択は OR）（P1）。
- アクセス拒否・存在しないフォルダは、一覧の場所にメッセージを表示（例外ダイアログを出さない）。
- 1 万件のフォルダでも 1 秒以内に一覧が出て、アイコンは後から順次入る（UI を止めない）。
- 大アイコン / サムネイル表示（`IThumbnailProvider`）（P2）。

### 4.4 自動更新（P0）

- 表示中のフォルダを `IFolderWatcher` で監視（タブごと。タブを閉じたら Dispose）。
- `FolderChangeBatch` を UI スレッドへ戻し、差分を反映する。`RequiresFullRescan` のときは再列挙 → `ListingDiff.Compute` で差分適用。**いずれの場合も選択・フォーカス・スクロール位置を保つ**。名前変更された項目は選択を引き継ぐ。
- `FolderMissing` なら、存在する最も近い祖先へ移動し、トーストで知らせる。
- 新しく現れた項目は 1.5 秒ほど背景を薄くハイライト（P2）。
- ウィンドウがアクティブに戻ったとき、監視エラー中のタブは再列挙する。
- FolderWatcher の実装要件（Core）:
  - FileSystemWatcher（直下のみ、NotifyFilter = FileName | DirectoryName | LastWrite | Size | Attributes、InternalBufferSize = 64KB）。
  - デバウンス 150ms（連続イベントを束ねる。最初のイベントから最大 500ms で必ず発火）。
  - Error（バッファあふれ等）→ `RequiresFullRescan` の発火と、監視の再起動。
  - ネットワークドライブ（DriveType.Network / UNC）と、Watcher の開始に失敗したときは、`PollingIntervalSeconds` 間隔のポーリングで補う（名前・サイズ・更新日時のシグネチャ比較で差分があれば `RequiresFullRescan`）。
  - 監視対象フォルダの消失は `FolderMissing`。

### 4.5 パスのコピーと移動（P0）

- コピー手段: アドレスバー横のボタン（現在のフォルダ）、Ctrl+Shift+C（選択項目。未選択なら現在のフォルダ）、右クリックメニュー先頭の「パスをコピー」（サブメニューで 引用符付き / スラッシュ区切り / 名前のみ）、タブの右クリック、パンくずの右クリック、行ホバーボタン（P1）。
- 複数選択は改行区切り（`PathFormatter`）。既定の形式は `AppSettings.DefaultPathCopyFormat`。
- コピーしたらトースト「パスをコピーしました: C:\…」（失敗したら「クリップボードを開けませんでした」）。トーストはレイアウト外に重ねて表示し、既存要素を動かさない。
- `IClipboardService.SetText` の要件（Shell）:
  - 専用のメッセージ専用ウィンドウ（HWND_MESSAGE）を所有者として `OpenClipboard(hwnd)`（NULL 所有者では EmptyClipboard 後に SetClipboardData が失敗するため）。
  - `OpenClipboard` が失敗したら 10〜50ms の間隔で再試行（合計約 1 秒）。
  - `EmptyClipboard` → `GlobalAlloc(GMEM_MOVEABLE)` に UTF-16 + NUL → `SetClipboardData(CF_UNICODETEXT)` → `CloseClipboard`。遅延レンダリングはしない。
  - 読み戻して一致しなければ全体を再試行（最大 3 回）。
- クリップボードのパスへ移動（Ctrl+Shift+G、ボタン）: `PathInput.TryParse(clipboard)` が成功すれば移動、失敗すればアドレスバーを編集状態にしてトースト。

### 4.6 ファイル操作（P0）

- 右クリック: `IShellContextMenu`（エクスプローラーと同じ項目 + シェル拡張）。先頭に FileDock の項目（パスをコピー▸ / タグ▸ / 新しいタブで開く（フォルダ）/ エクスプローラーで表示）を差し込む。Shift+右クリックで拡張メニュー。背景の右クリックは `ShowForFolderBackground`（先頭に 新しいフォルダー / 新しいテキストファイル / パスをコピー / ターミナルで開く）。
- Ctrl+C / Ctrl+X / Ctrl+V はエクスプローラー互換のクリップボード（他のエクスプローラー窓とやり取りできる）。貼り付けは `IFileOperations.CopyAsync/MoveAsync`（別 STA スレッドで実行し、UI を止めない）。切り取りの貼り付けが成功したらクリップボードを空にする。
- Delete → ごみ箱、Shift+Delete → 完全削除（シェルの確認ダイアログを出す）。
- F2: 名前セル上でのインライン名前変更（拡張子を除いた部分を選択）。Enter で確定、Esc で取消。確定は `IFileOperations.RenameAsync`。
- Ctrl+Shift+N: 新しいフォルダーを作ってすぐ名前変更状態に。
- ドラッグ&ドロップ（P0）: 一覧からのドラッグは `DataObject`（FileDrop + "Preferred DropEffect"）でエクスプローラー等へも渡せる。一覧の空き部分・フォルダ項目へのドロップを受け付ける（同じドライブ → 移動、別ドライブ → コピー、Ctrl → コピー、Shift → 移動、Alt → ショートカット作成は不要）。タブヘッダー・パンくず・クイックアクセスへのドロップ（P2）。
- 操作結果の `Mappings` を `ITagStore.NotifyMoved / NotifyCopied` に渡し、タグを追従させる。
- 一覧の更新は自動更新（4.4）に任せ、操作後に手動で再列挙しない（二重更新を避ける）。ただし作成・名前変更した項目の選択は行う。

### 4.7 タグ（P0〜P1）

- 初回起動時に 7 色のタグを作成: レッド / オレンジ / イエロー / グリーン / ブルー / パープル / グレイ（Finder の日本語表記）。
- 色: Red #FF5F57, Orange #FF9F0A, Yellow #FFD60A, Green #32D74B, Blue #0A84FF, Purple #BF5AF2, Gray #8E8E93。
- 表示（P0）: 名前の右に色の点（直径 8px、複数なら少し重ねる）。タグ列にタグ名。
- 付与（P0）: 右クリックメニューの「タグ▸」（各タグに色の点とチェック。全選択項目に付いていればチェック、クリックでトグル）＋「新しいタグ…」。Ctrl+1〜7 で並び順 1〜7 番目のタグをトグル、Ctrl+0 ですべて外す。
- タグパネル（P0）: タグ一覧（色の点・名前・件数）。クリックでそのタグのタブを開く（既に開いていればアクティブ化）。右クリックで 名前変更 / 色変更 / 削除（確認あり）/ 上へ / 下へ。［＋］で新規作成（名前と色を選ぶ小ダイアログ）。ファイルをタグへドロップすると付与（P1）。
- タグのタブ（P0）: `GetPathsWithTag` の結果を一覧。列に「場所」（親フォルダ）を追加。開く・右クリック・パスコピー・タグ操作は通常のフォルダと同じ。「場所を開く」で親フォルダを新しいタブで開いてその項目を選択。実体が見つからない項目は灰色表示 + 「見つからない項目を整理」ボタン（`PruneMissing`）。`TagsChanged` で自動更新。
- `SqliteTagStore` の要件（Core）:
  - テーブル: `tags(id, name UNIQUE COLLATE NOCASE, color, sort_order)`、`file_tags(path_key, path, parent_key, tag_id, volume_serial, file_id, PRIMARY KEY(path_key, tag_id))`。`path_key` は `PathUtil.NormalizeFullPath(path).ToUpperInvariant()`、`parent_key` は親の同様の値（`GetTagIdsInFolder` を索引で引くため）。
  - 付与時に NTFS のボリュームシリアル + ファイル ID（`GetFileInformationByHandleEx(FileIdInfo)`、128bit）を記録する。
  - `GetPathsWithTag` で実体が無いものは、同じシリアルのボリュームを探して `OpenFileById` → `GetFinalPathNameByHandle` で現在のパスを求め、見つかれば DB を更新する（アプリ外で名前変更・移動されてもタグが追従する）。
  - `NotifyMoved` はフォルダなら `path_key` の前方一致（区切り境界つき）で配下も書き換える。
  - WAL モード、1 接続 + ロック。DB の場所は `AppSettings.TagDatabasePath`、null なら `DataDirectory\tags.db`。

### 4.8 クイックアクセス パネル（P0）

- `IKnownLocations.GetQuickAccess()`、お気に入り（`AppSettings.Favorites`）、`GetDrives()` の 3 区分。
- クリックで現在のタブを移動、中クリック / Ctrl+クリックで新しいタブ。
- お気に入りへの追加: フォルダの右クリック「お気に入りに追加」、タブの右クリック。お気に入りの右クリックで削除・名前変更（P1）。
- フォルダツリー パネル（遅延読み込みの TreeView）（P2）。

### 4.9 キーボード操作（P0）

| キー | 動作 |
|---|---|
| Ctrl+T / Ctrl+W | 新しいタブ（現在と同じフォルダ）/ タブを閉じる |
| Ctrl+Tab / Ctrl+Shift+Tab | 同じグループ内の次 / 前のタブ |
| Ctrl+Shift+T | 閉じたタブを開き直す（P1） |
| Alt+← / Alt+→ / マウスの戻る・進むボタン | 戻る / 進む |
| Alt+↑ / Backspace | 上の階層へ |
| Ctrl+L / Alt+D / F4 | アドレスバーを編集 |
| Ctrl+F | 絞り込み |
| F5 | 再読み込み |
| Ctrl+Shift+C | パスをコピー |
| Ctrl+Shift+G | クリップボードのパスへ移動 |
| Ctrl+C / X / V | ファイルのコピー / 切り取り / 貼り付け |
| Delete / Shift+Delete | ごみ箱へ / 完全に削除 |
| F2 | 名前の変更 |
| Ctrl+Shift+N | 新しいフォルダー |
| Ctrl+1〜7 / Ctrl+0 | タグのトグル / タグをすべて外す |
| Ctrl+H | 隠しファイルの表示切替 |

### 4.10 起動・単一インスタンス（P1）

- `FileDock.exe [パス…]`。既に起動していれば名前付きパイプで既存インスタンスへパスを渡し、そのウィンドウで新しいタブとして開いて前面に出し、自分は終了する。
- 引数のパスは `PathInput.TryParse` で解釈。
- 起動時: `RestoreSessionOnStartup` ならセッション復元、無ければ `StartupFolder`（空ならユーザーフォルダ）。

### 4.11 設定画面（P1）

- 起動時に前回のタブを復元 / 隠しファイル / 拡張子 / タブ名の最大幅 / 一覧のフォントサイズ / パスコピーの既定形式 / タグ DB の場所（表示と「フォルダを開く」）/ ポーリング間隔。
- 保存は `ISettingsStore.Save`。変更は即時に全タブへ反映。

### 4.12 見た目

- AvalonDock の VS2013 Light テーマを基調。フォントは `Segoe UI, Yu Gothic UI`。一覧のフォントサイズは設定値（既定 13）。
- 行の高さ 22px 程度（エクスプローラーの詳細表示と同程度の密度）。選択色はアクセント色の薄い塗り。
- 状態で文言が変わる要素（監視状態など）は最長の文言が収まる固定幅にし、切替で周囲を動かさない。トースト・警告は重ねて表示し、既存の要素を押し出さない。
- ダークテーマ（P2）。

## 5. 保存するデータ（`ISettingsStore.DataDirectory`）

| ファイル | 内容 |
|---|---|
| settings.json | `AppSettings` |
| layout.xml | AvalonDock のレイアウト（各 LayoutContent の ContentId でタブと結びつける） |
| session.json | タブの状態: ContentId → { kind: folder/tag, path or tagId, 並べ替え列・方向 } |
| tags.db | タグ（SQLite） |

レイアウトの復元に失敗したら既定レイアウトに戻す（起動不能にしない）。

## 6. 検証用キャプチャモード（P0、App が実装）

人手を介さず見た目を確認するため、App に次のコマンドライン モードを持たせる。

```
FileDock.exe --capture <out.png> [--data-dir <dir>] [--open <path>]... [--open-tag <タグ名>] [--split]
             [--select <名前>] [--capture-size 1400x900] [--capture-delay-ms 1500]
```

- 単一インスタンス処理とセッション保存をしない。`--data-dir` は `FILEDOCK_DATA_DIR` と同じ扱い（本番の設定・タグを汚さない）。
- ウィンドウは画面外（仮想スクリーンの外）に `ShowActivated=false` で出し、ユーザーの作業を邪魔しない。
- `--open` ごとにタブを開く。`--split` は 2 つ目のタブを新しい縦グループへ移して左右分割にする。`--open-tag` はタグのタブを開く。`--select` は最初のタブでその名前の項目を選択。
- 指定時間後に MainWindow を `RenderTargetBitmap` で PNG に保存して終了（終了コード 0。失敗は 1 と stderr）。

## 7. 実装時の約束

- 担当外のプロジェクトのファイルを編集しない。契約のシグネチャを変えない（追加は可、報告に書く）。
- ビルドは担当プロジェクト単位（`dotnet build src/FileDock.Core` 等）。警告は増やさない。
- テストでクリップボード・ユーザーのファイルに触らない。ファイル操作のテストは一時フォルダ内だけ。テストで UI（メニュー・ダイアログ）を出さない。
- git の commit / push はしない（統合側で行う）。
- コメントは日本語で、意図が自明でない所にだけ書く。
