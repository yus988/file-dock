# MiruDock

https://github.com/user-attachments/assets/311e854f-067e-45a9-a480-f056d3996eee

**ファイルをクリックするだけで中身が見える、Windows 用のファイラー（無料）。** 画像・Excel・PDF・PowerPoint・図面・動画・音声・3D モデルを、元のソフトを開かずに確かめられる。

**[⬇ 最新版をダウンロード](https://github.com/yus988/mirudock/releases/latest)**（開いたページの `MiruDock-Setup.exe` をダブルクリックしてインストール）

タブ型で、画面を自由に分割できる。Tablacus Explorer の置き換え用。

前の名前は FileDock（2026-12-30 に変更）。FileDock からは「ヘルプ > 更新を確認」か `MiruDock-Setup.exe` で更新でき、設定・タグ・タブはそのまま引き継ぐ。

- タブを上下左右へ自由に分割・切り離し（Unity / Unreal 型のドッキング。タブをドラッグして離した場所に置く）。レイアウトは次回起動時に復元
- Finder 風のタグ（7 色 + 任意名）。タグパネルから、そのタグの付いたファイルだけを一覧
- パスのコピーを 1 操作で確実に（アドレスバー横のボタン / 行ホバーのボタン / Ctrl+Shift+C）。クリップボードのパスへ移動（Ctrl+Shift+G）
- タブは同じ幅の格子に並ぶ（幅は設定で変更）。開いても閉じてもほかのタブの大きさが変わらず、続けて閉じる間は位置も動かない
- 長いフォルダ名のタブは中央を省略（最大幅は設定で変更）
- フォルダの変更を自動で反映（F5 不要）
- 右クリックはエクスプローラーと同じメニュー（シェル拡張込み）、コピー・移動・削除はエクスプローラーと同じ進捗ダイアログと「元に戻す」
- 表示モード: 詳細 / タイル / 中・大・特大アイコン（サムネイル）。フォルダごとに記憶（Ctrl+Shift+1/2/3/6/7、Ctrl+ホイール）
- プレビュー パネル（Alt+P）と、Space で大きく見るクイックルック: 中身だけを表示。一覧の音声・動画はマウスを載せた ▶ でその場で再生
  - PDF・Word（.docx）・PowerPoint（.pptx）: ページ送り・拡大・ページの一覧。Office が無くても表示できる。Microsoft Office が入っていれば、自動で原本どおりの表示に切り替わる（オフにもできる）
  - 古い形式（.doc・.ppt）・OpenDocument・RTF など: 入っている Microsoft Office か LibreOffice で変換して表示
  - Excel・CSV: シートのタブ付きの表（Excel が無くても表示。印刷イメージにも切り替えられる）
  - 画像（動く GIF・PSD・複数ページの TIFF も）・動画・音声の波形・行番号付きのテキスト・Markdown・HTML・SVG
  - 圧縮ファイル（zip・7z・rar など）の中の一覧、メール（.eml・.msg）、フォントの見本。そのほかはシェルのサムネイル
- 3D モデル（STL・OBJ・3MF・STEP・IGES・FBX・Blender・Fusion）をプレビューでマウスで回して見る（元のソフトは要らない。Fusion は、動かした部品の位置など一部未対応）。単体のビューアー MiruDock 3D Viewer でも開ける
- 図面（DXF）をプレビューで拡大・移動して見る。線は拡大しても滑らか。同じビューアーで開ける
- クイックアクセスにエクスプローラーのピン留めをそのまま表示。Tablacus Explorer のお気に入りを取り込める（ファイル > お気に入りを取り込む）

設計と仕様は [docs/DESIGN.md](docs/DESIGN.md)。

## インストール（アプリとして使う）

### 別の PC に入れる（インストーラー）

`MiruDock-Setup.exe` をダブルクリックして「インストール」。.NET などは要らない（ランタイム込み）。更新も同じ exe、アンインストールは「設定 > アプリ」から。
インストーラーは開発機で作る（.NET 9 SDK が必要）:

```powershell
pwsh -File tools\build-setup.ps1            # artifacts\MiruDock-Setup.exe
```

### 開発機でソースから入れる

.NET 9 SDK が必要。

```powershell
pwsh -File tools\install.ps1
```

`%LOCALAPPDATA%\Programs\MiruDock` に配置し、スタートメニューに「MiruDock」を登録する（`-Desktop` でデスクトップにも作る）。
スタートの検索で「MiruDock」と打てば起動でき、右クリックからタスクバーにピン留めできる。
更新するときも同じコマンド（起動中なら閉じてから置き換える）。
アイコンは `tools/make_icon.py`（Pillow）で生成した `src/MiruDock.App/Assets/MiruDock.ico`。

## エージェントからタグを付ける

`install.ps1` は、タグ用のコマンドライン `mirudock-tag.exe` を `MiruDock.exe` と同じフォルダ（`%LOCALAPPDATA%\Programs\MiruDock`）に置く。
Claude Code や Codex にシェルから呼ばせれば、「この案件の資料に◯◯タグを付けて」のような依頼をエージェント側で実行できる。
起動中の MiruDock は約 1 秒で変更を拾い、一覧のタグ・タグパネルの件数・タグのタブを更新する。

```powershell
$tag = "$env:LOCALAPPDATA\Programs\MiruDock\mirudock-tag.exe"
& $tag list                                                        # タグ一覧（ID・名前・色・件数）
& $tag add 案件A 見積書.pdf 仕様書.docx --create --color blue      # 無ければ作って付ける（相対パス可）
& $tag find 案件A --under D:\work --json                          # そのタグの付いたパス（機械可読）
Get-ChildItem *.pdf -Name | & $tag add レッド --stdin              # 大量のパスは標準入力から
```

`<タグ>` は名前（`レッド` など。大文字小文字は無視）か `#ID`。全コマンド・オプション・終了コード・JSON の形は [src/MiruDock.Cli/README.md](src/MiruDock.Cli/README.md)。

## 開発中の起動

```powershell
dotnet build src/MiruDock.App -c Release
src\MiruDock.App\bin\Release\net9.0-windows10.0.19041.0\MiruDock.exe
```

`MiruDock.exe <パス>` でそのフォルダを開く。起動済みなら既存のウィンドウに新しいタブとして開く。

## データの場所

`%APPDATA%\MiruDock`（settings.json / workspace.json / tags.db / folderviews.json / logs）。
文書と 3D モデルの変換結果は `%LOCALAPPDATA%\MiruDock`（`doc-cache`・`model-cache`）。文書の変換結果は、30 日使わないか、合計が 500 MB を超えると古い順に消えます。消しても、次に見る時に変換し直すだけです。

## テスト

```powershell
dotnet test tests/MiruDock.Core.Tests
dotnet test tests/MiruDock.Cli.Tests
dotnet test tests/MiruDock.Documents.Tests
dotnet test tests/MiruDock.App.Tests
dotnet run --project tests/MiruDock.Shell.Smoke
```

画面の確認は、画面外に描画して PNG に保存するキャプチャモードで行う（DESIGN.md 6 章）。

## 通信について

MiruDock が自分から通信するのは、**新しい版の確認だけ**です。ファイルの名前・中身・タグ・設定・使い方の記録などを、どこかへ送ることはありません。利用状況の収集や、エラーの報告の送信もしません。

| いつ | 行き先 | 送るもの |
|---|---|---|
| 起動の 10 秒後（設定でオフにできる）と「ヘルプ > 更新を確認」 | `api.github.com`（この repo の最新の Release） | ふつうの HTTPS の要求だけ（`User-Agent: MiruDock-UpdateCheck/1.0`。版・PC・利用者を表す値は付けない） |
| 更新の窓で「更新」を押した時 | `github.com` の Release のファイル | インストーラーのダウンロードの要求だけ |

GitHub には、ほかの Web サイトと同じく、接続元の IP アドレスが伝わります。

文書のプレビューも、外へ読みに行かないように作っています。

- Word・PowerPoint・Excel の新しい形式は、リンクした画像・テンプレートなどの外部への参照を、変換に渡す写しの中で無効にします。
- HTML・SVG は通信を止めた Edge で、LibreOffice は通信を止めた専用の設定で動かします。メールの中の画像は読みに行きません。
- インターネットから入手した印のある Office などの文書は、「ページを表示」を押すまで変換しません（設定で変えられます）。

MiruDock の外の部品の通信は、MiruDock では止められません。

- **文書の変換に使う Microsoft Office**: Office 自身の通信（ライセンスの確認・利用状況の送信など）は、ふだん Office を使う時と同じです。古い形式（.doc・.ppt・.rtf など）の中の外部への参照は、MiruDock では無効にできません。

- **右クリックのメニューとサムネイル**: エクスプローラーと同じ仕組みを使うので、ほかのアプリが Windows に足した項目（Dropbox・OneDrive など）は MiruDock の中で動きます。その項目が通信するかは、それぞれのアプリによります（エクスプローラーで使う時と同じです）。
- **ネットワーク上のフォルダ**: 開いたネットワークのフォルダ（`\\server\share` など）やクラウドのフォルダは、ふつうにそこを読みに行きます。

STEP・IGES の変換プログラム（`step2mesh\fd-step2mesh.exe`）は通信しません。

### 確かめ方

1. **通信を止めて使う**: 設定の「起動時に新しい版を確認する」をオフにすると、MiruDock は自分からは一切通信しません。Windows Defender ファイアウォールで `MiruDock.exe` の送信を止めても、更新の確認のほかは同じように使えます。
2. **通信を見る**: リソース モニター（`resmon`）の「ネットワーク」タブで `MiruDock.exe` を選ぶと、つないでいる相手が出ます。PowerShell なら次のとおりです。

   ```powershell
   Get-NetTCPConnection -OwningProcess (Get-Process MiruDock).Id -ErrorAction SilentlyContinue
   ```

3. **ソースを読む**: 通信の部品（HttpClient など）を使ってよいのは `src/MiruDock.App/Services/UpdateService.cs` だけ、と自動テスト（`tests/MiruDock.Core.Tests/NetworkAccessTests.cs`）で決めています。ほかのファイルで使うとテストが失敗します。
4. **配っている exe がこのソースから作られたかを確かめる**: Release のインストーラーは GitHub Actions がこの repo から作り、出どころの証明（build provenance）を付けています。[GitHub CLI](https://cli.github.com/) で確かめられます。

   ```powershell
   gh attestation verify MiruDock-Setup.exe --repo yus988/mirudock
   ```

## ライセンス

MIT（[LICENSE](LICENSE)）。使っているライブラリ（CommunityToolkit.Mvvm・Markdig・NAudio）はそれぞれのライセンスに従う。

STEP・IGES の変換プログラム（`step2mesh\`）は [Open CASCADE Technology](https://github.com/Open-Cascade-SAS/OCCT)（LGPL-2.1 と Open CASCADE の例外）を DLL のまま同梱しています。ライセンス文は `step2mesh\THIRD-PARTY-NOTICES.txt`、作り方は [native/step2mesh/README.md](native/step2mesh/README.md)。
