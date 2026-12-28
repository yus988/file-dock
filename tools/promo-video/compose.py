"""撮ったコマに、拡大・カーソル・字幕を重ねて 1 本の動画にする。
使い方: python compose.py <promo のフォルダ> [--only a,b] [--fps 60] [--still 秒,秒…] [--out 名前]
"""
import sys, json, math, subprocess, os
from concurrent.futures import ProcessPoolExecutor
import numpy as np
from PIL import Image, ImageDraw, ImageFont, ImageFilter
P = sys.argv[1]; A = sys.argv[2:]
opt = lambda k, d=None: A[A.index(k) + 1] if k in A else d
FF = os.environ['FILEDOCK_FFMPEG']; REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..'))
W, H = 1920, 1080
SX, SY, SW, SH = 24, 150, 1872, 906          # ウィンドウを出す場所
FONT = 'C:/Windows/Fonts/NotoSansJP-Black.otf'; FONTB = 'C:/Windows/Fonts/NotoSansJP-Bold.otf'
TEAL, DARK, ORG = (31, 181, 168), (24, 29, 38), (255, 138, 60)
ease = lambda t: t*t*t*(t*(t*6 - 15) + 10)
clamp = lambda t: max(0.0, min(1.0, t))

# 場面ごとの、カメラ（見る中心と拡大。時刻は目印 + 秒）と字幕。中心はウィンドウの中の DIP、拡大 1 = 全体
FULL = (620, 300, 1.0); PREV = (770, 332, 1.30); LEFT = (300, 215, 1.42)
SCENES = {
 'a': dict(cam=[('hook', 0, PREV), ('reveal', -0.1, PREV), ('reveal', 1.0, FULL), ('stl', 0.2, FULL), ('stl', 1.0, (770, 318, 1.22))],
           cap=[('hook', 0.0, '3D モデルを、ぐりぐり回せる', None), ('stl', -0.1, 'STL・STEP・3MF・OBJ に対応', None)]),
 'b': dict(cam=[('photo', -0.6, (770, 318, 1.22)), ('photo', 0.0, FULL), ('excel', 0.2, FULL), ('excel', 0.8, (760, 330, 1.18)), ('pdf', -0.6, (760, 330, 1.18)), ('pdf', -0.1, FULL), ('dxf', 0.2, FULL), ('dxf', 1.2, (800, 325, 1.32))],
           cap=[('photo', -0.5, '開かずに、クリックだけで見える', '画像'), ('excel', -0.05, '開かずに、クリックだけで見える', 'Excel'), ('pdf', -0.05, '開かずに、クリックだけで見える', 'PDF'), ('dxf', -0.05, '開かずに、クリックだけで見える', '図面 DXF')]),
 'c': dict(cam=[('ppt', -0.55, (800, 325, 1.32)), ('ppt', 0.0, FULL), ('ppt', 0.4, FULL), ('ppt', 1.3, (815, 318, 1.44))],
           cap=[('ppt', -0.5, 'PowerPoint は、その場でめくれる', None)]),
 'd': dict(cam=[('video', -0.6, (815, 318, 1.44)), ('video', 0.0, FULL), ('video', 1.2, FULL), ('video', 2.4, (790, 372, 1.24)), ('audio', -0.7, (790, 372, 1.24)), ('audio', -0.1, FULL), ('audio', 0.4, FULL), ('audio', 1.2, (790, 372, 1.24))],
           cap=[('video', -0.5, '動画も、その場で再生', None), ('audio', -0.1, '音声は、波形つきで再生', None)]),
 'e': dict(cam=[('space', -1.0, (790, 372, 1.24)), ('space', -0.4, FULL)],
           cap=[('space', -0.9, 'スペースキーで、大きく表示', None)]),
 'f': dict(cam=[('tabs', 0, FULL)], cap=[('tabs', 0.0, 'タブをドラッグして、画面を分割', None)]),
}
ORDER = ['a', 'b', 'c', 'd', 'e', 'f']; END = 3.6

def font(size, black=True): return ImageFont.truetype(FONT if black else FONTB, size)

def background():
    y = np.linspace(0, 1, H)[:, None]; x = np.linspace(0, 1, W)[None, :]
    t = (0.35*x + 0.65*y)[..., None]
    a, b = np.array([22, 60, 74.]), np.array([12, 24, 36.])
    return Image.fromarray((a*(1 - t) + b*t).astype('uint8'))
def stage_mask(r=14, s=4):
    m = Image.new('L', (SW*s, SH*s), 0); ImageDraw.Draw(m).rounded_rectangle((0, 0, SW*s - 1, SH*s - 1), r*s, fill=255); return m.resize((SW, SH), Image.LANCZOS)
def cursor_sprite(h=58, s=6):
    pts = [(0, 0), (0, 17), (3.9, 13.4), (6.6, 19.4), (9.2, 18.2), (6.6, 12.4), (12, 12)]
    k = h*s/19.4; pad = 10*s; im = Image.new('RGBA', (int(12*k) + pad*2, int(19.4*k) + pad*2), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    q = [(x*k + pad, y*k + pad) for x, y in pts]
    sh = Image.new('RGBA', im.size, (0, 0, 0, 0)); ImageDraw.Draw(sh).polygon([(x + 2*s, y + 3*s) for x, y in q], fill=(0, 0, 0, 150)); sh = sh.filter(ImageFilter.GaussianBlur(3*s)); im = Image.alpha_composite(sh, im); d = ImageDraw.Draw(im)
    d.polygon(q, fill=(255, 255, 255, 255)); d.line(q + [q[0], q[1]], fill=(20, 24, 30, 255), width=int(3.2*s), joint='curve')
    return im.resize((im.width//s, im.height//s), Image.LANCZOS), pad/s
def caption(text, chip):
    f = font(66); im = Image.new('RGBA', (W, SY), (0, 0, 0, 0)); d = ImageDraw.Draw(im); x = 40
    d.rounded_rectangle((x, 42, x + 14, 112), 7, fill=(*ORG, 255)); x += 38
    d.text((x, 75), text, font=f, fill=(255, 255, 255, 255), anchor='lm')
    if chip:
        g = font(50); w = d.textlength(chip, font=g); x2 = W - 40; d.rounded_rectangle((x2 - w - 64, 36, x2, 118), 41, fill=(*TEAL, 255)); d.text((x2 - 32, 76), chip, font=g, fill=(255, 255, 255, 255), anchor='rm')
    return im
def endcard():
    y = np.linspace(0, 1, H)[:, None]; x = np.linspace(0, 1, W)[None, :]; t = (0.5*x + 0.5*y)[..., None]
    im = Image.fromarray((np.array([35, 190, 176.])*(1 - t) + np.array([14, 128, 132.])*t).astype('uint8')).convert('RGBA')
    ov = Image.new('RGBA', (W*2, H*2), (0, 0, 0, 0)); d = ImageDraw.Draw(ov)
    d.ellipse((2180, 60, 4300, 2180), fill=(255, 255, 255, 26)); d.ellipse((2480, 340, 4020, 1880), fill=(255, 255, 255, 30)); im = Image.alpha_composite(im, ov.resize((W, H), Image.LANCZOS))
    r = Image.open(f'{P}/render/cut/front-c.png'); r = r.resize((int(r.width*900/r.height), 900), Image.LANCZOS)
    ico = Image.open(f'{REPO}/src/FileDock.App/Assets/FileDock.ico'); ico.size = max(ico.info['sizes']); ico = ico.convert('RGBA').resize((190, 190), Image.LANCZOS)
    return im, r, ico

SQUEEZE = {'d': 0.25}                          # 何も動かない間を、この秒数までに詰める（読み込みを待った所）
def load(name):
    j = json.load(open(f'{P}/out/{name}.json')); limit = SQUEEZE.get(name)
    if limit:
        keep, run, new = [], 0, {}
        for i, f in enumerate(j['frames']):
            run = run + 1 if keep and f == j['frames'][i - 1] else 0
            new[i] = len(keep)
            if run <= limit*j['fps']: keep.append(f)
        for m in j['marks']: m['frame'] = new[min(m['frame'], len(j['frames']) - 1)]
        j['frames'] = keep
    return j
def mark(j, name): return next(m['frame'] for m in j['marks'] if m['name'] == name)/j['fps']
def camera(j, scene, t):
    k = [(mark(j, m) + d, c) for m, d, c in SCENES[scene]['cam']]
    if t <= k[0][0]: return k[0][1]
    for (t0, c0), (t1, c1) in zip(k, k[1:]):
        if t < t1:
            e = ease(clamp((t - t0)/(t1 - t0))); z = math.exp(math.log(c0[2])*(1 - e) + math.log(c1[2])*e)
            # 拡大の変わり方に合わせて中心を動かす（画面の上で滑らかに見えるように）
            u = e if abs(c1[2] - c0[2]) < 1e-6 else (1/c0[2] - 1/z)/(1/c0[2] - 1/c1[2])
            return (c0[0] + (c1[0] - c0[0])*u, c0[1] + (c1[1] - c0[1])*u, z)
    return k[-1][1]
def view(c, j):
    """見る範囲（撮った画像の画素）。ウィンドウの外は出さない"""
    ww, wh = j['width']/j['scale'], j['height']/j['scale']; vw = ww/c[2]; vh = vw*SH/SW
    if vh > wh: vh = wh; vw = vh*SW/SH
    x = min(max(c[0] - vw/2, 0), ww - vw); y = min(max(c[1] - vh/2, 0), wh - vh); return x, y, vw, vh

def render_scene(a):
    name, out, fps, stills = a
    j = load(name); s = j['scale']; w, h = j['width'], j['height']; step = j['fps']/fps; n = int(len(j['frames'])/step)
    dec = subprocess.Popen([FF, '-loglevel', 'error', '-i', f'{P}/out/{name}.mkv', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-'], stdout=subprocess.PIPE, bufsize=w*h*3)
    enc = None
    if out: enc = subprocess.Popen([FF, '-y', '-loglevel', 'error', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(fps), '-i', '-', '-c:v', 'libx264', '-preset', 'fast', '-qp', '8', '-pix_fmt', 'yuv444p', out], stdin=subprocess.PIPE)
    bg = background(); mask = stage_mask(); cur, pad = cursor_sprite()
    sh = Image.new('L', (W, H), 0); sh.paste(120, (SX, SY + 10, SX + SW, SY + SH + 8)); bg.paste((0, 0, 0), (0, 0), sh.filter(ImageFilter.GaussianBlur(18)))
    caps = [(mark(j, m) + d, caption(tx, ch), tx) for m, d, tx, ch in SCENES[name]['cap']]
    presses = [i for i in range(1, len(j['frames'])) if j['frames'][i][3] and not j['frames'][i - 1][3]]
    have, img, last = -1, None, None
    for i in range(n):
        fi = min(len(j['frames']) - 1, int(i*step)); u, cx, cy, down = j['frames'][fi]; t = fi/j['fps']
        want = not stills or any(abs(i/fps - q) < 0.5/fps for q in stills)
        while have < u:
            b = dec.stdout.read(w*h*3); have += 1
            if have == u: img = Image.frombuffer('RGB', (w, h), b)
        if not want: continue
        c = camera(j, name, t); x, y, vw, vh = view(c, j); key = (u, c)
        if last is None or last[0] != key: last = (key, img.resize((SW, SH), Image.LANCZOS, box=(x*s, y*s, min(w, (x + vw)*s), min(h, (y + vh)*s)), reducing_gap=None))
        f = bg.copy(); st = last[1].copy(); d = ImageDraw.Draw(st, 'RGBA')
        px, py = (cx - x)*SW/vw, (cy - y)*SH/vh
        for p in presses:                                     # 押した所に広がる輪
            a_ = (fi - p)/j['fps']
            if 0 <= a_ < 0.45:
                q = j['frames'][p]; e = 1 - (1 - a_/0.45)**3; r = 16 + 46*e; X, Y = (q[1] - x)*SW/vw, (q[2] - y)*SH/vh
                d.ellipse((X - r, Y - r, X + r, Y + r), outline=(*ORG, int(255*(1 - a_/0.45))), width=7)
        if down: d.ellipse((px - 24, py - 24, px + 24, py + 24), fill=(*ORG, 120))
        k = 0.90 if down else 1.0; cs = cur if k == 1 else cur.resize((int(cur.width*k), int(cur.height*k)), Image.LANCZOS)
        st.paste(cs, (int(px - pad*k), int(py - pad*k)), cs); f.paste(st, (SX, SY), mask)
        for m, (t0, im, tx) in enumerate(caps):               # 字幕（同じ文が続く間は動かさず、右の札だけ替える）
            t1 = caps[m + 1][0] if m + 1 < len(caps) else 1e9
            if not (t0 <= t < t1): continue
            same = m > 0 and caps[m - 1][2] == tx; first = name == 'a' and m == 0
            e = 1 if first else 1 - (1 - clamp((t - t0)/0.28))**3
            if same:
                f.paste(im.crop((0, 0, 1300, SY)), (0, 0), im.crop((0, 0, 1300, SY))); r = im.crop((1300, 0, W, SY)); r.putalpha(r.getchannel('A').point(lambda v: int(v*e))); f.paste(r, (1300, int(16*(1 - e))), r)
            else:
                q = im.copy(); q.putalpha(q.getchannel('A').point(lambda v: int(v*e))); f.paste(q, (int(-36*(1 - e)), 0), q)
        if stills: f.save(f'{P}/shots/{name}-{i/fps:05.2f}.png')
        if enc: enc.stdin.write(f.tobytes())
    dec.stdout.close(); dec.kill()
    if enc: enc.stdin.close(); enc.wait()
    return name, n/fps

def render_end(a):
    out, fps = a; im, robot, ico = endcard(); n = int(END*fps)
    enc = subprocess.Popen([FF, '-y', '-loglevel', 'error', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(fps), '-i', '-', '-c:v', 'libx264', '-preset', 'fast', '-qp', '8', '-pix_fmt', 'yuv444p', out], stdin=subprocess.PIPE)
    txt = Image.new('RGBA', (W, H), (0, 0, 0, 0)); d = ImageDraw.Draw(txt)
    txt.paste(ico, (110, 190), ico); d.text((336, 285), 'FileDock', font=font(150), fill='white', anchor='lm')
    d.text((116, 470), '開かずに、中身が見える', font=font(62), fill='white', anchor='lm'); d.text((116, 560), 'Windows 用ファイラー', font=font(62), fill='white', anchor='lm')
    d.rounded_rectangle((112, 650, 112 + 250, 740), 45, fill=(255, 201, 60, 255)); d.text((237, 694), '無料', font=font(52), fill=(*DARK, 255), anchor='mm')
    d.text((116, 850), 'github.com/yus988/file-dock', font=font(50, False), fill='white', anchor='lm')
    for i in range(n):
        t = i/fps; e = 1 - (1 - clamp(t/0.5))**3; b = 1 - (1 - clamp((t - 0.1)/0.6))**3; f = im.copy()
        y = int(110 + 160*(1 - b) + 7*math.sin(t*3.2)*b); f.paste(robot, (1150, y), robot)
        q = txt.copy(); q.putalpha(q.getchannel('A').point(lambda v: int(v*e))); f.alpha_composite(q, (0, 0)) if e >= 1 else f.paste(q, (int(-50*(1 - e)), 0), q)
        enc.stdin.write(f.convert('RGB').tobytes())
    enc.stdin.close(); enc.wait(); return 'end', END

if __name__ == '__main__':
    fps = int(opt('--fps', 60)); names = opt('--only', ','.join(ORDER)).split(','); stills = [float(x) for x in opt('--still', '').split(',') if x]
    os.makedirs(f'{P}/comp', exist_ok=True)
    if stills:
        for n in names: print(render_scene((n, None, fps, stills)))
        sys.exit()
    with ProcessPoolExecutor(4) as ex:
        jobs = [ex.submit(render_scene, (n, f'{P}/comp/{n}.mkv', fps, None)) for n in names] + ([ex.submit(render_end, (f'{P}/comp/end.mkv', fps))] if '--only' not in A else [])
        for q in jobs: print(q.result())
    if '--only' in A: sys.exit()
    lst = f'{P}/comp/list.txt'; open(lst, 'w').write(''.join(f"file '{n}.mkv'\n" for n in names + ['end']))
    out = f"{P}/{opt('--out', 'FileDock紹介')}.mp4"
    subprocess.run([FF, '-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', lst, '-f', 'lavfi', '-i', 'anullsrc=r=48000:cl=stereo', '-shortest', '-c:v', 'libx264', '-preset', 'slow', '-crf', '17', '-pix_fmt', 'yuv420p', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709', '-vf', 'scale=out_color_matrix=bt709:out_range=tv', '-c:a', 'aac', '-b:a', '96k', '-movflags', '+faststart', out], check=True)
    print(out, os.path.getsize(out)/1e6, 'MB')
