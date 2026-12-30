# 紹介動画の作り方

MiruDock の画面を、台本どおりに操作しながら 1 コマずつ描いて動画にする。ウィンドウは画面の外に出し、マウス・キーボード・音は使わない。

1. **見本**: `robot.ts`（SolidCraft のスクリプト）で立体を作り、STEP・GLB・DXF（三面図）に書き出して `<作業フォルダ>/src/` の `robot2.step`・`robot2.glb`・`robot.dxf` に置く。Blender で `scene.py` を `photo`・`print`・`cut` の順に動かし（`blender -b --factory-startup -P scene.py -- <glb> <出力> <種類>`。出力は `render/photo.jpg`・`render/print/`・`render/cut/`）、`python make_samples.py <作業フォルダ> "C:/Sample/卓上ロボット"` で、スライド・表・PDF・動画・音・図面をまとめて作る。全部自作で、ほかの人の素材は使わない。
2. **撮影**: `bash shoot.sh <作業フォルダ> files`（`files`・`slides`・`media`・`model`・`space`・`split`）。台本は `scenes/*.txt`、命令は `src/MiruDock.App/Capture/MovieCapture.cs`。描く速さは仕上がりに影響しない。大きさ 1040x503・倍率 1.8 は、動画の中のウィンドウの大きさ（1872x906）と同じ画素。場面のつなぎ目は、`rec` の前に同じ命令を書いて、前の場面の終わりの状態に合わせる。STEP を写すには、変換プログラムを exe の隣の `step2mesh/` に置く。
3. **仕上げ**: `python compose.py <作業フォルダ>`。カーソル・字幕（日本語の下に小さく英語）・最後のカードを重ね、最初に 2 秒ほどのタイトルを付けて、1920x1080・60 fps の MP4 を書く。字幕は `SCENES` で決める。ウィンドウは等倍で常に全体を見せ、拡大はしない（2026-12-30 ユーザー指示「ズームしなくていい」「テンポよく」。間は台本の秒数で詰める）。撮り直していない場面は `--reuse` で前の合成を使う。ここでは音を入れない（無音のトラックだけを付ける）。`--still 1.5,3.0 --only model` で、その時刻の絵だけを `shots/` に書く。
4. **音**（音ありの版）: `python sound.py <作業フォルダ>`。3 の動画の映像をそのまま写し、BGM・操作の音（クリック、ホイール、キー）・再生している動画と音声の音を付けて `MiruDock紹介-音あり.mp4` を書く。操作の時刻は撮影の記録から取る。音は全部合成で、素材集は使わない。BGM の速さは動画の長さに合わせて決まる（最後のカードが 12 小節目の頭）。場面の長さを大きく変えたら、`QUIET`（動画と音声を再生する小節）も合わせる。クリックの音は役割で分ける（`ROLE`。ファイルを選ぶ・タブをつかむ = 本物のマウスに近い音、プレビューの中の操作 = 軽い音）。聴き比べは `--compare`。

環境変数 `MIRUDOCK_FFMPEG` に ffmpeg.exe のパスを入れる（FFmpeg 4 以上）。Python は numpy・Pillow・openpyxl・SciPy、字幕の字は Noto Sans JP、見本の字は BIZ UDP ゴシック。
撮影用の設定（`settings.json`）では、Word・PowerPoint を MiruDock 自身の描画のまま出す（Office に替わる途中を写さないため）。
