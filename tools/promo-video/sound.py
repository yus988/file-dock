"""音ありの版を作る: compose.py が書いた無音の動画に、BGM・操作の音・再生している動画と音声の音を付ける（映像はそのまま写す）。
使い方: python sound.py <作業フォルダ> [--in 名前] [--out 名前]（--compare で、クリックの音だけの聴き比べを書く）
音はすべてここで合成する（素材集は使わない）。BGM は 1 小節の長さを動画に合わせ、最後のカードがちょうど 12 小節目の頭に来る。調は、見本の「起動音」と同じハ長調。
"""
import sys, subprocess, wave, re
import numpy as np
from scipy.signal import butter, sosfilt, fftconvolve
import compose as c
P, FF, opt = c.P, c.FF, c.opt
SR = 48000; SAMPLES = 'C:/Sample/卓上ロボット'
hz = lambda m: 440*2**((m - 69)/12); db = lambda x: 10**(x/20)
def filt(x, kind, f, order=2): return sosfilt(butter(order, f, kind, fs=SR, output='sos'), x, axis=0)
def stereo(x, pan=0.0): a = (pan + 1)*np.pi/4; return np.stack([x*np.cos(a), x*np.sin(a)], 1)*np.sqrt(2)
def add(mix, t, x):
    i = max(0, int(round(t*SR))); n = min(len(x), len(mix) - i)
    if n > 0: mix[i:i + n] += x[:n]

# ---- 操作の音 ----
# 本物のマウスは、押すと離すで別の音がし、どちらも「接点がはねる衝撃 2 つ + 外側のプラスチックの響き」。響きは 10 ms ほどで消えるので、音程に聞こえない
MODES = {   # (Hz, 響きの長さ ms, 強さ)
 'mouse': [(330, 5.0, 0.50), (780, 4.2, 0.55), (1650, 3.4, 0.80), (2700, 2.8, 1.00), (3900, 2.2, 0.95), (5600, 1.7, 0.75), (8200, 1.1, 0.50), (11500, 0.7, 0.28)],
 'soft':  [(210, 9.0, 1.00), (430, 7.0, 0.90), (870, 5.0, 0.60), (1500, 3.0, 0.35), (2600, 1.8, 0.18), (4200, 1.1, 0.08)],
 'crisp': [(900, 2.4, 0.30), (2300, 2.2, 0.70), (3700, 1.9, 1.00), (5300, 1.5, 1.00), (7600, 1.1, 0.80), (10500, 0.8, 0.55), (14000, 0.5, 0.30)],
 'key':   [(120, 16., 1.00), (240, 11., 0.85), (520, 7.0, 0.60), (1100, 4.5, 0.42), (2100, 3.0, 0.32), (3600, 2.0, 0.22), (6200, 1.2, 0.12)],
 'wheel': [(620, 2.6, 0.55), (1500, 2.2, 0.90), (2900, 1.6, 0.80), (4800, 1.1, 0.45), (8000, 0.7, 0.20)],
}
# 役割で分ける（2026-12-30 ユーザー指示。soft は使わない）: ファイルを選ぶ・タブをつかむ = mouse、プレビューの中の操作（シート・ページ送り・再生・3D を回す）= crisp
ROLE = {'list': 'mouse', 'view': 'crisp'}
def knock(modes, rng, scale=1.0, gaps=((0, 1.0), (1.7, 0.45))):
    n = int(SR*0.09); out = np.zeros(n); t = np.arange(n)/SR
    for ms, g in gaps:                                         # 衝撃ごとに、響きの位相を変える（同じ波を重ねると音程が出る）
        at = int(SR*(ms*(1 + 0.12*rng.standard_normal()))/1000) if ms else 0; m = n - at; u = t[:m]; hit = np.zeros(m)
        for f, decay, amp in modes:
            noise = rng.standard_normal(m); band = filt(noise, 'bandpass', [f*0.80, min(f*1.25, SR*0.49)], 1); band /= np.sqrt(np.mean(band[:2400]**2)) + 1e-9
            ring = np.sin(2*np.pi*f*scale*(1 + 0.03*rng.standard_normal())*u + rng.uniform(0, 2*np.pi))
            hit += amp*(0.75*band + 0.55*ring)*np.exp(-u/(decay*0.001))
        hit *= np.minimum(1, u/0.00012); out[at:] += g*hit
    return out/np.abs(out).max()
def room(x, rng):
    """机の上と部屋の、ごく短い反射。無いと、作り物の音に聞こえる"""
    y = np.concatenate([stereo(x), np.zeros((int(SR*0.12), 2))]); dry = y.copy()
    for ms, g in ((2.3, 0.22), (5.1, 0.15), (9.7, 0.10), (16.0, 0.06), (27.0, 0.035)):
        for ch in (0, 1): k = int(SR*ms*(1 + 0.10*rng.uniform(-1, 1))/1000); y[k:, ch] += g*filt(dry[:-k, ch], 'lowpass', 5200, 1)
    return y
def click(kind, up, rng):
    if kind == 'soft': return room(knock(MODES['soft'], rng, 1.32 if up else 1.0, ((0, 1.0),)), rng)*(0.42 if up else 1.0)
    return room(knock(MODES[kind], rng, 1.16 if up else 1.0, ((0, 1.0), (1.1, 0.35)) if up else ((0, 0.8), (1.9, 1.0))), rng)*(0.55 if up else 1.0)

# ---- BGM ----
BARS = 12; OFFSET = 0.05
C, F, G, A = ([36, 48], [55, 60, 62, 64, 67]), ([29, 41], [57, 60, 64, 67, 69]), ([31, 43], [55, 59, 62, 64, 69]), ([33, 45], [55, 60, 64, 67, 71])
CHORDS = [C, F, A, G, C, F, C, F, G, A, F, C]
QUIET = (5, 6)                                                 # 動画と音声を再生する小節（0 から）。伴奏だけにする
MELODY = {1: [(0, 72, 1.4), (1.5, 76, 1.4), (3, 79, 1)], 2: [(0, 76, 2), (2, 74, 1), (3, 72, 1)], 3: [(0, 74, 1.4), (1.5, 71, 1.4), (3, 74, 1)], 4: [(0, 76, 1.8), (2, 79, 1.8)],
          7: [(0, 81, 1.4), (1.5, 79, 1.4), (3, 76, 1)], 8: [(0, 74, 1.4), (1.5, 76, 1.4), (3, 79, 1)], 9: [(0, 76, 1.4), (1.5, 79, 1.4), (3, 84, 1)], 10: [(0, 81, 1.4), (1.5, 79, 1.4), (3, 74, 1)]}
def pad(notes, length, rng):
    n = int(SR*(length + 1.6)); t = np.arange(n)/SR; out = np.zeros((n, 2)); swell = 0.75 + 0.25*np.sin(2*np.pi*t/7.3 + rng.uniform(0, 6))
    for m in notes:
        for ch, sign in ((0, -1), (1, 1)):
            for cent in (sign*7, sign*2.5, -sign*4):
                f = hz(m)*2**(cent/1200); ph = 2*np.pi*f*t + rng.uniform(0, 2*np.pi) + 0.10*np.sin(2*np.pi*(0.31 + 0.05*rng.random())*t)
                for h in range(1, 9):
                    if f*h < 6000: out[:, ch] += np.sin(ph*h)/h**1.75*(1 if h < 3 else swell)
    env = np.minimum(1, t/0.55)**1.5*np.clip((length + 1.6 - t)/1.6, 0, 1)**1.6
    return out*env[:, None]/(len(notes)*3)
def pluck(m, vel, length=1.7):
    """木琴とオルゴールの間くらいの、丸い音"""
    n = int(SR*length); t = np.arange(n)/SR; f = hz(m)
    x = np.sin(2*np.pi*f*t + 1.1*vel*np.exp(-t/0.045)*np.sin(2*np.pi*2*f*t))*np.exp(-t/0.42) + 0.22*vel*np.sin(2*np.pi*3.98*f*t)*np.exp(-t/0.07) + 0.10*np.sin(2*np.pi*2*f*t)*np.exp(-t/0.25)
    return vel*x*np.minimum(1, t/0.004)*np.clip((length - t)/0.2, 0, 1)
def bell(m, vel, length=2.6):
    n = int(SR*length); t = np.arange(n)/SR; f = hz(m)
    x = np.sin(2*np.pi*f*t + 0.55*np.exp(-t/0.5)*np.sin(2*np.pi*f*1.002*t)) + 0.28*np.sin(2*np.pi*2*f*1.001*t)*np.exp(-t/0.45) + 0.07*np.sin(2*np.pi*5.4*f*t)*np.exp(-t/0.06)
    return vel*x*np.exp(-t/0.85)*np.minimum(1, t/0.007)*np.clip((length - t)/0.3, 0, 1)
def bass(m, length):
    n = int(SR*(length + 0.25)); t = np.arange(n)/SR; f = hz(m)
    return (np.sin(2*np.pi*f*t) + 0.32*np.sin(4*np.pi*f*t) + 0.10*np.sin(6*np.pi*f*t))*np.minimum(1, t/0.03)*np.exp(-t/2.4)*np.clip((length + 0.25 - t)/0.25, 0, 1)
def kick():
    t = np.arange(int(SR*0.32))/SR; return np.sin(2*np.pi*(46*t + 1.05*(1 - np.exp(-t/0.028))))*np.exp(-t/0.10)*np.minimum(1, t/0.003)
def reverb(x, rng, seconds=2.6):
    n = int(SR*seconds); t = np.arange(n)/SR; out = np.zeros_like(x)
    for ch in (0, 1):
        ir = sum(filt(rng.standard_normal(n), 'bandpass', b, 2)*np.exp(-t*6.9/d) for b, d in (([180, 900], 2.6), ([900, 3000], 2.0), ([3000, 8000], 1.1)))
        ir *= np.minimum(1, np.maximum(0, t - 0.012)/0.02); ir /= np.sqrt(np.sum(ir**2)); out[:, ch] = fftconvolve(0.75*x[:, ch] + 0.25*x[:, 1 - ch], ir)[:len(x)]
    return out
def music(total, end_at):
    rng = np.random.default_rng(2026); n = int(SR*(total + 1)); bar = (end_at - OFFSET)/(BARS - 1); beat = bar/4; pads, keys, low = np.zeros((n, 2)), np.zeros((n, 2)), np.zeros((n, 2))
    print(f'BGM {240/bar:.1f} BPM、1 小節 {bar:.3f} 秒')
    for b, (roots, notes) in enumerate(CHORDS):
        at = OFFSET + b*bar; last = b == BARS - 1; quiet = b in QUIET
        add(pads, at - (0.25 if b else 0), pad(notes, bar*(1.2 if last else 1.0) + 0.1, rng))
        for m, g in ((roots[1], 1.0), (roots[0], 0.35)): add(low, at, stereo(g*bass(m, bar*(1.0 if last or b == 0 else 0.62))))
        if not (last or quiet or b == 0): add(low, at + 2.5*beat, stereo(0.7*bass(roots[1], 1.3*beat)))
        if b == 0:                                            # タイトル: 形式の絵が弾むのに合わせて、上がっていく 9 つの音（render_title と同じ間隔）
            for k, m in enumerate((67, 72, 74, 76, 79, 84, 86, 88, 91)): add(keys, 0.30 + 0.13*k, stereo(pluck(m, 0.62 - 0.025*k), -0.45 + 0.11*k))
        elif last:
            for k, m in enumerate((60, 64, 67, 72, 76, 79)): add(keys, at + 0.055*k, stereo(pluck(m, 0.72, 2.4), -0.4 + 0.16*k))
            add(keys, at + 0.33, stereo(bell(84, 0.36), 0.15)); add(keys, at + 2*beat, stereo(bell(79, 0.18), -0.2))
        else:
            tones = [m + 12 for m in notes]; order = (0, 2, 1, 3, 2, 4, 3, 1)
            for k, q in enumerate(order):
                if quiet and k % 4: continue
                vel = (0.62 if k % 4 == 0 else 0.44)*(1 + 0.10*rng.standard_normal())*(0.75 if quiet else 1); add(keys, at + k*beat/2 + 0.004*rng.standard_normal(), stereo(pluck(tones[q], vel), 0.5*np.sin(1.7*k + b)))
            for q, m, ln in MELODY.get(b, []): add(keys, at + q*beat, stereo(bell(m, 0.40), 0.12))
        if not (last or quiet or b == 0):
            for q in (0, 2): add(low, at + q*beat, stereo(1.5*kick()))
            for k in range(8):                                 # 立ち上がりの無い、息のような拍。クリックの音とぶつけない
                m = int(SR*0.12); u = np.arange(m)/m; add(keys, at + k*beat/2 - 0.03, stereo((0.05 if k % 2 else 0.028)*filt(rng.standard_normal(m), 'highpass', 6500)*np.sin(np.pi*u)**2, 0.3*(-1)**k))
    d = int(SR*beat*0.75); echo = np.zeros_like(keys); src = keys
    for k in range(1, 5): q = np.zeros_like(keys); q[d*k:] = src[:-d*k]; echo += 0.33**k*(q if k % 2 else q[:, ::-1])
    wet = keys + 0.85*filt(echo, 'lowpass', 3800); pads = filt(filt(pads, 'lowpass', 2600), 'highpass', 130)
    low = filt(low, 'highpass', 45)
    level = lambda x, target: x*db(target - loudness(x)[0])                       # 旋律と粒の音を前に、伴奏と低音は支えるだけにする（小さなスピーカーでも旋律が残る）
    wet, pads, low = level(wet, -20), level(pads, -25), level(low, -27); mix = wet + pads + low; mix = mix + 0.42*reverb(filt(0.6*pads + wet, 'highpass', 220), rng)
    t = np.arange(n)/SR; return (mix*np.clip((total - 0.05 - t)/0.8, 0, 1)[:, None]**1.3)[:int(SR*total)]

# ---- 組み立て ----
def sound_of(path):
    return np.frombuffer(subprocess.run([FF, '-loglevel', 'error', '-i', path, '-vn', '-ac', '1', '-ar', str(SR), '-f', 'f32le', '-'], stdout=subprocess.PIPE, check=True).stdout, '<f4').astype(float)
def timeline():
    """操作と再生の時刻（秒）。(種類, 時刻, 画面の左右 -1〜1 か、長さ, クリックの役割)"""
    ev, at = [], c.TITLE + c.SLIDE_IN
    for name in c.ORDER:
        j = c.load(name); fr, fps = j['frames'], j['fps']; press = [i for i in range(1, len(fr)) if fr[i][3] and not fr[i - 1][3]]
        for i in range(1, len(fr)):
            if fr[i][3] == fr[i - 1][3]: continue
            x = 2*fr[i][1]*j['scale']/j['width'] - 1
            if fr[i][3]: role = 'list' if name == 'split' or x < -0.6 else 'view'      # 左の一覧か、プレビューか（split は、タブと一覧しか触らない）。離す音は、押した時と同じ役割
            ev.append(('down' if fr[i][3] else 'up', at + i/fps, x, role))
        change = [i for i in range(1, len(fr)) if fr[i][0] != fr[i - 1][0]]; still = lambda k: next((i for i in range(k + 2, len(fr)) if all(fr[min(i + q, len(fr) - 1)][0] == fr[i][0] for q in range(8))), len(fr))
        if name == 'files':                                    # ホイール: PDF のページ送りと、図面の拡大。動いている間に、同じ量ごとに 1 目盛り
            for m, count in (('pdf', 11), ('dxf', 8)):
                k = c.mark(j, m)*fps; first = next(i for i in change if i > k + 14); end = still(first)
                for q in range(count): u = (q + 0.5)/count; s = 0.5 - np.sin(np.arcsin(1 - 2*u)/3); ev.append(('wheel', at + (first + s*(end - first))/fps, 0.35))
        if name == 'media':
            for k, file in ((press[1], '印刷タイムラプス.mp4'), (press[3], '起動音.wav')): ev.append((file, at + (k + 5)/fps, (still(k + 6) - k - 5)/fps))
        if name == 'space': ev += [('key', at + change[0]/fps - 0.03, 0), ('keyup', at + change[0]/fps + 0.06, 0), ('key', at + change[-1]/fps - 0.03, 0), ('keyup', at + change[-1]/fps + 0.05, 0)]
        at += len(fr)/fps
    return ev, at
def loudness(x):
    r = subprocess.run([FF, '-hide_banner', '-nostats', '-f', 'f32le', '-ar', str(SR), '-ac', '2', '-i', '-', '-af', 'ebur128=peak=true', '-f', 'null', '-'], input=x.astype('<f4').tobytes(), stderr=subprocess.PIPE).stderr.decode('utf-8', 'replace'); r = r[r.rindex('Summary'):]
    return float(re.search(r'I:\s+(-?[\d.]+)', r)[1]), float(re.search(r'Peak:\s+(-?[\d.]+)', r)[1])
def write(path, x):
    with wave.open(path, 'wb') as w: w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR); w.writeframes((np.clip(x, -1, 1)*32767).astype('<i2').tobytes())

if __name__ == '__main__':
    if '--compare' in c.A:                                       # クリックの音の聴き比べ（A = mouse、B = soft、C = crisp）
        rng = np.random.default_rng(12); x = np.zeros((int(SR*7.5), 2)); lst = ''
        for s, kind in enumerate(('mouse', 'soft', 'crisp')):
            for q in (0.5, 1.0, 1.5, 1.68): add(x, 2.5*s + q, db(-9)*click(kind, False, rng)); add(x, 2.5*s + q + 0.067, db(-9)*click(kind, True, rng))
            im = c.background(); d = c.ImageDraw.Draw(im); d.text((960, 470), 'ABC'[s], font=c.font(420), fill='white', anchor='mm'); d.text((960, 800), ('本物のマウスに近い', '丸くて柔らかい', '軽くて歯切れがよい')[s], font=c.font(70), fill='white', anchor='mm'); im.save(f'{P}/comp/click{s}.png'); lst += f"file 'click{s}.png'\nduration 2.5\n"
        write(f'{P}/comp/click.wav', x); open(f'{P}/comp/click.txt', 'w').write(lst + "file 'click2.png'\n"); out = f'{P}/クリック音の聴き比べ.mp4'
        subprocess.run([FF, '-y', '-loglevel', 'error', '-f', 'concat', '-i', f'{P}/comp/click.txt', '-i', f'{P}/comp/click.wav', '-r', '30', '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-b:a', '192k', '-t', '7.5', '-movflags', '+faststart', out], check=True); print(out); sys.exit()
    ev, end_at = timeline(); total = end_at + c.END; n = int(SR*total); fx, media, duck = np.zeros((n, 2)), np.zeros((n, 2)), np.zeros(n); rng = np.random.default_rng(12); t = np.arange(n)/SR
    for what, at, v, *role in ev:
        if what in ('down', 'up'): add(fx, at, db(-7)*click(ROLE[role[0]], what == 'up', rng)*(1 + np.array([-0.18, 0.18])*v))
        elif what == 'wheel': add(fx, at, db(-23)*(1 + 0.15*rng.standard_normal())*room(knock(MODES['wheel'], rng, 1, ((0, 1.0),)), rng))
        elif what in ('key', 'keyup'): add(fx, at, db(-11 if what == 'key' else -19)*room(knock(MODES['key'], rng, 1.25 if what == 'keyup' else 1.0, ((0, 0.7), (3.5, 1.0))), rng))
        else:
            tail = 0.45; x = sound_of(f'{SAMPLES}/{what}')[:int(SR*(v + tail))].copy(); u = np.arange(len(x))/SR; x *= np.clip((v + tail - u)/tail, 0, 1)**1.6; x *= db(-21 if what.endswith('.mp4') else -20)/np.sqrt(np.mean(x**2) + 1e-12)
            add(media, at, stereo(x, 0.12)); duck = np.maximum(duck, np.clip(np.minimum((t - at + 0.25)/0.25, (at + v + 0.55 - t)/0.55), 0, 1)); print(f'{what} {at:.2f}〜{at + v:.2f} 秒')
    bgm = music(total, end_at); bgm *= db(-20 - loudness(bgm)[0]); under = bgm*(db(-4*duck))[:, None]
    mix = under + fx + media; mix *= db(-16 - loudness(mix)[0]); over = np.abs(mix).max(); mix = np.where(np.abs(mix) > 0.7, np.sign(mix)*(0.7 + 0.14*np.tanh((np.abs(mix) - 0.7)/0.14)), mix)
    for name, x in (('bgm', under), ('fx', fx), ('media', media)): write(f'{P}/comp/sound-{name}.wav', x)
    wav = f'{P}/comp/sound.wav'; write(wav, mix); print('音の大きさ', loudness(mix), '（LUFS・最大 dBFS）、抑える前の最大', round(20*np.log10(over), 1))
    src, out = f"{P}/{opt('--in', 'MiruDock紹介')}.mp4", f"{P}/{opt('--out', 'MiruDock紹介-音あり')}.mp4"
    subprocess.run([FF, '-y', '-loglevel', 'error', '-i', src, '-i', wav, '-map', '0:v', '-map', '1:a', '-c:v', 'copy', '-c:a', 'aac', '-b:a', '192k', '-shortest', '-movflags', '+faststart', out], check=True); print(out)
