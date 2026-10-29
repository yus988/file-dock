<#
.SYNOPSIS
  ダブルクリックで入れるインストーラー artifacts\FileDock-Setup.exe を作る（DESIGN 8）。
  中身は自己完結（.NET のランタイム込み）の FileDock と filedock-tag。入れる先の PC に .NET も開発ツールも要らない。

.PARAMETER CopyTo
  できた FileDock-Setup.exe を、このフォルダーにもコピーする（例: 別の PC と同期しているフォルダー）。

.EXAMPLE
  pwsh -File tools\build-setup.ps1
#>
param([string]$CopyTo)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$payloadDir = Join-Path $artifacts 'setup-payload'
$payloadZip = Join-Path $artifacts 'setup-payload.zip'
$setupOut = Join-Path $artifacts 'setup'
$setupExe = Join-Path $artifacts 'FileDock-Setup.exe'

# 前回の残りを持ち込まないよう、毎回空にしてから出力する（どれもこのスクリプトが作るフォルダー）
foreach ($p in $payloadDir, $setupOut) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }

dotnet publish (Join-Path $root 'src\FileDock.App\FileDock.App.csproj') -c Release -r win-x64 --self-contained true -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw 'FileDock の dotnet publish に失敗しました。' }
# filedock-tag（DESIGN 4.13）も同じフォルダーへ。ランタイム・共有の DLL は同じ版なので重ねてよい
dotnet publish (Join-Path $root 'src\FileDock.Cli\FileDock.Cli.csproj') -c Release -r win-x64 --self-contained true -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw 'filedock-tag の dotnet publish に失敗しました。' }

# 版: 日付と commit（未 commit の変更があれば +）。インストーラーの画面と「設定 > アプリ」に出る
$commit = (git -C $root rev-parse --short HEAD).Trim()
$dirty = if (git -C $root status --porcelain) { '+' } else { '' }
$version = '{0:yyyy.MM.dd} ({1}{2})' -f (Get-Date), $commit, $dirty
[IO.File]::WriteAllText((Join-Path $payloadDir 'version.txt'), $version)

Compress-Archive -Path (Join-Path $payloadDir '*') -DestinationPath $payloadZip -CompressionLevel Optimal

dotnet publish (Join-Path $root 'src\FileDock.Setup\FileDock.Setup.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    "-p:PayloadZip=$payloadZip" -o $setupOut
if ($LASTEXITCODE -ne 0) { throw 'インストーラーの dotnet publish に失敗しました。' }
Copy-Item (Join-Path $setupOut 'FileDock-Setup.exe') $setupExe -Force

$size = '{0:0} MB' -f ((Get-Item $setupExe).Length / 1MB)
Write-Host "インストーラー: $setupExe（$size、版 $version）"
if ($CopyTo) {
    Copy-Item $setupExe (Join-Path $CopyTo 'FileDock-Setup.exe') -Force
    Write-Host "コピー: $(Join-Path $CopyTo 'FileDock-Setup.exe')"
}
