<#
.SYNOPSIS
  ビルドの出力先に版の情報（version.txt と source.json）を書く関数。install.ps1 と build-setup.ps1 が読み込んで使う（DESIGN 8.1）。

  - version.txt: 表示用の版。タグの版のビルドは "2026.12.13"、ローカルのビルドは "2026.12.13 (abc1234+)"（+ は未 commit の変更あり）。
  - source.json: 比べるための版の数字（version）と開発版かどうか（dev）、commit・ブランチ・未 commit の変更・ビルドした日時。
    FileDock はこれを自分の exe と同じフォルダーから読み、GitHub Releases の最新の版と比べる。
#>

function Write-BuildInfo {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$OutDir,
        # タグの版（例 2026.12.13）。空ならローカルのビルド（開発版）として今日の日付を版の数字にする
        [string]$Version
    )
    $now = Get-Date
    $commit = (git -C $Root rev-parse HEAD).Trim()
    $branch = (git -C $Root rev-parse --abbrev-ref HEAD).Trim()
    $dirty = [bool](git -C $Root status --porcelain)
    $dev = [string]::IsNullOrEmpty($Version)
    if ($dev) {
        $number = '{0:yyyy.MM.dd}' -f $now
        $short = (git -C $Root rev-parse --short HEAD).Trim()
        $display = '{0} ({1}{2})' -f $number, $short, $(if ($dirty) { '+' } else { '' })
    }
    else {
        $number = $Version
        $display = $Version
    }
    [IO.File]::WriteAllText((Join-Path $OutDir 'version.txt'), $display)
    $source = [ordered]@{
        version = $number
        dev     = $dev
        commit  = $commit
        branch  = $branch
        dirty   = $dirty
        built   = $now.ToString('o')
    }
    [IO.File]::WriteAllText((Join-Path $OutDir 'source.json'), ($source | ConvertTo-Json))
    return $display
}
