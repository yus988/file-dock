# FileDock

タブ型の Windows 用ファイラー。Tablacus Explorer の置き換え用。

- タブを上下左右へ自由に分割・切り離し（Unity / Unreal 型のドッキング。タブをドラッグして離した場所に置く）。レイアウトは次回起動時に復元
- Finder 風のタグ（7 色 + 任意名）。タグパネルから、そのタグの付いたファイルだけを一覧
- パスのコピーを 1 操作で確実に（アドレスバー横のボタン / 行ホバーのボタン / Ctrl+Shift+C）。クリップボードのパスへ移動（Ctrl+Shift+G）
- 長いフォルダ名のタブは中央を省略（最大幅は設定で変更）
- フォルダの変更を自動で反映（F5 不要）
- 右クリックはエクスプローラーと同じメニュー（シェル拡張込み）、コピー・移動・削除はエクスプローラーと同じ進捗ダイアログと「元に戻す」
- 表示モード: 詳細 / タイル / 中・大・特大アイコン（サムネイル）。フォルダごとに記憶（Ctrl+Shift+1/2/3/6/7、Ctrl+ホイール）
- プレビュー パネル（Alt+P）: 中身だけを表示（画像・動画・音声の波形・PDF・行番号付きのテキスト・Office や PSD などのシェルのサムネイル）。一覧の音声・動画はマウスを載せた ▶ でその場で再生
- クイックアクセスにエクスプローラーのピン留めをそのまま表示。Tablacus Explorer のお気に入りを取り込める（ファイル > お気に入りを取り込む）

設計と仕様は [docs/DESIGN.md](docs/DESIGN.md)。

## インストール（アプリとして使う）

### 別の PC に入れる（インストーラー）

`FileDock-Setup.exe` をダブルクリックして「インストール」。.NET などは要らない（ランタイム込み）。更新も同じ exe、アンインストールは「設定 > アプリ」から。
インストーラーは開発機で作る（.NET 9 SDK が必要）:

```powershell
pwsh -File tools\build-setup.ps1            # artifacts\FileDock-Setup.exe
```

### 開発機でソースから入れる

.NET 9 SDK が必要。

```powershell
pwsh -File tools\install.ps1
```

`%LOCALAPPDATA%\Programs\FileDock` に配置し、スタートメニューに「FileDock」を登録する（`-Desktop` でデスクトップにも作る）。
スタートの検索で「FileDock」と打てば起動でき、右クリックからタスクバーにピン留めできる。
更新するときも同じコマンド（起動中なら閉じてから置き換える）。
アイコンは `tools/make_icon.py`（Pillow）で生成した `src/FileDock.App/Assets/FileDock.ico`。

## エージェントからタグを付ける

`install.ps1` は、タグ用のコマンドライン `filedock-tag.exe` を `FileDock.exe` と同じフォルダ（`%LOCALAPPDATA%\Programs\FileDock`）に置く。
Claude Code や Codex にシェルから呼ばせれば、「この案件の資料に◯◯タグを付けて」のような依頼をエージェント側で実行できる。
起動中の FileDock は約 1 秒で変更を拾い、一覧のタグ・タグパネルの件数・タグのタブを更新する。

```powershell
$tag = "$env:LOCALAPPDATA\Programs\FileDock\filedock-tag.exe"
& $tag list                                                        # タグ一覧（ID・名前・色・件数）
& $tag add 案件A 見積書.pdf 仕様書.docx --create --color blue      # 無ければ作って付ける（相対パス可）
& $tag find 案件A --under D:\work --json                          # そのタグの付いたパス（機械可読）
Get-ChildItem *.pdf -Name | & $tag add レッド --stdin              # 大量のパスは標準入力から
```

`<タグ>` は名前（`レッド` など。大文字小文字は無視）か `#ID`。全コマンド・オプション・終了コード・JSON の形は [src/FileDock.Cli/README.md](src/FileDock.Cli/README.md)。

## 開発中の起動

```powershell
dotnet build src/FileDock.App -c Release
src\FileDock.App\bin\Release\net9.0-windows10.0.19041.0\FileDock.exe
```

`FileDock.exe <パス>` でそのフォルダを開く。起動済みなら既存のウィンドウに新しいタブとして開く。

## データの場所

`%APPDATA%\FileDock`（settings.json / workspace.json / tags.db / folderviews.json / logs）。

## テスト

```powershell
dotnet test tests/FileDock.Core.Tests
dotnet test tests/FileDock.Cli.Tests
dotnet test tests/FileDock.App.Tests
dotnet run --project tests/FileDock.Shell.Smoke
```

画面の確認は、画面外に描画して PNG に保存するキャプチャモードで行う（DESIGN.md 6 章）。

## ライセンス

MIT（[LICENSE](LICENSE)）。使っているライブラリ（CommunityToolkit.Mvvm・Markdig・NAudio）はそれぞれのライセンスに従う。
