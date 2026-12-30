# fd-step2mesh

MiruDock の 3D プレビュー用に、STEP・IGES を三角形のメッシュ（FDMESH 形式）へ変換する小さなコマンドです。[Open CASCADE Technology](https://github.com/Open-Cascade-SAS/OCCT)（OCCT）で読み、三角形に分けます。表示（回転・拡大）は MiruDock（C#）の側で行い、このプログラムは変換だけを受け持ちます。

## 使い方

```text
fd-step2mesh <入力> <出力> [--deflection <相対値>] [--angle <ラジアン>]
fd-step2mesh --selftest <出力フォルダー>
```

1. 入力: `.step` / `.stp`（`STEPCAFControl_Reader`）、`.iges` / `.igs`（`IGESCAFControl_Reader`）。組立の構造、部品の名前と色を読みます。長さは mm にそろえます。
2. `--deflection`: 三角形と曲面のずれの許容。外形（全体の外接箱）の対角の長さに対する比で、既定は `0.001`。
3. `--angle`: 隣り合う三角形の角度の許容（ラジアン）。既定は `0.35`。
4. 標準エラーに、進み具合を 1 行ずつ出します: `progress: read` → `progress: transfer` → `progress: mesh` → `progress: collect` → `progress: write` → `done: parts=<数> triangles=<数> ms=<時間>`。失敗したときは `error: ...`。
5. 終了コード: `0` 成功、`1` 引数の誤り、`2` 読めない（形式が違う・壊れている・OCCT の例外）、`3` 形が空（三角形が 1 つも無い）、`4` 書けない。
6. 出力は `<出力>.tmp<pid>` に書いてから名前を変えるので、途中で止まっても半端なファイルは残りません。
7. `--selftest`: OCCT で箱・円筒 2 つ・穴の開いた板の組立を作って色と名前を付け、STEP（mm と m）と IGES に書き、それを変換して読み戻し、部品と色の数・外接箱・体積（巻きの向き）・法線の向きを検査します。

## 出力の形式（FDMESH 版 1）

リトルエンディアン。

```text
8 バイト  magic "FDMESH" + 0x00 + 0x01（版 1）
uint32    partCount
各 part:
  uint32  nameByteLength, UTF-8 の名前
  float   r, g, b, a（0〜1。色なしなら a = -1）
  uint32  vertexCount, uint32 triangleCount
  float   positions[vertexCount*3]（mm）
  float   normals[vertexCount*3]（単位ベクトル）
  uint32  indices[triangleCount*3]
```

1. part は「部品のインスタンス × 色」ごとに 1 つです。同じ部品の同じ色の face は 1 つの part にまとめます。
2. 位置は組立の配置（`TopLoc_Location`）を当てた後の、全体の座標（mm）です。
3. 三角形の巻きは外向き（反時計回りが表）。face の向きが REVERSED のときは巻きを反転してあります。
4. 法線は三角形分割の法線（OCCT が曲面から求めたもの）を、配置と face の向きを当てて出します。無いときは三角形の面積で重みを付けた平均です。face の境目では頂点を共有しないので、稜線はくっきり出ます。
5. 色は XCAF の色（face・部品・インスタンス・親の順に引き継いだもの）を sRGB で出します。どこにも色が無ければ a = -1 です。
6. 名前はインスタンスの名前、無ければ部品の名前です。どちらも無ければ空です。

## ビルド

必要なもの: Visual Studio 2022（C++ のデスクトップ開発）、CMake 3.21 以上、git、PowerShell 7（pwsh）。

```text
git clone https://github.com/microsoft/vcpkg C:\dev\vcpkg
C:\dev\vcpkg\bootstrap-vcpkg.bat -disableMetrics
pwsh native/step2mesh/build.ps1
```

1. OCCT は vcpkg の manifest モード（`vcpkg.json`、`builtin-baseline` で版を固定）で入れます。トリプレットは `x64-windows`（DLL）。初回は OCCT のビルドに時間がかかります。
2. vcpkg の場所は `-VcpkgRoot` → `VCPKG_ROOT` → `VCPKG_INSTALLATION_ROOT`（GitHub Actions の windows-latest に入っている）→ `C:\dev\vcpkg` の順に探します。
3. vcpkg のバイナリキャッシュは `-BinaryCache <フォルダー>` か環境変数 `FD_VCPKG_BINARY_CACHE` で渡します（`VCPKG_BINARY_SOURCES` が既に決まっていればそちらを使います）。CI では、できた `out/` とこのフォルダーを `actions/cache` で残しています（`.github/actions/step2mesh`）。別のタグで残したキャッシュは読めないので、`master` で作って残し（`.github/workflows/step2mesh.yml`）、リリースはそれを取り出します。
4. 出力は `native/step2mesh/out/` に、`fd-step2mesh.exe`、要る DLL、`THIRD-PARTY-NOTICES.txt` をまとめます。中間物は `native/step2mesh/build/` です（どちらも git に入れません）。

## ライセンス

1. このフォルダーのソースは MiruDock と同じ MIT ライセンスです。
2. OCCT は LGPL-2.1 と [Open CASCADE の例外](https://github.com/Open-Cascade-SAS/OCCT/blob/master/OCCT_LGPL_EXCEPTION.txt) のもとで配布されています。fd-step2mesh は OCCT を静的にリンクせず、DLL のまま同梱します。利用者は同じ版の OCCT の DLL を差し替えられます。
3. 同梱する DLL のライセンス文は、ビルドの際に vcpkg の `share/<port>/copyright` から `out/THIRD-PARTY-NOTICES.txt` にまとめます。
