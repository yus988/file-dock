<#
.SYNOPSIS
  FileDock をビルドして %LOCALAPPDATA%\Programs\FileDock に配置し、スタートメニューにショートカットを作る。
  更新するときも同じコマンドを実行する（インストール版が起動中なら、ウィンドウを閉じて終了を待ってから置き換える）。

.PARAMETER Desktop
  デスクトップにもショートカットを作る。

.EXAMPLE
  pwsh -File tools\install.ps1
#>
param([switch]$Desktop)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\FileDock'
$exe = Join-Path $installDir 'FileDock.exe'
$publishDir = Join-Path $root 'artifacts\publish'

# インストール版が起動中なら閉じる（WM_CLOSE で閉じるので、タブとレイアウトは保存される）。
# 32 ビット版の PowerShell からは 64 ビットのプロセスの Path が読めないため、CIM の ExecutablePath で照合する
$running = Get-CimInstance Win32_Process -Filter "Name='FileDock.exe'" |
    Where-Object { $_.ExecutablePath -and $_.ExecutablePath -ieq $exe } |
    ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
foreach ($p in $running) {
    [void]$p.CloseMainWindow()
    if (-not $p.WaitForExit(15000)) {
        throw 'FileDock が終了しませんでした。手動で閉じてから、もう一度実行してください。'
    }
}

# 前回の publish の残り（消したファイル）を配置先へ持ち込まないよう、毎回空にしてから出力する
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

dotnet publish (Join-Path $root 'src\FileDock.App\FileDock.App.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish に失敗しました。' }

# エージェント向けのタグ CLI（filedock-tag.exe）も FileDock.exe と同じフォルダに置く（DESIGN 4.13）。
# 共有する DLL（FileDock.Core・SQLite）は同じ版なので、同じ出力先に重ねてよい
dotnet publish (Join-Path $root 'src\FileDock.Cli\FileDock.Cli.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'filedock-tag の dotnet publish に失敗しました。' }

# 3D ビューアー（FileDock3D.exe、DESIGN 4.14.1）も同じフォルダへ
dotnet publish (Join-Path $root 'src\FileDock.ModelViewer\FileDock.ModelViewer.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'FileDock3D の dotnet publish に失敗しました。' }

# STEP・IGES の変換プログラム（native/step2mesh。ビルドは native/step2mesh/build.ps1）。無ければ STEP の表示だけが使えない
$stepOut = Join-Path $root 'native\step2mesh\out'
if (Test-Path (Join-Path $stepOut 'fd-step2mesh.exe')) {
    Copy-Item $stepOut (Join-Path $publishDir 'step2mesh') -Recurse
} else {
    Write-Warning 'native\step2mesh\out が無いので、STEP・IGES の変換プログラムを入れません（pwsh native/step2mesh/build.ps1 でビルドできます）。'
}

# 版の情報（version.txt・source.json。DESIGN 8.1）。ローカルのビルドは開発版として書く
. (Join-Path $PSScriptRoot 'buildinfo.ps1')
$version = Write-BuildInfo -Root $root -OutDir $publishDir

# 配置先を publish の内容に揃える（/XJ: ジャンクションを辿らない）。
# 使用中のファイルがあると robocopy の既定（100 万回・30 秒間隔）では事実上止まるので、短く再試行して失敗させる
robocopy $publishDir $installDir /MIR /XJ /R:3 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "配置に失敗しました（robocopy 終了コード $LASTEXITCODE）。FileDock か filedock-tag が使用中なら閉じてから再実行してください。" }

function New-AppShortcut([string]$path) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $installDir
    $link.IconLocation = "$exe,0"
    $link.Description = 'タブとドッキングとタグのファイラー'
    $link.Save()
}

$startMenuLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'FileDock.lnk'
New-AppShortcut $startMenuLink
Write-Host "スタートメニュー: $startMenuLink"

if ($Desktop) {
    $desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'FileDock.lnk'
    New-AppShortcut $desktopLink
    Write-Host "デスクトップ: $desktopLink"
}

Write-Host "インストール先: $installDir（版 $version）"
Write-Host "タグ CLI: $(Join-Path $installDir 'filedock-tag.exe')"
