# 紹介動画の作り方

FileDock の画面を、台本どおりに操作しながら 1 コマずつ描いて動画にする。ウィンドウは画面の外に出し、マウス・キーボード・音は使わない。

1. **見本**: `robot.ts`（SolidCraft のスクリプト）で立体を作り、STEP・GLB・DXF（三面図）に書き出して `<作業フォルダ>/src/` の `robot2.step`・`robot2.glb`・`robot.dxf` に置く。Blender で `scene.py` を `photo`・`print`・`cut` の順に動かし（`blender -b --factory-startup -P scene.py -- <glb> <出力> <種類>`。出力は `render/photo.jpg`・`render/print/`・`render/cut/`）、`python make_samples.py <作業フォルダ> "C:/Sample/卓上ロボット"` で、スライド・表・PDF・動画・音・図面をまとめて作る。全部自作で、ほかの人の素材は使わない。
2. **撮影**: `bash shoot.sh <作業フォルダ> a`（`a`〜`f`）。台本は `scenes/*.txt`、命令は `src/FileDock.App/Capture/MovieCapture.cs`。描く速さは仕上がりに影響しない（1 コマ 0.2〜0.3 秒）。STEP を写すには、変換プログラムを exe の隣の `step2mesh/` に置く。
3. **仕上げ**: `python compose.py <作業フォルダ>`。拡大・カーソル・字幕・最後のカードを重ね、1920x1080・60 fps の MP4 を書く。カメラと字幕は `SCENES` で決める。`--still 1.5,3.0 --only a` で、その時刻の絵だけを `shots/` に書く。

環境変数 `FILEDOCK_FFMPEG` に ffmpeg.exe のパスを入れる（FFmpeg 4 以上）。Python は numpy・Pillow・openpyxl、字幕の字は Noto Sans JP、見本の字は BIZ UDP ゴシック。
撮影用の設定（`settings.json`）では、Word・PowerPoint を FileDock 自身の描画のまま出す（Office に替わる途中を写さないため）。
