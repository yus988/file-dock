<#
.SYNOPSIS
  ダブルクリックで入れるインストーラー artifacts\FileDock-Setup.exe を作る（DESIGN 8）。
  中身は自己完結（.NET のランタイム込み）の FileDock と filedock-tag。入れる先の PC に .NET も開発ツールも要らない。

.PARAMETER Version
  タグの版（例 2026.12.13、同じ日の 2 つ目以降は 2026.12.13.2）。GitHub Actions の release.yml がタグ vYYYY.M.D から渡す。
  省くとローカルのビルド（開発版。版は「日付 (commit)」）になる。

.PARAMETER CopyTo
  できた FileDock-Setup.exe を、このフォルダーにもコピーする（例: 別の PC と同期しているフォルダー）。

.EXAMPLE
  pwsh -File tools\build-setup.ps1
#>
param([string]$Version, [string]$CopyTo, [switch]$NoStep)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$payloadDir = Join-Path $artifacts 'setup-payload'
$payloadZip = Join-Path $artifacts 'setup-payload.zip'
$setupOut = Join-Path $artifacts 'setup'
$setupExe = Join-Path $artifacts 'FileDock-Setup.exe'

# タグの版は exe の版（AssemblyVersion・FileVersion・InformationalVersion）にも入れる。各部は 65534 まで
$versionProps = @()
if ($Version) {
    if ($Version -notmatch '^\d{4}\.\d{1,2}\.\d{1,2}(\.\d{1,5})?$') { throw "-Version は 2026.12.13 か 2026.12.13.2 の形で指定します: $Version" }
    $versionProps = @("-p:Version=$Version")
}

# 前回の残りを持ち込まないよう、毎回空にしてから出力する（どれもこのスクリプトが作るフォルダー）
foreach ($p in $payloadDir, $setupOut) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }

dotnet publish (Join-Path $root 'src\FileDock.App\FileDock.App.csproj') -c Release -r win-x64 --self-contained true @versionProps -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw 'FileDock の dotnet publish に失敗しました。' }
# filedock-tag（DESIGN 4.13）も同じフォルダーへ。ランタイム・共有の DLL は同じ版なので重ねてよい
dotnet publish (Join-Path $root 'src\FileDock.Cli\FileDock.Cli.csproj') -c Release -r win-x64 --self-contained true @versionProps -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw 'filedock-tag の dotnet publish に失敗しました。' }
# 3D ビューアー（FileDock3D.exe、DESIGN 4.14.1）も同じフォルダーへ
dotnet publish (Join-Path $root 'src\FileDock.ModelViewer\FileDock.ModelViewer.csproj') -c Release -r win-x64 --self-contained true @versionProps -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw 'FileDock3D の dotnet publish に失敗しました。' }
# STEP・IGES の変換プログラム（native/step2mesh/build.ps1 で先にビルドしておく）。配る物には必ず入れる（-NoStep で外せる）
$stepOut = Join-Path $root 'native\step2mesh\out'
if (Test-Path (Join-Path $stepOut 'fd-step2mesh.exe')) {
    Copy-Item $stepOut (Join-Path $payloadDir 'step2mesh') -Recurse
} elseif (-not $NoStep) {
    throw 'native\step2mesh\out が無い（先に pwsh native/step2mesh/build.ps1 を実行する。外すなら -NoStep）。'
}

# 版（version.txt・source.json。DESIGN 8.1）。version.txt はインストーラーの画面と「設定 > アプリ」に出る。
# タグの版なら "2026.12.13"、ローカルのビルドなら日付と commit（未 commit の変更があれば +）
. (Join-Path $PSScriptRoot 'buildinfo.ps1')
$version = Write-BuildInfo -Root $root -OutDir $payloadDir -Version $Version

Compress-Archive -Path (Join-Path $payloadDir '*') -DestinationPath $payloadZip -CompressionLevel Optimal

dotnet publish (Join-Path $root 'src\FileDock.Setup\FileDock.Setup.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    "-p:PayloadZip=$payloadZip" @versionProps -o $setupOut
if ($LASTEXITCODE -ne 0) { throw 'インストーラーの dotnet publish に失敗しました。' }
Copy-Item (Join-Path $setupOut 'FileDock-Setup.exe') $setupExe -Force

$size = '{0:0} MB' -f ((Get-Item $setupExe).Length / 1MB)
Write-Host "インストーラー: $setupExe（$size、版 $version）"
if ($CopyTo) {
    Copy-Item $setupExe (Join-Path $CopyTo 'FileDock-Setup.exe') -Force
    Write-Host "コピー: $(Join-Path $CopyTo 'FileDock-Setup.exe')"
}
