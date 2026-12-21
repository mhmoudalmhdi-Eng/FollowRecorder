"""Draws the demonstration recording used for the pictures in the user guide: demo.mp4, cam.mp4, voice.f32, demo.json."""
import json, math, os, subprocess, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont

out = sys.argv[1]; os.makedirs(out, exist_ok=True)
W, H, FPS, SEC = 1920, 1080, 30, 18
font = lambda s, b=False: ImageFont.truetype("C:/Windows/Fonts/" + ("segoeuib.ttf" if b else "segoeui.ttf"), s)

def road(t):  # centre line of the road, t = 0..1
    x = 330 + 1480 * t; return x, 640 - 250 * math.sin(t * 3.4 - .5) * (0.5 + .5 * t) + 60 * math.sin(t * 9)

def base():
    im = Image.new("RGB", (W, H), (27, 33, 43)); d = ImageDraw.Draw(im)
    for x in range(260, W, 80): d.line((x, 100, x, 1040), fill=(36, 44, 57))
    for y in range(100, 1040, 80): d.line((260, y, W, y), fill=(36, 44, 57))
    for k in range(16):  # ground contours
        p = [(x, 160 + k * 60 + 46 * math.sin(x / 210 + k * .45) + 26 * math.sin(x / 95 - k * .3)) for x in range(260, W + 8, 8)]
        d.line([q for q in p if 100 < q[1] < 1040], fill=(70, 103, 92) if k % 5 else (104, 150, 128), width=2 if k % 5 else 3)
    d.rectangle((0, 0, W, 100), fill=(43, 50, 63)); d.rectangle((0, 100, 260, H), fill=(34, 40, 51)); d.rectangle((0, 1040, W, H), fill=(43, 50, 63))
    d.text((24, 10), "Road plan - sheet 01", font=font(20, True), fill=(225, 231, 240))
    for i, n in enumerate(["Surface", "Alignment", "Profile", "Sections", "Labels", "Export"]):
        x = 24 + i * 168; d.rounded_rectangle((x, 46, x + 152, 88), 8, fill=(58, 67, 84)); d.text((x + 76, 67), n, font=font(19), fill=(214, 221, 232), anchor="mm")
    for i, n in enumerate(["Surfaces", "   Existing ground", "Alignments", "   Main road", "Profiles", "   Design level", "Points"]):
        d.text((22, 126 + i * 40), n, font=font(19, not n.startswith(" ")), fill=(176, 187, 203) if n.startswith(" ") else (228, 233, 241))
    d.text((24, 1049), "Scale 1:500     Snap on     Grid on", font=font(17), fill=(160, 171, 188)); return im

bg = base()
def offset(points, o):
    r = []
    for i, (x, y) in enumerate(points):
        a = points[max(0, i - 1)]; b = points[min(len(points) - 1, i + 1)]; l = math.hypot(b[0] - a[0], b[1] - a[1]) or 1
        r.append((x - (b[1] - a[1]) / l * o, y + (b[0] - a[0]) / l * o))
    return r

def screen(t):
    im = bg.copy(); d = ImageDraw.Draw(im); part = min(1, max(0.02, (t - 1) / 7.5)); pts = [road(i / 240 * part) for i in range(241)]
    if part > .03:
        d.line(offset(pts, -34) + offset(pts, 34)[::-1], fill=(27, 33, 43)); d.polygon(offset(pts, -34) + offset(pts, 34)[::-1], fill=(62, 72, 90))
        for o in (-34, 34): d.line(offset(pts, o), fill=(236, 240, 246), width=3)
        for i in range(0, 240, 6): d.line(pts[i:i + 4], fill=(255, 196, 46), width=4)
    for i in range(0, 11):
        if i / 10 > part: break
        x, y = road(i / 10); d.ellipse((x - 7, y - 7, x + 7, y + 7), fill=(64, 170, 255)); d.text((x, y - 62), f"0+{i * 50:03d}", font=font(21, True), fill=(140, 205, 255), anchor="mm")
    if t > 9.5:
        x, y = road(.62); d.rounded_rectangle((x + 60, y - 210, x + 330, y - 90), 10, fill=(245, 248, 252)); d.line((x, y, x + 70, y - 100), fill=(245, 248, 252), width=3)
        d.text((x + 80, y - 198), "Curve C2", font=font(24, True), fill=(27, 33, 43)); d.text((x + 80, y - 162), "R = 180.00 m", font=font(20), fill=(60, 70, 88)); d.text((x + 80, y - 132), "L = 96.40 m", font=font(20), fill=(60, 70, 88))
    return im

def pipe(name, w, h): return subprocess.Popen(["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{w}x{h}", "-r", str(FPS), "-i", "-", "-c:v", "libx264", "-crf", "14", "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p", "-colorspace", "bt709", "-vf", "scale=out_color_matrix=bt709", os.path.join(out, name)], stdin=subprocess.PIPE)
p = pipe("demo.mp4", W, H)
for i in range(FPS * SEC): p.stdin.write(screen(i / FPS).tobytes())
p.stdin.close(); p.wait()

# The presenter is a drawing, not a person.
cam = Image.new("RGB", (640, 480), (41, 98, 168)); d = ImageDraw.Draw(cam)
d.ellipse((60, -60, 580, 460), fill=(58, 122, 200)); d.ellipse((150, 330, 490, 700), fill=(245, 247, 250)); d.polygon([(285, 335), (355, 335), (320, 400)], fill=(229, 62, 77))
d.rounded_rectangle((288, 270, 352, 350), 26, fill=(222, 170, 132)); d.ellipse((232, 110, 408, 312), fill=(236, 186, 148)); d.pieslice((224, 88, 416, 290), 180, 360, fill=(48, 38, 36)); d.rectangle((224, 178, 240, 214), fill=(48, 38, 36)); d.rectangle((400, 178, 416, 214), fill=(48, 38, 36))
for x in (284, 356): d.ellipse((x - 8, 208, x + 8, 226), fill=(48, 38, 36))
d.arc((288, 226, 352, 276), 20, 160, fill=(150, 70, 60), width=6)
p = pipe("cam.mp4", 640, 480)
for i in range(FPS * SEC): p.stdin.write(cam.tobytes())
p.stdin.close(); p.wait()

# A sound shaped like speech, with two pauses, only to draw a natural waveform.
n = 48000 * SEC; t = np.arange(n) / 48000; rng = np.random.default_rng(3); talk = ((t > .6) & (t < 4.1)) | ((t > 5.6) & (t < 9.4)) | ((t > 11.1) & (t < 17.2))
slow = np.interp(t, np.arange(0, SEC + .12, .12), rng.uniform(.12, 1, int(SEC / .12) + 2)[:len(np.arange(0, SEC + .12, .12))]) ** 1.4
v = (np.sin(2 * np.pi * 150 * t) + .5 * np.sin(2 * np.pi * 420 * t) + .3 * rng.standard_normal(n)) * .16 * slow * talk + rng.standard_normal(n) * .0005
v.astype("<f4").tofile(os.path.join(out, "voice.f32"))

c1, c2, c3 = road(.28), road(.62), road(.62); keys = [(0, 700, 900), (2, 700, 900), (3.6, 268, 67), (4.6, 268, 67), (6, *c1), (7.2, *c1), (9, *c2), (12, *c2), (14, *road(.9)), (18, *road(.9))]
cur = []
for i in range(SEC * 60 + 1):
    s = i / 60; a = max(k for k in range(len(keys)) if keys[k][0] <= s); b = min(a + 1, len(keys) - 1); f = 0 if a == b else (s - keys[a][0]) / (keys[b][0] - keys[a][0]); f = f * f * (3 - 2 * f)
    cur.append([round(s, 3), round(keys[a][1] + (keys[b][1] - keys[a][1]) * f, 1), round(keys[a][2] + (keys[b][2] - keys[a][2]) * f, 1)])
json.dump({"cursor": cur, "clicks": [[4.2, 268, 67], [6.6, *c1], [9.4, *c2]]}, open(os.path.join(out, "demo.json"), "w"))
screen(11).save(os.path.join(out, "demo.png"))
