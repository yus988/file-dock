"""撮ったコマ（ウィンドウ全体。拡大はしない）に、カーソル・字幕を重ねて 1 本の動画にする。
使い方: python compose.py <作業フォルダ> [--only a,b] [--fps 60] [--still 秒,秒…] [--out 名前] [--reuse] [--samples 見本のフォルダ]
"""
import sys, json, math, subprocess, os, wave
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
clamp = lambda t: max(0.0, min(1.0, t))

# 場面ごとの字幕（目印, 目印からの秒, (日本語, 英語), 右の札）。札は、どちらの言葉でも通じる形式の名前にする
MODEL = ('3D モデルを、ぐりぐり回せる', 'Spin 3D models with your mouse')
CLICK = ('開かずに、クリックだけで見える', 'Just click to preview. No need to open the file')
SLIDE = ('PowerPoint は、その場でめくれる', 'Flip through PowerPoint slides in place')
PLAY = ('動画も音声も、その場で再生', 'Play video and audio in place')
SPACE = ('スペースキーで、大きく表示', 'Press Space for a larger view')
SPLIT = ('タブをドラッグして、画面を分割', 'Drag tabs to split the window')
SCENES = {
 'a': [('step', 0, MODEL, 'STEP'), ('stl', 0, MODEL, 'STL')],
 'b': [('start', 0, CLICK, 'JPG'), ('excel', 0, CLICK, 'Excel'), ('pdf', 0, CLICK, 'PDF'), ('dxf', 0, CLICK, 'DXF')],
 'c': [('start', 0, SLIDE, None)],
 'd': [('start', 0, PLAY, 'MP4'), ('audio', 0, PLAY, 'WAV')],
 'e': [('start', 0, SPACE, None)],
 'f': [('tabs', 0, SPLIT, None)],
}
ORDER = ['a', 'b', 'c', 'd', 'e', 'f']; TITLE, SLIDE_IN, END = 2.3, 0.4, 2.6      # 最初のタイトル、そこから窓が出てくる間、最後のカード
SAMPLES = opt('--samples', 'C:/Sample/卓上ロボット')                              # 再生の音は、見本のファイルそのものから取る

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
    f = font(62); im = Image.new('RGBA', (W, SY), (0, 0, 0, 0)); d = ImageDraw.Draw(im); x = 40
    d.rounded_rectangle((x, 26, x + 14, 130), 7, fill=(*ORG, 255)); x += 38
    d.text((x, 53), text[0], font=f, fill=(255, 255, 255, 255), anchor='lm'); d.text((x + 2, 119), text[1], font=font(32, False), fill=(176, 206, 214, 255), anchor='lm')
    if chip:
        g = font(50); w = d.textlength(chip, font=g); x2 = W - 40; d.rounded_rectangle((x2 - w - 64, 36, x2, 118), 41, fill=(*TEAL, 255)); d.text((x2 - 32, 76), chip, font=g, fill=(255, 255, 255, 255), anchor='rm')
    return im
def endcard():
    y = np.linspace(0, 1, H)[:, None]; x = np.linspace(0, 1, W)[None, :]; t = (0.5*x + 0.5*y)[..., None]
    im = Image.fromarray((np.array([35, 190, 176.])*(1 - t) + np.array([14, 128, 132.])*t).astype('uint8')).convert('RGBA')
    ov = Image.new('RGBA', (W*2, H*2), (0, 0, 0, 0)); d = ImageDraw.Draw(ov)
    d.ellipse((2180, 60, 4300, 2180), fill=(255, 255, 255, 26)); d.ellipse((2480, 340, 4020, 1880), fill=(255, 255, 255, 30)); im = Image.alpha_composite(im, ov.resize((W, H), Image.LANCZOS))
    r = Image.open(f'{P}/render/cut/front-c.png'); r = r.resize((int(r.width*900/r.height), 900), Image.LANCZOS)
    return im, r, app_icon(190)

SQUEEZE = {'d': 0.12}                          # 何も動かない間を、この秒数までに詰める（読み込みを待った所）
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

def render_scene(a):
    name, out, fps, stills = a
    j = load(name); w, h = j['width'], j['height']; step = j['fps']/fps; n = int(len(j['frames'])/step); zx, zy = SW*j['scale']/w, SH*j['scale']/h
    dec = subprocess.Popen([FF, '-loglevel', 'error', '-i', f'{P}/out/{name}.mkv', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-'], stdout=subprocess.PIPE, bufsize=w*h*3)
    enc = None
    if out: enc = subprocess.Popen([FF, '-y', '-loglevel', 'error', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(fps), '-i', '-', '-c:v', 'libx264', '-preset', 'fast', '-qp', '8', '-pix_fmt', 'yuv444p', out], stdin=subprocess.PIPE)
    bg = stage_background(); mask = stage_mask(); cur, pad = cursor_sprite()
    caps = [(mark(j, m) + d, caption(tx, ch), tx) for m, d, tx, ch in SCENES[name]]
    presses = [i for i in range(1, len(j['frames'])) if j['frames'][i][3] and not j['frames'][i - 1][3]]
    have, img, last = -1, None, None
    for i in range(n):
        fi = min(len(j['frames']) - 1, int(i*step)); u, cx, cy, down = j['frames'][fi]; t = fi/j['fps']
        want = not stills or any(abs(i/fps - q) < 0.5/fps for q in stills)
        while have < u:
            b = dec.stdout.read(w*h*3); have += 1
            if have == u: img = Image.frombuffer('RGB', (w, h), b)
        if not want: continue
        if last is None or last[0] != u: last = (u, img if (w, h) == (SW, SH) else img.resize((SW, SH), Image.LANCZOS))
        f = bg.copy(); st = last[1].copy(); d = ImageDraw.Draw(st, 'RGBA')
        px, py = cx*zx, cy*zy
        for p in presses:                                     # 押した所に広がる輪
            a_ = (fi - p)/j['fps']
            if 0 <= a_ < 0.45:
                q = j['frames'][p]; e = 1 - (1 - a_/0.45)**3; r = 16 + 46*e; X, Y = q[1]*zx, q[2]*zy
                d.ellipse((X - r, Y - r, X + r, Y + r), outline=(*ORG, int(255*(1 - a_/0.45))), width=7)
        if down: d.ellipse((px - 24, py - 24, px + 24, py + 24), fill=(*ORG, 120))
        k = 0.90 if down else 1.0; cs = cur if k == 1 else cur.resize((int(cur.width*k), int(cur.height*k)), Image.LANCZOS)
        st.paste(cs, (int(px - pad*k), int(py - pad*k)), cs); f.paste(st, (SX, SY), mask)
        for m, (t0, im, tx) in enumerate(caps):               # 字幕（同じ文が続く間は動かさず、右の札だけ替える）
            t1 = caps[m + 1][0] if m + 1 < len(caps) else 1e9
            if not (t0 <= t < t1): continue
            same = m > 0 and caps[m - 1][2] == tx; first = name == 'a' and m == 0
            e = 1 if first else 1 - (1 - clamp((t - t0)/0.2))**3
            if same:
                f.paste(im.crop((0, 0, 1300, SY)), (0, 0), im.crop((0, 0, 1300, SY))); r = im.crop((1300, 0, W, SY)); r.putalpha(r.getchannel('A').point(lambda v: int(v*e))); f.paste(r, (1300, int(16*(1 - e))), r)
            else:
                q = im.copy(); q.putalpha(q.getchannel('A').point(lambda v: int(v*e))); f.paste(q, (int(-36*(1 - e)), 0), q)
        if stills: f.save(f'{P}/shots/{name}-{i/fps:05.2f}.png')
        if enc: enc.stdin.write(f.tobytes())
    dec.stdout.close(); dec.kill()
    if enc: enc.stdin.close(); enc.wait()
    return name, n/fps

ICONS = (('STEP', '1fb5a8'), ('STL', '1fb5a8'), ('DXF', '5b7cfa'), ('PDF', 'd64545'), ('XLSX', '2ea05a'), ('PPTX', 'e86a33'), ('JPG', 'e5a000'), ('MP4', '9b5de5'), ('WAV', '9b5de5'))
def file_icon(name, color, w=176, s=3):
    """一覧のアイコン（PlainIconProvider）と同じ形の、大きい紙の絵"""
    h = int(w*1.22); im = Image.new('RGBA', (w*s, h*s), (0, 0, 0, 0)); d = ImageDraw.Draw(im); c = int(w*0.30*s); W_, H_ = w*s - 1, h*s - 1; m = 14*s
    d.rounded_rectangle((m, 0, W_ - m, H_), 16*s, fill=(242, 244, 246, 255)); d.polygon([(W_ - m - c, 0), (W_ + 1, 0), (W_ + 1, c + 1), (W_ - m, c)], fill=(0, 0, 0, 0)); d.polygon([(W_ - m - c, 0), (W_ - m - c, c), (W_ - m, c)], fill=(195, 202, 210, 255))
    rgb = tuple(int(color[i:i + 2], 16) for i in (0, 2, 4)); d.rounded_rectangle((0, int(h*0.47*s), W_, int(h*0.86*s)), 14*s, fill=(*rgb, 255)); d.text((W_/2, h*0.665*s), name, font=font(54*s), fill='white', anchor='mm')
    return im
def app_icon(size):
    ico = Image.open(f'{REPO}/src/FileDock.App/Assets/FileDock.ico'); ico.size = max(ico.info['sizes']); return ico.convert('RGBA').resize((size, size), Image.LANCZOS)
def stage_shadow(dy=0):
    sh = Image.new('L', (W, H), 0); sh.paste(120, (SX, SY + 10 + dy, SX + SW, SY + SH + 8 + dy)); return sh.filter(ImageFilter.GaussianBlur(18))
def stage_background():
    bg = background(); bg.paste((0, 0, 0), (0, 0), stage_shadow()); return bg

def render_title(a):
    """何のアプリかを先に見せる。止まった絵でも読めるように最初のコマから全部出し、形式の絵だけを順に弾ませて、最後に窓が下から入る"""
    out, fps = a; bg = background(); mask = stage_mask()
    raw = subprocess.run([FF, '-loglevel', 'error', '-i', f'{P}/comp/{ORDER[0]}.mkv', '-frames:v', '1', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-'], stdout=subprocess.PIPE, check=True).stdout
    first = Image.frombytes('RGB', (W, H), raw); stage = first.crop((SX, SY, SX + SW, SY + SH)); head = first.crop((0, 0, W, SY))
    txt = Image.new('RGBA', (W, H), (0, 0, 0, 0)); d = ImageDraw.Draw(txt); ico = app_icon(200); txt.paste(ico, (108, 262), ico)
    d.text((344, 362), 'FileDock', font=font(156), fill='white', anchor='lm'); d.text((116, 566), '開かずに、中身が見える', font=font(70), fill='white', anchor='lm'); d.text((116, 664), 'Windows 用ファイラー', font=font(70), fill='white', anchor='lm')
    d.text((118, 756), 'A file manager for Windows with instant previews', font=font(38, False), fill=(176, 206, 214, 255), anchor='lm')
    icons = [file_icon(*x) for x in ICONS]
    enc = subprocess.Popen([FF, '-y', '-loglevel', 'error', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(fps), '-i', '-', '-c:v', 'libx264', '-preset', 'fast', '-qp', '8', '-pix_fmt', 'yuv444p', out], stdin=subprocess.PIPE)
    for i in range(round((TITLE + SLIDE_IN)*fps)):
        t = i/fps; f = bg.copy(); q = txt.copy()
        for k, ic in enumerate(icons):
            u = clamp((t - 0.25 - 0.13*k)/0.42); z = 1 + 0.20*math.sin(math.pi*u)*(1 - 0.35*u); w, h = int(176*z), int(214*z); x, y = 1252 + 246*(k % 3), 250 + 290*(k//3)
            g = ic.resize((w, h), Image.LANCZOS); q.alpha_composite(g, (x - w//2, y - h//2))
        e = 1 - (1 - clamp((t - TITLE)/SLIDE_IN))**3
        if e: q.putalpha(q.getchannel('A').point(lambda v: int(v*max(0, 1 - 1.8*e))))
        f.paste(q, (0, int(-90*e)), q)
        if e:
            dy = round((H - SY)*(1 - e)); f.paste((0, 0, 0), (0, 0), stage_shadow(dy)); f.paste(stage, (SX, SY + dy), mask); f.paste(Image.blend(f.crop((0, 0, W, SY)), head, e), (0, 0))
        enc.stdin.write(f.tobytes())
    enc.stdin.close(); enc.wait(); return 'title', TITLE + SLIDE_IN

# ---- 音: 押す・離すの「カチッ」と、動画・音声を再生している間の本物の音だけ ----
SR = 48000
def tick(kind, seed):
    rng = np.random.default_rng(seed); n = int(SR*(0.09 if kind == 'key' else 0.045)); t = np.arange(n)/SR; k = 1 + 0.05*rng.standard_normal()
    noise = rng.standard_normal(n); noise -= np.convolve(noise, np.ones(9)/9, 'same')          # 低い成分を抜いた、ごく短い雑音
    if kind == 'key': return 0.10*noise*np.exp(-t*420) + 0.30*np.sin(2*np.pi*190*k*t)*np.exp(-t*70) + 0.10*np.sin(2*np.pi*610*k*t)*np.exp(-t*160)
    f, g = (2350, 1.0) if kind == 'down' else (3050, 0.62)
    return g*(0.16*noise*np.exp(-t*900) + 0.13*np.sin(2*np.pi*f*k*t)*np.exp(-t*330) + 0.05*np.sin(2*np.pi*f*0.43*k*t)*np.exp(-t*240))
def sound_of(path):
    return np.frombuffer(subprocess.run([FF, '-loglevel', 'error', '-i', path, '-vn', '-ac', '1', '-ar', str(SR), '-f', 'f32le', '-'], stdout=subprocess.PIPE, check=True).stdout, '<f4').astype(float)
def build_sound(names, out):
    clips = [load(n) for n in names]; total = TITLE + SLIDE_IN + sum(len(j['frames'])/j['fps'] for j in clips) + END; mix = np.zeros(int(total*SR) + SR); at = TITLE + SLIDE_IN; seed = 0
    def add(t, x): i = int(t*SR); mix[i:i + len(x)] += x[:max(0, len(mix) - i)]
    for name, j in zip(names, clips):
        fr = j['frames']; before = 0
        for i, f in enumerate(fr):
            if f[3] != before: seed += 1; add(at + i/j['fps'], 1.1*tick('down' if f[3] else 'up', seed)); before = f[3]
        for m in j['marks']:
            t = m['frame']/j['fps']
            if m['name'] == 'key': seed += 1; add(at + t, 0.35*tick('key', seed))
            for mark_, file, gain in (('playvideo', '印刷タイムラプス.mp4', 0.60), ('playaudio', '起動音.wav', 0.65)):
                if m['name'] != mark_: continue
                x = gain*sound_of(f'{SAMPLES}/{file}')
                stop = next((k for k in range(m['frame'] + 1, len(fr)) if all(fr[min(k + q, len(fr) - 1)][0] == fr[k][0] for q in range(10))), len(fr))/j['fps'] - t   # 絵が止まる所 = 再生を止めた所
                n = int(stop*SR); fade = int(0.18*SR); x = x[:n + fade].copy()
                if len(x) > n: x[n:] *= np.linspace(1, 0, len(x) - n)**2
                add(at + t, x); print('音', mark_, round(at + t, 2), '〜', round(at + t + stop, 2), '秒')
        at += len(fr)/j['fps']
    mix = mix[:int(total*SR)]; peak = np.abs(mix).max(); assert peak < 0.95, f'音が割れる: {peak}'; print('音の最大', round(20*math.log10(peak), 1), 'dBFS')
    with wave.open(out, 'wb') as w: w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR); w.writeframes(np.repeat((np.clip(mix, -1, 1)*32767).astype('<i2'), 2).tobytes())

def render_end(a):
    out, fps = a; im, robot, ico = endcard(); n = int(END*fps)
    enc = subprocess.Popen([FF, '-y', '-loglevel', 'error', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(fps), '-i', '-', '-c:v', 'libx264', '-preset', 'fast', '-qp', '8', '-pix_fmt', 'yuv444p', out], stdin=subprocess.PIPE)
    txt = Image.new('RGBA', (W, H), (0, 0, 0, 0)); d = ImageDraw.Draw(txt)
    txt.paste(ico, (110, 190), ico); d.text((336, 285), 'FileDock', font=font(150), fill='white', anchor='lm')
    d.text((116, 455), '開かずに、中身が見える', font=font(62), fill='white', anchor='lm'); d.text((116, 543), 'Windows 用ファイラー', font=font(62), fill='white', anchor='lm')
    d.text((118, 622), 'A file manager for Windows with instant previews', font=font(36, False), fill=(222, 247, 244, 255), anchor='lm')
    d.rounded_rectangle((112, 690, 112 + 330, 780), 45, fill=(255, 201, 60, 255)); d.text((277, 734), '無料 / Free', font=font(48), fill=(*DARK, 255), anchor='mm')
    d.text((116, 880), 'github.com/yus988/file-dock', font=font(50, False), fill='white', anchor='lm')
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
        fresh = lambda n: '--reuse' in A and os.path.exists(f'{P}/comp/{n}.mkv') and os.path.getmtime(f'{P}/comp/{n}.mkv') > os.path.getmtime(f'{P}/out/{n}.json')   # --reuse: 撮り直していない場面は、前に合成したものを使う
        jobs = [ex.submit(render_scene, (n, f'{P}/comp/{n}.mkv', fps, None)) for n in names if not fresh(n)] + ([ex.submit(render_end, (f'{P}/comp/end.mkv', fps))] if '--only' not in A else [])
        for q in jobs: print(q.result())
    if '--only' in A: sys.exit()
    print(render_title((f'{P}/comp/title.mkv', fps))); build_sound(names, f'{P}/comp/sound.wav')
    lst = f'{P}/comp/list.txt'; open(lst, 'w').write(''.join(f"file '{n}.mkv'\n" for n in ['title'] + names + ['end']))
    out = f"{P}/{opt('--out', 'FileDock紹介')}.mp4"
    subprocess.run([FF, '-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', lst, '-i', f'{P}/comp/sound.wav', '-shortest', '-c:v', 'libx264', '-preset', 'slow', '-crf', '17', '-pix_fmt', 'yuv420p', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709', '-vf', 'scale=out_color_matrix=bt709:out_range=tv', '-c:a', 'aac', '-b:a', '192k', '-movflags', '+faststart', out], check=True)
    print(out, os.path.getsize(out)/1e6, 'MB')
