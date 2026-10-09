# FileDock

タブ型の Windows 用ファイラー。Tablacus Explorer の置き換え用。

- タブを上下左右へ自由に分割・切り離し（Unity / Visual Studio 型のドッキング）。レイアウトは次回起動時に復元
- Finder 風のタグ（7 色 + 任意名）。タグパネルから、そのタグの付いたファイルだけを一覧
- パスのコピーを 1 操作で確実に（アドレスバー横のボタン / 行ホバーのボタン / Ctrl+Shift+C）。クリップボードのパスへ移動（Ctrl+Shift+G）
- 長いフォルダ名のタブは中央を省略（最大幅は設定で変更）
- フォルダの変更を自動で反映（F5 不要）
- 右クリックはエクスプローラーと同じメニュー（シェル拡張込み）、コピー・移動・削除はエクスプローラーと同じ進捗ダイアログと「元に戻す」

設計と仕様は [docs/DESIGN.md](docs/DESIGN.md)。

## ビルドと起動

.NET 9 SDK が必要。

```powershell
dotnet build src/FileDock.App -c Release
src\FileDock.App\bin\Release\net9.0-windows\FileDock.exe
```

`FileDock.exe <パス>` でそのフォルダを開く。起動済みなら既存のウィンドウに新しいタブとして開く。

## データの場所

`%APPDATA%\FileDock`（settings.json / layout.xml / session.json / tags.db / logs）。

## テスト

```powershell
dotnet test tests/FileDock.Core.Tests
dotnet run --project tests/FileDock.Shell.Smoke
```

画面の確認は、画面外に描画して PNG に保存するキャプチャモードで行う（DESIGN.md 6 章）。
