# fd-step2mesh のビルド（Release）。出力は native/step2mesh/out/ に exe・要る DLL・THIRD-PARTY-NOTICES をまとめる。
#
#   pwsh native/step2mesh/build.ps1 [-VcpkgRoot <path>] [-BinaryCache <dir>] [-Triplet x64-windows] [-Clean]
#
# vcpkg の場所: -VcpkgRoot > $env:VCPKG_ROOT > $env:VCPKG_INSTALLATION_ROOT（GitHub Actions の windows-latest）> C:\dev\vcpkg
# バイナリキャッシュ: -BinaryCache > $env:FD_VCPKG_BINARY_CACHE。指定するとそのフォルダーを読み書きのキャッシュにする
#   （$env:VCPKG_BINARY_SOURCES が既に決まっていれば、そちらを優先して何もしない）。
[CmdletBinding()]
param(
    [string]$VcpkgRoot,
    [string]$BinaryCache,
    [string]$Triplet = 'x64-windows',
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$buildDir = Join-Path $here 'build'
$outDir = Join-Path $here 'out'

if (-not $VcpkgRoot) { $VcpkgRoot = $env:VCPKG_ROOT }
if (-not $VcpkgRoot) { $VcpkgRoot = $env:VCPKG_INSTALLATION_ROOT }
if (-not $VcpkgRoot) { $VcpkgRoot = 'C:\dev\vcpkg' }
$toolchain = Join-Path $VcpkgRoot 'scripts\buildsystems\vcpkg.cmake'
if (-not (Test-Path $toolchain)) {
    throw "vcpkg が見つかりません: $VcpkgRoot（git clone https://github.com/microsoft/vcpkg して bootstrap-vcpkg.bat を実行してください）"
}
if (-not (Test-Path (Join-Path $VcpkgRoot 'vcpkg.exe'))) {
    & (Join-Path $VcpkgRoot 'bootstrap-vcpkg.bat') -disableMetrics
    if ($LASTEXITCODE -ne 0) { throw 'bootstrap-vcpkg.bat に失敗しました' }
}

if (-not $BinaryCache) { $BinaryCache = $env:FD_VCPKG_BINARY_CACHE }
if ($BinaryCache -and -not $env:VCPKG_BINARY_SOURCES) {
    New-Item -ItemType Directory -Force $BinaryCache | Out-Null
    $env:VCPKG_BINARY_SOURCES = "clear;files,$((Resolve-Path $BinaryCache).Path),readwrite"
}

if ($Clean -and (Test-Path $buildDir)) { Remove-Item -Recurse -Force $buildDir }

$sw = [Diagnostics.Stopwatch]::StartNew()
# 生成器は指定しない（入っている一番新しい Visual Studio を cmake が選ぶ。ランナーの VS の版が変わっても動くように）
cmake -S $here -B $buildDir -A x64 `
    "-DCMAKE_TOOLCHAIN_FILE=$toolchain" "-DVCPKG_TARGET_TRIPLET=$Triplet"
if ($LASTEXITCODE -ne 0) { throw 'cmake の構成に失敗しました' }
cmake --build $buildDir --config Release --parallel
if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました' }

# out/ を作り直す。exe と、vcpkg の applocal が exe の横に写した DLL（依存をたどったものだけ）を集める。
$releaseDir = Join-Path $buildDir 'Release'
if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
New-Item -ItemType Directory -Force $outDir | Out-Null
Copy-Item (Join-Path $releaseDir 'fd-step2mesh.exe') $outDir
Get-ChildItem $releaseDir -Filter '*.dll' | Copy-Item -Destination $outDir

# 同梱する DLL のライセンス文をまとめる。
$share = Join-Path $buildDir "vcpkg_installed\$Triplet\share"
$notices = @(
    'fd-step2mesh は次のライブラリを DLL のまま同梱しています（静的リンクしていません）。',
    'Open CASCADE Technology のソースは https://github.com/Open-Cascade-SAS/OCCT で入手できます。',
    ''
)
foreach ($port in Get-ChildItem $share -Directory | Sort-Object Name) {
    $copyright = Join-Path $port.FullName 'copyright'
    if (-not (Test-Path $copyright)) { continue }
    if ($port.Name -like 'vcpkg-*') { continue }   # ビルド用の道具（同梱しない）
    $notices += '=' * 78
    $notices += "$($port.Name)"
    $notices += '=' * 78
    $notices += (Get-Content -Raw $copyright)
    $notices += ''
}
Set-Content -Path (Join-Path $outDir 'THIRD-PARTY-NOTICES.txt') -Value $notices -Encoding utf8NoBOM

$sw.Stop()
$files = Get-ChildItem $outDir
$size = ($files | Measure-Object Length -Sum).Sum
Write-Host ("出力: {0}（{1} ファイル、{2:N1} MB、{3:mm\:ss}）" -f $outDir, $files.Count, ($size / 1MB), $sw.Elapsed)
