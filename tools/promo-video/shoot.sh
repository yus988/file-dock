#!/usr/bin/env bash
# 1 場面を撮る: shoot.sh <作業フォルダ> <場面の名前> [ウィンドウの大きさ]
# 先に `dotnet build src/FileDock.App -c Release` と、環境変数 FILEDOCK_FFMPEG（ffmpeg.exe のパス）。
set -u
here=$(cd "$(dirname "$0")" && pwd -W); repo=$here/../..; work=$1; n=$2; size=${3:-1040x503}
export FILEDOCK_PLAIN_ICONS=1
data=$work/data-$n; rm -rf "$data"; mkdir -p "$data" "$work/out" "$work/shots"; cp "$here/settings.json" "$data/"
"$repo/src/FileDock.App/bin/Release/net9.0-windows10.0.19041.0/FileDock.exe" --capture "$work/shots/$n.png" --data-dir "$data" --capture-size "$size" --theme dark \
  --capture-delay-ms 1500000 --open 'C:\Sample\卓上ロボット' --capture-ui "movie:$here/scenes/$n.txt|$work/out/$n" > "$work/shots/$n.log" 2>&1
grep -E "movie|ffmpeg|失敗|Exception" "$work/shots/$n.log" | head -8
