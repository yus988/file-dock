# mirudock-tag（エージェント向けタグ CLI）

MiruDock のタグを Claude Code / Codex などのエージェントやスクリプトから操作するコンソールアプリ。
`MiruDock.exe` と同じフォルダに `mirudock-tag.exe` として入る。仕様は [docs/DESIGN.md](../../docs/DESIGN.md) 4.13。

起動中の MiruDock は約 1 秒で変更を反映する（`PRAGMA data_version` の監視）。アプリを閉じる必要はない。

## コマンド

```
mirudock-tag list
mirudock-tag add <タグ> <パス…> [--create [--color <色>]] [--allow-missing] [--stdin]
mirudock-tag remove <タグ> <パス…> [--stdin]
mirudock-tag clear <パス…> [--stdin]
mirudock-tag show <パス…> [--stdin]
mirudock-tag find <タグ> [--under <フォルダ>]
mirudock-tag create <名前> [--color <色>]
mirudock-tag rename <タグ> <新しい名前>
mirudock-tag color <タグ> <色>
mirudock-tag delete <タグ> --yes
mirudock-tag prune <タグ> --yes
```

- `prune`: 見つからない（`state` が `missing` の）項目からタグを外す。外したドライブ・つながらない NAS（`offline`）の項目は残す。見つからない項目の整理はこれを使い、`exists=false` を `remove` / `clear` に渡さない。
- `<タグ>`: 名前（大文字小文字無視）または `#ID`（`list` で確認）。
- `<色>`: `red orange yellow green blue purple gray none`、または `レッド オレンジ イエロー グリーン ブルー パープル グレイ なし`。
- `<パス>`: 絶対パス・相対パス（カレントフォルダ基準）。前後の引用符は外す。Git Bash・WSL の `/c/…`・`/mnt/c/…`・`/cygdrive/c/…` は `C:\…` として読む（Git Bash は標準入力のパスを変換しないため）。ドライブの無い絶対パス（`\foo`、`/tmp/x`）・ドライブ相対（`C:foo`）は終了コード 1。
- `add` は存在しないパスがあると何も書かずに終了コード 2（`--allow-missing` で許可）。`--create` で無いタグを作る（既にあれば色は変えない）。
- `--stdin`: 改行区切りのパスを標準入力（UTF-8）から読む。大量指定用。引数のパスにも追加できる。
- 共通: `--json`（JSON を 1 個だけ標準出力へ）、`--data-dir <dir>`（`MIRUDOCK_DATA_DIR` と同じ。テスト用）、`--help`、`--`（以降をパスとして扱う）。
- DB の場所はアプリと同じ: `settings.json` の `TagDatabasePath`、無ければ `<データフォルダ>\tags.db`（既定 `%APPDATA%\MiruDock`）。

## 例

PowerShell:

```powershell
mirudock-tag list
mirudock-tag add 案件A .\資料\見積.pdf .\資料\仕様.docx --create --color blue
Get-ChildItem .\案件A -Recurse -File | ForEach-Object FullName | mirudock-tag add 案件A --stdin
mirudock-tag find 案件A --under C:\work --json | ConvertFrom-Json
mirudock-tag show .\資料\見積.pdf
mirudock-tag delete 案件A --yes
```

Windows PowerShell 5.1 では日本語のパイプのため、先に次を実行する（PowerShell 7 は既定で UTF-8）:

```powershell
$OutputEncoding = [Console]::OutputEncoding = [Text.Encoding]::UTF8
```

bash（Git Bash）:

```bash
mirudock-tag add "#8" ./資料/見積.pdf
find ./案件A -type f | mirudock-tag add 案件A --stdin --create
mirudock-tag find 案件A --json | jq -r '.items[] | select(.state == "ok") | .path'
mirudock-tag remove 案件A ./資料/古い.txt
```

## 終了コード

| コード | 意味 |
|---|---|
| 0 | 成功（`find` の該当なしも 0） |
| 1 | 使い方の誤り（不明なコマンド・オプション・色、引数の数、重複したタグ名、`--yes` なしの `delete`） |
| 2 | タグ・パスが見つからない |
| 3 | DB エラー（開けない・ロックが 5 秒以上解けない・`settings.json` を読めない等） |

メッセージは日本語で標準エラーへ。`--json` のときは失敗も JSON で標準出力へ出す。

## JSON（`--json`）

すべて 1 個のオブジェクト。パスは正規化したフルパス。

```jsonc
// 成功時の共通部分
{ "ok": true, "command": "<コマンド名>", ... }
// 失敗時
{ "ok": false, "exitCode": 2, "error": "タグが見つかりません: 案件A" }

// <tag>
{ "id": 8, "name": "案件A", "color": "blue", "sortOrder": 7 }   // color は red…gray / none

// list
"tags": [ { <tag>, "count": 3 } ]
// add
"tag": <tag>, "created": false, "paths": ["指定した全パス"], "added": ["新たに付けたパス"]
// remove（unknown: 存在せず、タグの記録も無いパス。パスの書き間違いの可能性）
"tag": <tag>, "paths": [...], "removed": ["実際に外れたパス"], "unknown": [...]
// clear
"paths": [...], "cleared": ["タグが付いていたパス"], "unknown": [...]
// show
"items": [ { "path": "...", "exists": true, "state": "ok", "tags": [<tag>] } ]
// find（state: ok / missing = 場所には届くのに無い / offline = 外したドライブ・NAS で確かめられない）
"tag": <tag>, "under": "C:\\work" | null, "items": [ { "path": "...", "exists": true, "state": "ok" } ]
// prune
"tag": <tag>, "pruned": 2
// create / rename / color
"tag": <tag>
// delete
"deleted": <tag>, "removedAssignments": 3
```

## 補足

- `find` は、アプリ外で名前変更・移動された項目を NTFS のファイル ID で追跡し、DB を更新してから返す。
- 存在しないデータフォルダを `--data-dir` に渡すと、新しい DB（既定の 7 色）を作る。
