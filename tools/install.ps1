<#
.SYNOPSIS
  MiruDock をビルドして %LOCALAPPDATA%\Programs\MiruDock に配置し、スタートメニューにショートカットを作る。
  更新するときも同じコマンドを実行する（インストール版が起動中なら、ウィンドウを閉じて終了を待ってから置き換える）。

.PARAMETER Desktop
  デスクトップにもショートカットを作る。

.EXAMPLE
  pwsh -File tools\install.ps1
#>
param([switch]$Desktop)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\MiruDock'
$exe = Join-Path $installDir 'MiruDock.exe'
$publishDir = Join-Path $root 'artifacts\publish'

# 前回の publish の残り（消したファイル）を配置先へ持ち込まないよう、毎回空にしてから出力する
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

dotnet publish (Join-Path $root 'src\MiruDock.App\MiruDock.App.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish に失敗しました。' }

# エージェント向けのタグ CLI（mirudock-tag.exe）も MiruDock.exe と同じフォルダに置く（DESIGN 4.13）。
# 共有する DLL（MiruDock.Core・SQLite）は同じ版なので、同じ出力先に重ねてよい
dotnet publish (Join-Path $root 'src\MiruDock.Cli\MiruDock.Cli.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'mirudock-tag の dotnet publish に失敗しました。' }

# 3D ビューアー（MiruDock3D.exe、DESIGN 4.14.1）も同じフォルダへ
dotnet publish (Join-Path $root 'src\MiruDock.ModelViewer\MiruDock.ModelViewer.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'MiruDock3D の dotnet publish に失敗しました。' }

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

# インストール版が起動中なら閉じる。閉じている間に開き直されると置き換えられないので、ビルドが全部終わってから、置き換える直前に閉じる（WM_CLOSE で閉じるので、タブとレイアウトは保存される）。
# 32 ビット版の PowerShell からは 64 ビットのプロセスの Path が読めないため、CIM の ExecutablePath で照合する
# 前の名前（FileDock）で入れた物も閉じる（置き換えた後に MiruDock.exe --take-over が引き継ぐ。DESIGN 8.2）
$formerExe = Join-Path $env:LOCALAPPDATA 'Programs\FileDock\FileDock.exe'
$running = Get-CimInstance Win32_Process -Filter "Name='MiruDock.exe' OR Name='FileDock.exe'" |
    Where-Object { $_.ExecutablePath -and ($_.ExecutablePath -ieq $exe -or $_.ExecutablePath -ieq $formerExe) } |
    ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
foreach ($p in $running) {
    [void]$p.CloseMainWindow()
    if (-not $p.WaitForExit(15000)) {
        throw 'MiruDock が終了しませんでした。手動で閉じてから、もう一度実行してください。'
    }
}

# 配置先を publish の内容に揃える（/XJ: ジャンクションを辿らない）。
# 使用中のファイルがあると robocopy の既定（100 万回・30 秒間隔）では事実上止まるので、短く再試行して失敗させる
robocopy $publishDir $installDir /MIR /XJ /R:3 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "配置に失敗しました（robocopy 終了コード $LASTEXITCODE）。MiruDock か mirudock-tag が使用中なら閉じてから再実行してください。" }

function New-AppShortcut([string]$path) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $installDir
    $link.IconLocation = "$exe,0"
    $link.Description = 'タブとドッキングとタグのファイラー'
    $link.Save()
}

$startMenuLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'MiruDock.lnk'
New-AppShortcut $startMenuLink
Write-Host "スタートメニュー: $startMenuLink"

if ($Desktop) {
    $desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'MiruDock.lnk'
    New-AppShortcut $desktopLink
    Write-Host "デスクトップ: $desktopLink"
}

# 前の名前（FileDock）の設定・タグ・ピン留めを引き継ぎ、前のプログラムを消す。無ければ何もしない
$takeOver = Start-Process $exe -ArgumentList '--take-over' -WorkingDirectory $installDir -Wait -PassThru
if ($takeOver.ExitCode -ne 0) { Write-Warning 'FileDock からの引き継ぎが終わっていません。次に MiruDock を起動したときにもう一度行います。' }

Write-Host "インストール先: $installDir（版 $version）"
Write-Host "タグ CLI: $(Join-Path $installDir 'mirudock-tag.exe')"
