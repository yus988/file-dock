# FileDock 設計書

Tablacus Explorer の代わりに使う、タブ型の Windows 用ファイラー。
Unity のようにパネルを上下左右へ自由にドッキングでき、macOS Finder のようなタグを持つ。

## 1. 解決したい不満と対応する機能

| 不満（Tablacus Explorer） | FileDock での対応 |
|---|---|
| アドレス（パス）が素直にコピーできない。Ctrl+V を何度か押さないと貼れない | パスのコピーは Win32 API で即時に設定し、読み戻して確認する（遅延レンダリングをしない）。アドレスバー横のボタン・行ホバーのボタン・Ctrl+Shift+C の 1 操作でコピー。逆に、クリップボードのパスへ 1 操作で移動（Ctrl+Shift+G）。貼り付けたパスの `"…"`・`file:///`・`/` 区切り・`%ENV%` を解釈する |
| タブ名を省略できず、長いフォルダ名でタブが横長になる | タブ名を中央省略（`とても長いフォル…名前_v2`）。最大幅は設定で変更可。フルパスはツールチップ。同名タブは親フォルダ名を付けて区別 |
| ファイルが変わっても F5 を押さないと更新されない | フォルダごとに FileSystemWatcher で監視し、差分だけ即時反映（選択・スクロール位置を保つ）。ネットワークドライブ・監視失敗時はポーリングで補う |
| （要望）Unity のように上下左右へ自由に分割したい | 自前のドッキング（Unity / Unreal / dockview 型）。タブをドラッグすると、カーソル位置に応じて「左右上下に分割」「タブとして追加」の行き先がハイライトされ、離すとそこに入る。サイドパネルも同じ扱い。レイアウトは終了時に保存し、次回復元 |
| （要望）エージェントにタグ付けを任せたい | タグ操作の CLI（`filedock-tag.exe`）。Claude Code / Codex がシェルから呼ぶ。起動中のアプリは DB の外部変更を検知して即時に表示を更新 |
| （要望）Finder のタグ | 7 色 + 任意名のタグ。右クリック・Ctrl+1〜7 で付与。名前の横に色の点。タグパネルからタグを選ぶと、場所に関係なくそのタグの付いたファイルだけを一覧するタブを開く |

## 2. 技術選定

- **C# / WPF / .NET 9（net9.0-windows）**。ユーザーの既存ツール（codex-window-switcher）と同じ。シェル連携（コンテキストメニュー・ファイル操作・アイコン）は COM / P/Invoke で直接扱える。
- **ドッキング: 自前実装（4.1）**。初版は AvalonDock（Visual Studio 型: ドッキングガイドの十字に落とす、ドラッグ中にタブがフローティング窓になる）だったが、ユーザーが Unity / Unreal 型（Hapbeat Studio が使う dockview と同じ操作感）を望んだため置き換えた（2026-10-10）。
- **描画: 既定はソフトウェア描画**（`RenderOptions.ProcessRenderMode = SoftwareOnly`）。ユーザー環境（NVIDIA RTX 5070 + Meta Virtual Monitor + 3 画面）で、ハードウェア描画時に描画の欠け・ホバーでのちらつきが出たため。設定で GPU 描画に戻せる。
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
    Docking/                     ← 自前のドッキング（4.1）
  src/FileDock.Cli/              ← タグ CLI（AssemblyName=filedock-tag、4.13）
  tests/FileDock.Core.Tests/
```

- 契約（インターフェース・モデル・静的ヘルパーのシグネチャ）は作成済み。**契約のシグネチャは変えない**。どうしても必要なら追加（オーバーロード・新メンバー）で対応し、報告に書く。
- Core と Shell は互いに参照しない。App が両方を参照し、`AppServices`（コンポジションルート）で組み立てる。

## 4. 機能仕様

優先度: **P0** = 初版に必須、**P1** = 初版に入れる、**P2** = 余力があれば（入れなかった場合は報告に列挙）。

### 4.1 ウィンドウとドッキング（P0）— Unity / Unreal / dockview 型

**モデル**（ウィンドウごとに 1 本の木）:
- `DockSplit`（向き = 横並び / 縦並び、子ノード列、各子の比率）と `DockGroup`（タブ列 `DockItem[]`、アクティブなタブ）の木。
- `DockItem` = タブ 1 つ。種類は フォルダ / タグ / パネル（クイックアクセス、タグ一覧）。中身の View（FolderView・パネル）はアイテムが生きている間ずっと同じインスタンスを使い回す（移動しても作り直さない。監視・選択・スクロール・履歴を保つ）。View の破棄はタブを閉じたときだけ（Unloaded で破棄しない）。
- Unity と同じく「文書領域」という特別な場所は無く、すべてのグループが対等。パネルもフォルダタブも同じ操作で動かせる。

**表示**:
- `DockGroup` = タブ帯（高さ 30px 程度）+ 中身。タブはアイコン + 表示名（4.2）+ 閉じるボタン（アクティブ・ホバー時に表示。幅は常に確保してずれない）。
- アクティブなグループのアクティブタブは上端にアクセント色の線。非アクティブなグループは控えめに。
- タブがあふれたら、タブ帯をマウスホイールで横スクロール + 右端の「▾」で全タブの一覧から選択。
- グループ間はスプリッター（ドラッグで比率変更、最小幅・高さ 120px）。

**タブのドラッグ**（dockview の既定と同じ挙動）:
- タブを押して最小ドラッグ距離を超えたらドラッグ開始。ウィンドウはその場に残る（ドラッグ中にフローティング窓を作らない）。カーソル付近に半透明のタブ見出し（ゴースト）を出す。
- カーソル下の行き先を判定し、行き先を半透明のアクセント色（枠付き）でプレビューする:
  - **タブ帯の上** → その位置に挿入（タブ間に縦線の挿入マーカー）。
  - **グループの中身の端 20% の範囲** → その辺に分割（プレビューはグループの左右上下の半分）。角は近い辺を優先。
  - **グループの中身の中央** → そのグループにタブとして追加（プレビューはグループ全体）。
  - **ウィンドウの外周 24px** → ウィンドウ全体の端に分割（プレビューはウィンドウ幅・高さの 30% の帯）。
  - **どのウィンドウの上でもない**（画面の外側）→ そのタブだけのフローティングウィンドウを作る（P1）。
- 離したらモデルを更新: 元のグループから外し（空になったグループは消し、子が 1 つになった分割は親へ畳む）、行き先へ追加。分割するとき、親の分割が同じ向きなら隣に挿入して行き先の幅を半分に分け、違う向きなら行き先を新しい分割で包む（50:50）。
- Esc・マウスキャプチャの喪失で取り消し。1 タブしか無いグループを自分自身へ落とすのは何もしない。
- 複数ウィンドウ（メイン + フローティング）の間でもドラッグできる（スクリーン座標で判定し、手前のウィンドウを優先）。

**その他**:
- 新しいフォルダタブ（Ctrl+T、中クリック、パスの受け渡しなど）は、アクティブなグループがフォルダ・タグのタブを含んでいればそこへ。含んでいなければ、最後にアクティブだったフォルダ・タグのグループへ。それも無ければ、ルートの右側に新しいグループを作る。
- パネル（クイックアクセス・タグ）は各 1 つ。閉じたら非表示にし、「表示」メニューから再表示（最後にあった場所、無ければ左端の列）。
- フローティングウィンドウを閉じると、中のフォルダ・タグのタブは閉じる（Ctrl+Shift+T で開き直せる）。パネルは非表示になる。
- タブの右クリック: パスをコピー / タブを複製 / 閉じる / 他のタブを閉じる / 右側のタブを閉じる / 閉じたタブを開き直す / 右に分割 / 下に分割 / 新しいウィンドウに切り離す / お気に入りに追加 / エクスプローラーで開く / ターミナルで開く。
- 既定レイアウト: 横並びの分割で、左列（幅 20%）= 縦並びの分割（クイックアクセス 60% / タグ 40%）、右 = フォルダタブのグループ。
- 終了時に workspace.json（木の構造、比率、各グループのタブとアクティブタブ、アクティブなグループ、フローティングウィンドウの位置と大きさ、各タブの状態: 種類・パス or タグ ID・並べ替え）を保存し、起動時に復元。失敗したら既定レイアウト。旧版の layout.xml / session.json は読まない。

**タイトルバー**（P0）:
- 標準のタイトルバーを自前のものに置き換え（WindowChrome）、1 行に「アプリアイコン / メニュー（ファイル・表示）/ ドラッグできる空き領域とタイトル（アクティブなタブのパス）/ 最小化・最大化・閉じる」を並べる。高さ 32px。
- 最大化ボタンの上では WM_NCHITTEST に HTMAXBUTTON を返し、Windows 11 のスナップレイアウトを出す（ホバー・押下の表示は WM_NCMOUSEMOVE 等で自前に管理）。閉じるボタンのホバーは赤（#C42B1C）。
- 空き領域: ドラッグで移動、ダブルクリックで最大化 / 元に戻す、右クリックでシステムメニュー。Alt+F / Alt+V でメニューを開ける。
- 最大化時に画面外へはみ出さないよう余白を補正。角丸と影は DWM のものを残す（`AllowsTransparency` は使わない）。
- フローティングウィンドウも同じ見た目のタイトルバー（メニューなし）。

- メニュー: ファイル（新しいタブ / タブを閉じる / 閉じたタブを開き直す / 設定… / 終了）、表示（隠しファイル / 拡張子 / クイックアクセス / タグ / レイアウトをリセット）。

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

- 起動時に前回のタブを復元 / 隠しファイル / 拡張子 / タブ名の最大幅 / 一覧のフォントサイズ / パスコピーの既定形式 / タグ DB の場所（表示と「フォルダを開く」）/ ポーリング間隔 / GPU で描画する（既定オフ。「表示が乱れる場合はオフ」。再起動で反映）。
- 保存は `ISettingsStore.Save`。変更は即時に全タブへ反映。

### 4.12 見た目

- 明るい配色（旧 AvalonDock VS2013 Light と同程度）。フォントは `Segoe UI, Yu Gothic UI`。一覧のフォントサイズは設定値（既定 13）。
- 描画は既定でソフトウェア（`AppSettings.UseHardwareRendering = false`）。起動時にログへ描画モードと `RenderCapability.Tier` を書く。
- 層付きウィンドウ（`AllowsTransparency=true` の Window / Popup）は使わない（描画の乱れ・負荷の原因になりやすい）。ドラッグのゴーストやプレビューはウィンドウ内の装飾レイヤー（Adorner）で描く。
  - 例外: WPF 標準の ToolTip と ContextMenu は WPF が `AllowsTransparency=true` に固定しているため層付きのまま（タイトルバーのメニューだけは自前テンプレートで層なし）。既定のソフトウェア描画では問題が出ていない。GPU 描画で乱れが出たら、自前の層なし Popup に置き換える。
- 行の高さ 22px 程度（エクスプローラーの詳細表示と同程度の密度）。選択色はアクセント色の薄い塗り。
- 状態で文言が変わる要素（監視状態など）は最長の文言が収まる固定幅にし、切替で周囲を動かさない。トースト・警告は重ねて表示し、既存の要素を押し出さない。
- ダークテーマ（P2）。

## 5. 保存するデータ（`ISettingsStore.DataDirectory`）

| ファイル | 内容 |
|---|---|
| settings.json | `AppSettings` |
| workspace.json | ドッキングの木・比率・各グループのタブ・フローティングウィンドウ・各タブの状態（4.1） |
| tags.db | タグ（SQLite、WAL）。アプリと `filedock-tag.exe` が同時に開く |

レイアウトの復元に失敗したら既定レイアウトに戻す（起動不能にしない）。

### 4.13 エージェント向けタグ CLI（P0）

`filedock-tag.exe`（コンソールアプリ、`src/FileDock.Cli`、Core のみ参照）。インストール先は `FileDock.exe` と同じフォルダ。
Claude Code / Codex がシェルから呼び、「この案件の資料に◯◯タグを付けて」のような依頼を実行できるようにする。

| コマンド | 動作 |
|---|---|
| `list` | タグ一覧（ID・名前・色・件数） |
| `add <タグ> <パス…>` | 付与。`--create [--color <色>]` で無ければ作る。存在しないパスはエラー（`--allow-missing` で許可） |
| `remove <タグ> <パス…>` / `clear <パス…>` | 外す / すべて外す |
| `show <パス…>` | 各パスのタグ |
| `find <タグ> [--under <フォルダ>]` | そのタグの付いたパス（見つからないものは印を付ける） |
| `create <名前> [--color <色>]` / `rename <タグ> <新しい名前>` / `color <タグ> <色>` / `delete <タグ> --yes` | タグ定義の操作 |

- `<タグ>` は名前（大文字小文字無視）または `#ID`。色は `red orange yellow green blue purple gray none` と日本語名（レッド…）。
- パスは相対パス可（カレントフォルダ基準で正規化）。`--stdin` で改行区切りのパスを標準入力から読む（大量指定用）。
- 共通: `--json`（機械可読な出力）、`--data-dir <dir>`（`FILEDOCK_DATA_DIR` と同じ。テスト用）。DB の場所はアプリと同じ解決（settings.json の TagDatabasePath、無ければ DataDirectory\tags.db）。
- 終了コード: 0 成功 / 1 使い方の誤り / 2 タグ・パスが見つからない / 3 DB エラー。メッセージは日本語、`--help` あり。
- 同時アクセス: 接続ごとに `busy_timeout = 5000`。起動中のアプリは `PRAGMA data_version` を約 1 秒ごとに確認し、他プロセスの書き込みを検知したら `TagsChangedEventArgs.ReloadAll = true`（DefinitionsChanged も true）を発火 → 全タブがタグを読み直し、タグパネルの件数・タグタブも更新する。

## 6. 検証用キャプチャモード（P0、App が実装）

人手を介さず見た目を確認するため、App に次のコマンドライン モードを持たせる。

```
FileDock.exe --capture <out.png> [--data-dir <dir>] [--open <path>]... [--open-tag <タグ名>] [--split]
             [--select <名前>] [--capture-size 1400x900] [--capture-delay-ms 1500]
```

- 単一インスタンス処理とセッション保存をしない。`--data-dir` は `FILEDOCK_DATA_DIR` と同じ扱い（本番の設定・タグを汚さない）。
- ウィンドウは画面外（仮想スクリーンの外）に `ShowActivated=false` で出し、ユーザーの作業を邪魔しない。
- `--open` ごとにタブを開く。`--split` は 2 つ目のタブを 1 つ目のグループの右に分割して左右に並べる。ドッキングの確認用に、ドラッグ中のプレビュー表示と、ドロップ後の配置を撮るフラグも持つ（例: `--capture-drag <タブ番号>:<グループ番号>:<left|right|top|bottom|center|tab:N|root-left…>` と `--capture-drop`）。`--open-tag` はタグのタブを開く。`--select` は最初のタブでその名前の項目を選択。
- 指定時間後に MainWindow を `RenderTargetBitmap` で PNG に保存して終了（終了コード 0。失敗は 1 と stderr）。

## 7. 実装時の約束

- 担当外のプロジェクトのファイルを編集しない。契約のシグネチャを変えない（追加は可、報告に書く）。
- ビルドは担当プロジェクト単位（`dotnet build src/FileDock.Core` 等）。警告は増やさない。
- テストでクリップボード・ユーザーのファイルに触らない。ファイル操作のテストは一時フォルダ内だけ。テストで UI（メニュー・ダイアログ）を出さない。
- git の commit / push はしない（統合側で行う）。
- コメントは日本語で、意図が自明でない所にだけ書く。
