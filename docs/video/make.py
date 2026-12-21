"""Builds the English tutorial video.

    python docs/video/make.py <folder> <result.mp4> [seconds,seconds,...]

<folder> holds what demo.py, "EngineTests video" and voice.ps1 made. With a list of seconds only
those pictures are written (<folder>/check.png), to look at the layout without waiting for the video.
"""
import bisect, functools, json, math, os, subprocess, sys, wave
from multiprocessing import Pool
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__)); DIR = os.path.abspath(sys.argv[1])
W, H, FPS = 1920, 1080, 30
VX, VY, VW, VH = 60, 96, 1800, 850          # where windows are shown
BLUE, AMBER, WHITE, DIM = (46, 139, 255), (255, 183, 50), (240, 244, 250), (150, 162, 180)
SCRIPT = json.load(open(os.path.join(HERE, 'script.json'), encoding='utf-8'))
PLACES = json.load(open(os.path.join(DIR, 'places.json'), encoding='utf-8'))
TITLES = dict(install='Install', record='Record', during='While recording', project='Record a project', frame='The editor', zoom='Zoom', cuts='Remove the pauses',
              captions='Captions', look='Look and sound', export='Export', result='The result', help='Library and help')
# Silence after a sentence, in seconds, where the picture needs time.
AFTER = {('intro', 0): .7, ('install', 3): .9, ('record', 1): .7, ('record', 4): .5, ('during', 1): 2, ('during', 3): 1.9, ('frame', 1): 1.3, ('frame', 2): 1.6, ('zoom', 0): .9,
         ('cuts', 0): 1.5, ('export', 1): .3, ('export', 2): 1.6, ('result', 0): 2.6, ('end', 0): 2.2}


# ---------- small tools ----------
@functools.lru_cache(None)
def font(size, weight='sb'):
    return ImageFont.truetype({'sb': 'seguisb.ttf', 'b': 'segoeuib.ttf', 'r': 'segoeui.ttf'}[weight], size)

def ease(x): x = min(1, max(0, x)); return x * x * (3 - 2 * x)
def mix(a, b, f): return a + (b - a) * f
def fade(t, a, b, d=.25): return min(ease((t - a) / d), ease((b - t) / d))
def mid(r): return (r[0] + r[2] / 2, r[1] + r[3] / 2)
def join(*rs): x = min(r[0] for r in rs); y = min(r[1] for r in rs); return (x, y, max(r[0] + r[2] for r in rs) - x, max(r[1] + r[3] for r in rs) - y)

@functools.lru_cache(40)
def picture(name):
    return Image.open(os.path.join(DIR, name + '.png')).convert('RGBA' if name.startswith(('bar/', 'draw/', 'drawbar')) else 'RGB')

@functools.lru_cache(16)
def box_mask(w, h, r):
    m = Image.new('L', (w * 2, h * 2), 0); ImageDraw.Draw(m).rounded_rectangle((0, 0, w * 2 - 1, h * 2 - 1), r * 2, fill=255); return m.resize((w, h), Image.LANCZOS)

@functools.lru_cache(64)
def ring(w, h, r, line, color):
    k = 3; m = Image.new('L', (w * k, h * k), 0); ImageDraw.Draw(m).rounded_rectangle((0, 0, w * k - 1, h * k - 1), r * k, outline=255, width=line * k)
    im = Image.new('RGBA', (w, h), color + (0,)); im.putalpha(m.resize((w, h), Image.LANCZOS)); return im

def paste(base, im, x, y, alpha=1.0):
    if alpha <= .004: return
    a = im.getchannel('A') if im.mode == 'RGBA' else Image.new('L', im.size, 255)
    base.paste(im.convert('RGB'), (int(x), int(y)), a if alpha > .996 else a.point(lambda v: int(v * alpha)))

@functools.lru_cache(1)
def backdrop():
    y, x = np.mgrid[0:H, 0:W].astype(np.float32); d = np.hypot((x - W * .5) / W, (y - H * .2) / H); f = np.clip(1 - d * 1.15, 0, 1)[..., None]
    a = np.array([9, 13, 21]) * (1 - f) + np.array([26, 37, 58]) * f + np.random.default_rng(1).uniform(-.6, .6, (H, W, 1)); return Image.fromarray(a.clip(0, 255).astype(np.uint8))

@functools.lru_cache(8)
def shadow(w, h):
    p = 60; m = Image.new('L', (w + 2 * p, h + 2 * p), 0); ImageDraw.Draw(m).rounded_rectangle((p, p + 14, p + w, p + h + 10), 18, fill=150)
    im = Image.new('RGBA', m.size, (0, 0, 0, 0)); im.putalpha(m.filter(ImageFilter.GaussianBlur(24))); return im

@functools.lru_cache(1)
def arrow():
    k = 4; pts = [(4, 2), (4, 46), (14.5, 36.5), (21.5, 53), (29, 49.8), (22, 33.8), (36, 33)]; im = Image.new('RGBA', (48 * k, 62 * k), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    d.line([(x * k, y * k) for x, y in pts + pts[:2]], fill=(10, 14, 20, 255), width=7 * k, joint='curve'); d.polygon([(x * k, y * k) for x, y in pts], fill=(255, 255, 255, 255)); return im.resize((48, 62), Image.LANCZOS)

@functools.lru_cache(64)
def keycaps(line):
    f = font(34); x = 0; im = Image.new('RGBA', (1400, 90), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    for p in line.split(' '):
        if p in ('+', 'then'): w = d.textlength(p, f); d.text((x + 10, 38), p, WHITE + (255,), f, anchor='lm'); x += w + 20; continue
        w = int(max(64, d.textlength(p, f) + 40)); d.rounded_rectangle((x, 8, x + w, 82), 12, fill=(12, 18, 30, 255)); d.rounded_rectangle((x, 4, x + w, 74), 12, fill=(52, 66, 92, 255), outline=(150, 175, 215, 255), width=2)
        d.text((x + w / 2, 38), p, WHITE + (255,), f, anchor='mm'); x += w
    return im.crop((0, 0, int(x) + 2, 90))

@functools.lru_cache(64)
def subtitle(line):
    f = font(38); w = int(f.getlength(line)); im = Image.new('RGBA', (w + 60, 70), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
    d.rounded_rectangle((0, 0, w + 59, 69), 16, fill=(6, 9, 15, 215)); d.text((30 + w / 2, 33), line, (255, 255, 255, 255), f, anchor='mm'); return im

@functools.lru_cache(4)
def icon(size): return Image.open(os.path.join(HERE, '../../src/FollowRecorder/app.ico')).convert('RGBA').resize((size, size), Image.LANCZOS)

def text(base, xy, line, size, color=WHITE, weight='sb', anchor='m', alpha=1.0):
    if alpha <= .01: return
    f = font(size, weight); w = int(f.getlength(line)) + 8; l = Image.new('RGBA', (w, size * 2), color + (0,)); ImageDraw.Draw(l).text((w / 2 if anchor == 'm' else 4, size), line, color + (255,), f, anchor=anchor + 'm')
    paste(base, l, xy[0] - (w / 2 if anchor == 'm' else 4), xy[1] - size, alpha)

def card(base, im, x, y, r=14, alpha=1.0):
    paste(base, shadow(*im.size), x - 60, y - 60, alpha); c = im.convert('RGBA'); c.putalpha(box_mask(*im.size, r)); paste(base, c, x, y, alpha)

def cursor(base, x, y, since=-1, alpha=1.0):
    if 0 <= since < .55: r = int(14 + 46 * ease(since / .55)); paste(base, ring(r * 2, r * 2, r, 6, AMBER), x - r, y - r, alpha * (1 - since / .55))
    paste(base, arrow(), x - 4, y - 2, alpha)


# ---------- videos inside the video ----------
REEL, WIDE = 'library/Road lesson 9x16.mp4', 'library/Road lesson 16x9.mp4'
CLIPS = [('demo.mp4', 1920, 1080), ('demo.mp4', 832, 468), (REEL, 270, 480), (REEL, 450, 800), (WIDE, 440, 248), (WIDE, 1190, 669)]
def raw_name(path, w, h): return os.path.join(DIR, f"raw-{os.path.basename(path).replace(' ', '-')}-{w}x{h}.rgb")

def prepare():
    for path, w, h in CLIPS:
        subprocess.run(['ffmpeg', '-v', 'error', '-y', '-i', os.path.join(DIR, path), '-vf', f'fps={FPS},scale={w}:{h}:flags=lanczos', '-f', 'rawvideo', '-pix_fmt', 'rgb24', raw_name(path, w, h)], check=True)

@functools.lru_cache(None)
def film(path, w, h): return np.memmap(raw_name(path, w, h), np.uint8, 'r').reshape(-1, h, w, 3)
def clip(path, w, h, t): a = film(path, w, h); return Image.fromarray(np.array(a[min(len(a) - 1, max(0, int(t * FPS)))]))


# ---------- scenes ----------
def at(shot, label, kind=None):
    """The rectangle of a label or button in a captured window."""
    for p in PLACES[shot]:
        if p['text'].strip('‎').startswith(label) and (kind is None or p['kind'] == kind): return (p['x'], p['y'], p['w'], p['h'])
    raise SystemExit(f'no "{label}" {kind} in {shot}')

class Scene:
    """A part of the video. S and E are the start and the end of each sentence, counted from the start of the scene."""
    def __init__(s, name, lines, start):
        s.name, s.start, s.lines, s.S, s.E, s.voice = name, start, lines, [], [], []; t = .9 if name == 'intro' else .45
        for i in range(len(lines)):
            with wave.open(os.path.join(DIR, 'voice', f'{name}-{i}.wav')) as w: a = np.frombuffer(w.readframes(w.getnframes()), np.int16).astype(np.float32) / 32768; rate = w.getframerate()
            n = np.where(abs(a) > .008)[0]; a = a[max(0, n[0] - 320): n[-1] + 1600]; s.S.append(t); s.voice.append((t, a, rate)); t += len(a) / rate; s.E.append(t); t += AFTER.get((name, i), .42)
        s.length = math.ceil((t + .35) * FPS) / FPS; s.shots, s.cams, s.hand, s.marks, s.keys = [], [], [], [], []; s.layers = s.paint = s.size = None; globals()['scene_' + name](s)
    def zoom(s, t, *rects, pad=90): r = join(*rects); s.cams.append((t, (r[0] - pad, r[1] - pad, r[2] + 2 * pad, r[3] + 2 * pad)))
    def full(s, t=0): s.cams.append((t, None))
    def go(s, t, where, click=False, d=.75): s.hand.append((t, *(mid(where) if len(where) == 4 else where), click, d))
    def mark(s, a, b, r, pad=14): s.marks.append((a, b, (r[0] - pad, r[1] - pad, r[2] + 2 * pad, r[3] + 2 * pad)))

def scene_intro(s): s.paint = paint_intro
def scene_install(s): s.paint = paint_install
def scene_result(s): s.paint = paint_result
def scene_end(s): s.paint = paint_end

def scene_record(s):
    S, E, k = s.S, s.E, 'record-a'; reels = at(k, 'Reels', 'Button'); s.full(); s.go(0, (1500, 1200))
    s.zoom(S[1] - .2, reels, at(k, 'Zoom time'), at(k, 'Sound'), pad=60); s.mark(S[1] + .3, E[1] + .3, join(reels, at(k, 'Detailed', 'Button'))); s.go(S[1] + 1.5, reels, True); s.shots = [(0, k), (S[1] + 1.55, 'record-b')]
    strong, long = at(k, 'Zoom strength'), at(k, 'Zoom time'); row = lambda r: (r[0], r[1] - 10, 780, 64); d = (E[2] - S[2]) / 10; s.mark(S[2] + d * 4, S[2] + d * 6.8, row(strong)); s.go(S[2] + d * 5, (924, mid(strong)[1] + 4)); s.mark(S[2] + d * 7, E[2] + .3, (long[0], long[1] - 4, 780, 74)); s.go(S[2] + d * 8, (914, mid(long)[1] + 16))
    level, test = at(k, 'Level'), at(k, 'Test', 'Button'); s.zoom(S[3] - .3, at(k, 'Sound'), at(k, 'PC sound'), test, pad=70); s.go(S[3] + .6, test, True); s.mark(S[3] + 1.6, E[3] + .1, (level[0], test[1], test[0] + test[2] - level[0], test[3]))
    start = at(k, 'Start recording', 'Button'); s.zoom(S[4] - .3, start, (start[0] - 600, start[1] - 200, 1000, 300), pad=20); s.mark(S[4] + .2, E[4], start); s.go(S[4] + 1.6, start, True); s.keys.append((S[4] + 2.1, E[4] + .6, 'Ctrl + Alt + F10'))
    x, y, w, h = test[0] - 280, mid(test)[1] - 8, 260, 16  # the level meter, which is still in the picture
    def moving(t):
        if not S[3] + .9 < t < E[3] + .1: return []
        v = max(int(h), int(w * (.25 + .6 * abs(math.sin(t * 5.1) * math.sin(t * 2.3 + 1))))); im = Image.new('RGBA', (v, int(h)), (47, 181, 107, 255)); im.putalpha(box_mask(v, int(h), int(h) // 2)); return [(im, x, y, v, int(h))]
    s.layers = moving

@functools.lru_cache(1)
def blue_frame():
    """The frame of the program for 9:16, with the dashed safe area."""
    w, h = 603, 1072; im = Image.new('RGBA', (w + 8, h + 8), (0, 0, 0, 0)); d = ImageDraw.Draw(im); d.rectangle((0, 0, w + 7, h + 7), outline=(0, 120, 215, 255), width=6); l, t, r, b = 4 + w * .06, 4 + h * .14, 4 + w * .94, 4 + h * .65
    for x in range(int(l), int(r), 14): d.rectangle((x, t, min(r, x + 8), t + 2), fill=(255, 200, 40, 255)); d.rectangle((x, b - 2, min(r, x + 8), b), fill=(255, 200, 40, 255))
    for y in range(int(t), int(b), 14): d.rectangle((l, y, l + 2, min(b, y + 8)), fill=(255, 200, 40, 255)); d.rectangle((r - 2, y, r, min(b, y + 8)), fill=(255, 200, 40, 255))
    return im

def scene_during(s):
    S, E = s.S, s.E; s.size = (1920, 1080); bx, by, bw = 698, 985, 524; whole = (bx, by, bw, 58); s.shots = [(0, lambda t: clip('demo.mp4', 1920, 1080, min(t * .7, 12.5)))]
    pause, zoom, frame, draw, shot, stop = [(bx + x, by + 9, 40, 40) for x in (208, 261, 314, 367, 420, 473)]
    def hand(t):
        px = s.hand[0][1]
        for c0, x, _, _, d in s.hand[1:]: px = mix(px, x, ease((t - c0 + d) / d))
        return px
    def frame_left(t):
        x = hand(0) - 301
        for i in range(int(t * 30) + 1):
            p = hand(i / 30); goal = min(p - 72, max(p + 72 - 603, x)); x += (goal - x) * .26; x = min(p - 2, max(p + 20 - 603, x))  # follows the margin like the program, and never loses the cursor
        return min(1920 - 603, max(0, x))
    def layers(t):
        out = [(blue_frame(), frame_left(t) - 4, 0, 611, 1080)] if t < E[4] - .9 else []; out.append((picture(f'bar/{min(59, int(t / .55)):03}'), bx, by, bw, 58)); u = t - S[3] - 2.6; i = min(17, u * 12) if u < 2.2 else 18 + (u - 2.2) * 12
        if S[3] + .6 < t < E[4] - 2: b = picture('drawbar'); out.append((b, 700, 130, b.width / 2, b.height / 2))
        if i >= 0: out.insert(0, (picture(f'draw/{min(35, int(i)):03}'), 0, 0, 1920, 1080))
        return out
    s.layers = layers; s.full(); s.go(0, (1150, 620)); s.go(S[0] + 1.8, (1300, 560)); s.go(S[1] + 1.2, (1010, 600)); s.go(E[1] + .1, (1840, 560), d=2.2); s.go(E[1] + 1.8, (1000, 640), d=1.6)
    s.zoom(S[2] - .1, whole, pad=90); s.mark(S[2] + .3, S[2] + 1.3, whole, 6); d = (E[2] - S[2]) / 12
    for n, b in ((1.9, pause), (3.2, zoom), (4.8, frame), (6.4, draw), (8.6, shot), (11, stop)): s.go(S[2] + d * n, b); s.mark(S[2] + d * n - .1, S[2] + d * n + .9, b, 5)
    s.full(S[3] - .2); s.keys.append((S[3] + .1, S[3] + 2.5, 'Ctrl + Alt + D'))
    s.go(S[3] + 2.6, (1290, 170)); s.go(S[3] + 4.1, (1600, 330), d=1.5); s.go(S[3] + 4.8, (1000, 760), d=.65); s.go(S[3] + 6.3, (1225, 440), d=1.5); s.keys.append((S[4] + .9, E[4] - 1.4, 'Ctrl + Alt + F10')); s.go(S[4] + 1.6, (1500, 800))

def scene_project(s):
    S, E = s.S, s.E; more = at('record-b', 'More options', 'Button'); pick = at('more-a', 'Project'); d = (E[0] - S[0]) / 10; a, b = S[0] + d * 7.2, S[0] + d * 9.6
    s.shots = [(0, 'record-b'), (a, 'more-a'), (b, 'more-b')]; s.full(); s.go(0, (1700, 1200)); s.mark(S[0] + d * 5.6, a, more); s.go(a, more, True); s.zoom(a + .1, pick, at('more-a', 'What to record'), at('more-a', 'Mouse and keyboard'), pad=110); s.go(b, pick, True); s.mark(b + .1, E[1] + .3, pick, 18)

def scene_frame(s):
    S, E, k = s.S, s.E, 'editor-frame'; wide = at(k, '16:9'); play = S[1] + .2; s.shots = [(0, k), (play, lambda t: picture(f'play-frame/{min(99, max(0, int((t - play) * 15))):03}')), (S[2] + 1.7, 'editor-wide')]
    s.full(); s.mark(S[0] + 1.4, E[0], (30, 110, 1760, 1120), 0); s.go(0, (2000, 1000)); s.zoom(S[1], (380, 110, 1060, 1120), pad=0); s.full(S[2] - .6); s.mark(S[2] + .4, S[2] + 1.6, (1846, 345, 620, 64)); s.go(S[2] + 1.6, wide, True)

def first_zoom(im, y):
    """Left and right end of the first purple bar on the timeline."""
    row = np.asarray(im)[int(y) + 16].astype(int); on = np.where((row[:, 2] > 190) & (row[:, 0] < 180) & (row[:, 1] < 130))[0]; ends = np.where(np.diff(on) > 60)[0]; return int(on[0]), int(on[ends[0]] if len(ends) else on[-1])

def scene_zoom(s):
    S, E, k = s.S, s.E, 'editor-zoom'; line = at(k, '', 'Timeline'); left, right = first_zoom(picture(k), line[1] + 204); bar = (left, line[1] + 178, right - left, 52); play = S[0] + .6; st = at(k, 'Strength')
    s.shots = [(0, k), (play, lambda t: picture(f'play-zoom/{min(75, max(0, int((t - play) * 15))):03}'))]; s.full(); s.go(0, (2000, 1000)); s.zoom(S[0] + .1, (500, 640, 1500, 1000), pad=0); s.zoom(S[1] + 2.1, (1500, 120, 1020, 620), pad=0); s.mark(S[0] + .6, E[0] + .2, bar, 8); s.go(S[0] + 1.6, bar)
    s.go(S[1] + .9, (left + 4, mid(bar)[1])); s.go(S[1] + 1.9, (right - 4, mid(bar)[1])); s.go(S[1] + 3.2, (2190, mid(st)[1])); s.mark(S[1] + 2.6, E[1] + .4, (st[0], st[1] - 6, 620, st[3] + 12))

def scene_cuts(s):
    S, E, k = s.S, s.E, 'cuts-a'; b = at(k, 'Remove pauses', 'Button'); y = at(k, '', 'Timeline')[1]; click = E[0] + .1; s.shots = [(0, k), (click, 'cuts-b')]
    s.full(); s.go(0, (1500, 900)); s.go(S[0] + 2.6, at(k, 'Cuts'), True); s.go(click, b, True); s.mark(E[0] - 1.6, click, b); s.mark(S[1], E[1], (12, y + 60, 2500, 124), 2); s.go(S[1] + 1.2, (1500, y + 120)); s.zoom(S[0] + 1.3, (1300, 110, 1220, 1130), pad=0); s.zoom(click + .5, (0, y - 120, 2528, 420), pad=0)
    s.keys.append((S[2] + .6, E[2], 'S then Delete')); s.go(S[2] + 1, (1700, y + 30)); s.go(S[3] + 1.5, (590, y + 120)); s.mark(S[3] + 1.8, E[3], (566, y + 60, 250, 124), 2)

def scene_captions(s):
    S, E, k = s.S, s.E, 'captions'; lang, b = at(k, 'Language'), at(k, 'Download', 'Button'); s.shots = [(0, k)]; s.full(); s.go(0, (1500, 1000)); s.zoom(S[0] + 1.9, (1830, 130, 660, 1110), pad=30)
    s.mark(S[0] + 2.2, S[0] + 4.1, (lang[0], lang[1] - 14, 620, 64), 8); s.go(S[0] + 3.2, (2300, mid(lang)[1])); s.go(E[0] - .6, b, True); s.mark(S[0] + 4.3, E[1], b)
    rows = [(p['x'] - 100, p['y'], p['w'] + 100, p['h']) for p in PLACES[k] if p['kind'] == 'TextBox' and p['y'] + p['h'] < 1215]; s.mark(S[2] + .3, E[2] + .2, join(*rows), 8); s.go(S[2] + 2.8, rows[1], True)

def scene_look(s):
    S, E, k = s.S, s.E, 'look'; s.shots = [(0, k), (S[1] - .1, 'sound')]; s.full(); s.go(0, (1500, 1000)); s.zoom(S[0] + .4, (900, 110, 1600, 1130), pad=0); d = (E[0] - S[0]) / 10; row = lambda r: (r[0], r[1] - 8, 620, r[3] + 16)
    c, h, w = at(k, 'Cursor size'), at(k, 'Show shortcuts'), at(k, 'Webcam'); s.mark(S[0] + d * 2, S[0] + d * 5, row(c)); s.go(S[0] + d * 3.4, (2240, mid(c)[1])); s.mark(S[0] + d * 5.2, S[0] + d * 7.4, row(h)); s.go(S[0] + d * 6.2, (2400, mid(h)[1]))
    s.mark(S[0] + d * 7.6, E[0] + .2, (w[0], w[1], 620, 275)); s.go(S[0] + d * 8.6, (2240, w[1] + 110)); n, v = at('sound', 'Reduce noise'), at('sound', 'Voice')
    s.mark(S[1] + 1, S[1] + 2.5, row(n)); s.go(S[1] + 1.8, (2400, mid(n)[1])); s.mark(S[1] + 2.6, E[1] + .3, row(v)); s.go(S[1] + 3.2, (2240, mid(v)[1]))

def scene_export(s):
    S, E = s.S, s.E; b = at('sound', 'Export', 'Button'); opened = E[0] + .05; run = E[1] + .1; total = E[2] - run + .2; y = at('export-a', 'YouTube')[1] + 18
    files = range(len(os.listdir(os.path.join(DIR, 'exporting')))); busy = [i for i in files if Image.open(os.path.join(DIR, f'exporting/{i:03}.png')).height > 1000]
    s.shots = [(0, 'sound'), (opened, 'export-a'), (S[1] + 1.8, 'export-b'), (run, lambda t: picture(f'exporting/{busy[min(len(busy) - 1, max(0, int((t - run) / total * len(busy))))]:03}')), (run + total, 'export-c')]
    s.full(); s.zoom(S[1] + .2, (0, 30, 1088, 520), pad=0); s.zoom(S[1] + 2.1, (0, 850, 1088, 540), pad=0); s.mark(S[0] + .6, opened, b); s.go(0, (1500, 900)); s.go(E[0] - .1, b, True); s.go(opened + .01, (700, 900)); s.go(S[1] + 1.7, (980, y), True); s.go(run - .05, at('export-b', 'Export', 'Button'), True); s.go(run + 1.5, (800, 1280)); s.go(run + total, (960, 330))

def scene_help(s):
    S, E, k = s.S, s.E, 'library-page'; x, y, w, h = max((p['x'], p['y'], p['w'], p['h']) for p in PLACES[k] if p['kind'] == 'Button' and p['text'] == 'Edit'); e = (x, y, w, h); r = at('settings', 'Save report', 'Button')
    s.shots = [(0, k), (S[2] - .1, 'settings')]; s.full(); s.go(0, (1700, 900)); s.go(S[0] + 3, e); s.mark(S[0] + 2.3, E[0] + .2, e); s.paint = paint_recover; s.zoom(S[2] + .5, (490, 1090, 1650, 410), pad=0); s.go(S[2] + 2.3, r, True); s.mark(S[2] + 1.6, E[2] + .4, r)


# ---------- drawn scenes ----------
def paint_intro(s, b, t):
    two = s.S[1] - .35; a = fade(t, .1, two, .5)
    if t < two: paste(b, icon(170), W / 2 - 85, 300 - 20 * (1 - ease((t - .1) / .8)), a); text(b, (W / 2, 570), 'Follow Recorder', 104, weight='b', alpha=a); text(b, (W / 2, 680), 'How to make your first video', 44, DIM, alpha=a); return
    u = t - two; one = ease(u / .6); d = s.E[1] - s.S[1]; v = ease((t - s.S[1] - d * .48) / .6); w = ease((t - s.S[1] - d * .76) / .6); x = mix(544, 90, v)
    card(b, clip('demo.mp4', 832, 468, 3 + u), x, 290, alpha=one); text(b, (x + 416, 830), 'You record your screen once', 36, alpha=one)
    if v > 0: text(b, (985, 520), '→', 80, AMBER, alpha=v); card(b, clip(REEL, 270, 480, 3 + u), 1060, 284 + 30 * (1 - v), alpha=v); text(b, (1195, 830), 'Reels 9:16', 34, alpha=v)
    if w > 0: card(b, clip(WIDE, 440, 248, 3 + u), 1400, 400 + 30 * (1 - w), alpha=w); text(b, (1620, 830), 'YouTube 16:9', 34, alpha=w)

def paint_install(s, b, t):
    S, E = s.S, s.E; a = fade(t, .05, S[1] - .1, .35)
    if a > 0:
        card(b, Image.new('RGB', (980, 300), (32, 41, 58)), 470, 340, 22, a); paste(b, icon(150), 530, 415, a); text(b, (725, 455), 'FollowRecorder-1.6.0-Setup.exe', 38, anchor='l', alpha=a); text(b, (725, 520), 'Double-click to install', 30, DIM, anchor='l', alpha=a)
        f = ease((t - .6) / 1.2); cursor(b, mix(1250, 620, f), mix(800, 500, f), t - 1.9, a)
    a = fade(t, S[1] - .1, s.length, .35)
    if a <= 0: return
    more = S[3] + .95; run = E[3] + .1; x, y = 510, 170; c = Image.new('RGB', (900, 620), (0, 92, 168)); d = ImageDraw.Draw(c); d.text((60, 60), 'Windows protected your PC', WHITE, font(50)); d.text((60, 160), 'Windows stopped an app that it does not know.', WHITE, font(30, 'r')); d.text((60, 204), 'Running this app might put your PC at risk.', WHITE, font(30, 'r'))
    if t < more + .15: d.text((60, 262), 'More info', WHITE, font(30)); d.line((60, 303, 60 + d.textlength('More info', font(30)), 303), fill=WHITE, width=2)
    else: d.text((60, 270), 'App:  FollowRecorder-1.6.0-Setup.exe', WHITE, font(28, 'r')); d.text((60, 312), 'Publisher:  Unknown publisher', WHITE, font(28, 'r')); d.rectangle((400, 520, 610, 580), fill=(255, 255, 255)); d.text((505, 549), 'Run anyway', (0, 60, 120), font(28), anchor='mm')
    d.rectangle((640, 520, 850, 580), outline=WHITE, width=2); d.text((745, 549), "Don't run", WHITE, font(28), anchor='mm'); card(b, c, x, y, 6, a); text(b, (W / 2, 850), 'Simplified picture of the Windows message', 26, DIM, alpha=a); g = fade(t, S[2], E[2] + .25, .3)
    if g > 0: im = Image.new('RGBA', (760, 110), (0, 0, 0, 0)); d = ImageDraw.Draw(im); d.rounded_rectangle((0, 0, 759, 109), 20, fill=(20, 28, 42, 255), outline=AMBER + (255,), width=4); d.text((380, 53), 'Did your seller send you this file?', WHITE + (255,), font(38), anchor='mm'); paste(b, im, 580, 520, g)
    f1, f2 = ease((t - S[3] + .1) / .9), ease((t - more - .5) / .9); cursor(b, mix(mix(1500, x + 130, f1), x + 505, f2), mix(mix(880, y + 285, f1), y + 555, f2), t - (run if f2 > .5 else more), a)

def paint_result(s, b, t):
    a = fade(t, 0, s.length, .35); one = a * ease((t - .1) / .6); two = a * ease((t - 1.1) / .6); card(b, clip(REEL, 450, 800, 4.5 + t), 110, 110, 18, one); card(b, clip(WIDE, 1190, 669, 4.5 + t), 630, 110, 18, two); text(b, (1225, 850), 'Made from the same recording', 40, DIM, alpha=two)

def paint_recover(s, b, t):
    g = fade(t, s.S[1], s.E[1] + .2, .35)
    if g <= 0: return
    b.paste(Image.blend(b, Image.new('RGB', b.size, (5, 8, 14)), .72 * g))
    for i, (line, when) in enumerate([('Power cut while recording', .2), ('Open Follow Recorder again', 2.3), ('Recover the recording', 4.2)]):
        k = ease((t - s.S[1] - when) / .4) * g; y = 300 + i * 145; card(b, Image.new('RGB', (820, 110), (34, 46, 68)), 550, y, 20, k); text(b, (610, y + 55), str(i + 1), 46, AMBER, 'b', alpha=k); text(b, (670, y + 55), line, 38, anchor='l', alpha=k)

def paint_end(s, b, t):
    a = fade(t, 0, s.length + 1, .5); paste(b, icon(150), W / 2 - 75, 200, a); text(b, (W / 2, 440), 'Follow Recorder', 88, weight='b', alpha=a); text(b, (W / 2, 540), 'Record once. Publish everywhere.', 42, DIM, alpha=a)
    k = keycaps('Ctrl + Alt + F10'); paste(b, k, (W - k.width) / 2, 660, a); text(b, (W / 2, 790), 'Start or stop recording', 30, DIM, alpha=a)


# ---------- windows with camera, cursor and marks ----------
def view(s, t, iw, ih):
    """Scale and centre of the camera over a window."""
    least = min(VW / iw, VH / ih)
    def target(r):
        if r is None: return least, iw / 2, ih / 2
        k = max(least, min(VW / r[2], VH / r[3], 2.2 if s.size else 1.25)); hx, hy = VW / 2 / k, VH / 2 / k; cx, cy = mid(r); return k, (iw / 2 if iw < 2 * hx else min(iw - hx, max(hx, cx))), (ih / 2 if ih < 2 * hy else min(ih - hy, max(hy, cy)))
    now = target(None)
    for a, r in s.cams:
        if t < a: break
        f = ease((t - a) / .9); to = target(r); now = (math.exp(mix(math.log(now[0]), math.log(to[0]), f)), mix(now[1], to[1], f), mix(now[2], to[2], f))
    return now

def shot_at(s, i, t): v = s.shots[i][1]; return v(t) if callable(v) else picture(v)

def window(s, base, t):
    i = max(k for k, x in enumerate(s.shots) if x[0] <= t); im = shot_at(s, i, t); iw, ih = s.size or im.size; k, cx, cy = view(s, t, iw, ih); x0, y0 = VX + VW / 2 - cx * k, VY + VH / 2 - cy * k
    l, top, r, bot = max(VX, round(x0)), max(VY, round(y0)), min(VX + VW, round(x0 + iw * k)), min(VY + VH, round(y0 + ih * k)); w, h = r - l, bot - top
    cut = lambda p: p.resize((w, h), Image.BICUBIC, box=(max(0, (l - x0) / k), max(0, (top - y0) / k), min(p.width, (r - x0) / k), min(p.height, (bot - y0) / k))); pic = cut(im); since = t - s.shots[i][0]
    if i and since < .22:
        old = shot_at(s, i - 1, s.shots[i][0])
        if old.size == im.size: pic = Image.blend(cut(old), pic, ease(since / .22))
    for lay, x, y, lw, lh in (s.layers(t) if s.layers else []): paste(pic, lay.resize((max(1, round(lw * k)), max(1, round(lh * k))), Image.BICUBIC), round(x0 + x * k - l), round(y0 + y * k - top))
    a = fade(t, 0, s.length, .28); card(base, pic, l, top, 14, a); paste(base, ring(w, h, 14, 2, (78, 92, 118)), l, top, a * .8)
    for a0, b0, m in s.marks:
        g = fade(t, a0, b0, .22)
        if g <= 0: continue
        e = 14 * (1 - g); x, y, x2, y2 = x0 + m[0] * k - e, y0 + m[1] * k - e, x0 + (m[0] + m[2]) * k + e, y0 + (m[1] + m[3]) * k + e; x, y, x2, y2 = round(max(x, VX - 4)), round(max(y, VY - 4)), round(min(x2, VX + VW + 4)), round(min(y2, VY + VH + 4))
        if x2 - x > 8 and y2 - y > 8: paste(base, ring(x2 - x, y2 - y, 12, 5, AMBER), x, y, g * a)
    px, py, hit = *s.hand[0][1:3], -9
    for c0, x, y, click, d in s.hand[1:]:
        f = ease((t - c0 + d) / d); px, py = mix(px, x, f), mix(py, y, f)
        if click and t >= c0: hit = c0
    x, y = x0 + px * k, y0 + py * k
    if VX - 20 < x < VX + VW + 20 and VY - 20 < y < VY + VH + 20: cursor(base, x, y, t - hit, a)


# ---------- the whole video ----------
def spoken_parts(line):
    """The sentence as it is read on the screen, in pieces that fit one line."""
    parts = [line.replace('Control, Alt, F10', 'Ctrl + Alt + F10').replace('Control, Alt, D', 'Ctrl + Alt + D')]
    while any(len(p) > 74 for p in parts):
        k = next(j for j, p in enumerate(parts) if len(p) > 74); p = parts[k]; cuts = [j + 1 for j in range(18, len(p) - 18) if p[j] in '.,' and p[j + 1] == ' '] or [j for j, c in enumerate(p) if c == ' ']
        c = min(cuts, key=lambda j: abs(j - len(p) / 2)); parts[k:k + 1] = [p[:c].strip(), p[c:].strip()]
    return parts

SCENES, TOTAL = [], 0
for _name, _lines in SCRIPT: SCENES.append(Scene(_name, _lines, TOTAL)); TOTAL += SCENES[-1].length
SUBTITLES = []
for _s in SCENES:
    for _i, _line in enumerate(_s.lines):
        _parts = spoken_parts(_line); _t = _s.start + _s.S[_i]; _d = (_s.E[_i] - _s.S[_i]) / sum(map(len, _parts))
        for _p in _parts: SUBTITLES.append((_t, _t + _d * len(_p), _p)); _t += _d * len(_p)

def frame(n):
    t = n / FPS; base = backdrop().copy(); s = SCENES[bisect.bisect_right([s.start for s in SCENES], t) - 1]; u = t - s.start
    if s.shots: window(s, base, u)
    if s.paint: s.paint(s, base, u)
    for a, b, line in s.keys:
        g = fade(u, a, b, .22)
        if g > 0: c = keycaps(line); p = Image.new('RGBA', (c.width + 60, c.height + 30), (0, 0, 0, 0)); ImageDraw.Draw(p).rounded_rectangle((0, 0, p.width - 1, p.height - 1), 22, fill=(8, 12, 20, 235), outline=(78, 92, 118, 255), width=2); p.alpha_composite(c, (30, 18)); paste(base, p, (W - p.width) / 2, VY + VH * (.7 if s.name == 'during' else .5) - 60 + 16 * (1 - g), g)
    if s.name in TITLES:
        g = ease(u / .4); number = str(list(TITLES).index(s.name) + 1); text(base, (VX, 48), number, 32, AMBER, 'b', 'l', g); text(base, (VX + 18 + 20 * len(number), 48), TITLES[s.name], 32, WHITE, 'sb', 'l', g); text(base, (W - 262, 48), 'Follow Recorder', 26, DIM, 'r', 'l')
    d = ImageDraw.Draw(base); d.rectangle((0, H - 5, W, H), fill=(26, 36, 54)); d.rectangle((0, H - 5, int(W * t / TOTAL), H), fill=BLUE)
    line = next((x[2] for x in reversed(SUBTITLES) if x[0] <= t < x[1] + .2), None)
    if line: c = subtitle(line); paste(base, c, (W - c.width) / 2, 978)
    edge = min(1, t / .4, (TOTAL - t) / .6); return base if edge >= 1 else Image.blend(Image.new('RGB', (W, H)), base, max(0, edge))

def frame_bytes(n): return frame(n).tobytes()

def sound(path):
    from scipy.signal import butter, resample_poly, sosfilt
    rate = 48000; out = np.zeros(int(TOTAL * rate) + rate, np.float32); n = int(.03 * rate); tick = np.random.default_rng(3).normal(0, 1, n) * np.exp(-np.arange(n) / (.0035 * rate)); tick = sosfilt(butter(2, [1200, 5000], 'band', fs=rate, output='sos'), tick).astype(np.float32) * .16
    for s in SCENES:
        for t, a, r in s.voice: a = resample_poly(a, rate // r, 1).astype(np.float32); f = int(.01 * rate); a[:f] *= np.linspace(0, 1, f); a[-f:] *= np.linspace(1, 0, f); i = int((s.start + t) * rate); out[i:i + len(a)] += a
        for t, _, _, click, _ in s.hand:
            if click: i = int((s.start + t) * rate); out[i:i + n] += tick
    out = sosfilt(butter(2, 80, 'high', fs=rate, output='sos'), out); out *= .8 / abs(out).max()
    with wave.open(path, 'wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(rate); w.writeframes((out[:int(TOTAL * rate)] * 32767).astype(np.int16).tobytes())

if __name__ == '__main__':
    print(f'{TOTAL:.1f} s  ' + ' '.join(f'{s.name}@{s.start:.1f}' for s in SCENES))
    if len(sys.argv) < 4 or not os.path.exists(raw_name(*CLIPS[-1])): prepare()
    if len(sys.argv) > 3:
        ts = [float(x) for x in sys.argv[3].split(',')]; sheet = Image.new('RGB', (960 * 3, 540 * math.ceil(len(ts) / 3)))
        for i, t in enumerate(ts): sheet.paste(frame(int(t * FPS)).resize((960, 540), Image.LANCZOS), (i % 3 * 960, i // 3 * 540))
        sheet.save(os.path.join(DIR, 'check.png')); sys.exit()
    wav = os.path.join(DIR, 'sound.wav'); sound(wav)
    p = subprocess.Popen(['ffmpeg', '-v', 'error', '-y', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(FPS), '-i', '-', '-i', wav, '-vf', 'scale=out_color_matrix=bt709:out_range=tv', '-c:v', 'libx264', '-preset', 'slow', '-crf', '19', '-pix_fmt', 'yuv420p', '-colorspace', 'bt709', '-color_primaries', 'bt709', '-color_trc', 'bt709',
                          '-af', 'loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000', '-c:a', 'aac', '-b:a', '160k', '-movflags', '+faststart', '-map_metadata', '-1', '-metadata', 'title=Follow Recorder - How to make your first video', sys.argv[2]], stdin=subprocess.PIPE)
    # A few pictures at a time: they are 6 MB each and would fill the memory when the encoder is slower.
    with Pool(min(4, os.cpu_count())) as pool:
        for first in range(0, int(TOTAL * FPS), 60):
            for b in pool.map(frame_bytes, range(first, min(first + 60, int(TOTAL * FPS))), 5): p.stdin.write(b)
            if first % 900 == 0: print(f'{first / FPS:.0f} s', flush=True)
    p.stdin.close(); sys.exit(p.wait())
