"""Compare encoded outputs of the fidelity probe with the reference picture.
usage: python -I analyze.py <fid dir>"""
import json, os, subprocess, sys
import numpy as np
from PIL import Image

D = sys.argv[1]
W, H, FPS = 1920, 1080, 30
PATCHES = ["red","green","blue","cyan","magenta","yellow","white","black","gray128","gray32","gray224","vscode","win-accent","orange","skin","teal"]

def load(p):
    return np.asarray(Image.open(p).convert("RGB"), dtype=np.float64)

ref = load(os.path.join(D, "ref.png"))
def expected(i):
    off = max(0, i - 90) * 8 % H
    return np.roll(ref, -off, axis=0)

def psnr(a, b):
    mse = np.mean((a - b) ** 2)
    return 99.0 if mse == 0 else 10 * np.log10(255 ** 2 / mse)

REG = {  # y0, y1, x0, x1 in the still frame
    "text-light": (130, 600, 15, 970), "text-dark": (130, 600, 980, 1900), "color-text": (595, 625, 15, 1900),
    "1px-lines": (680, 900, 20, 920), "checker": (680, 900, 1000, 1300), "ramp": (680, 900, 1350, 1900),
}

def chroma(img):  # BT.709 Cb/Cr magnitude, used to measure colour-edge smearing
    r, g, b = img[..., 0], img[..., 1], img[..., 2]
    y = 0.2126 * r + 0.7152 * g + 0.0722 * b
    return np.stack([(b - y) / 1.8556, (r - y) / 1.5748], -1)

def report(img, exp, label):
    out = {"label": label, "psnr_all": round(psnr(img, exp), 2)}
    for k, (y0, y1, x0, x1) in REG.items():
        out[k] = round(psnr(img[y0:y1, x0:x1], exp[y0:y1, x0:x1]), 2)
    y0, y1, x0, x1 = REG["color-text"]
    out["chroma_err_colortext"] = round(float(np.mean(np.abs(chroma(img[y0:y1, x0:x1]) - chroma(exp[y0:y1, x0:x1])))), 2)
    errs = {}
    for i, name in enumerate(PATCHES):
        x0 = 20 + i * 116 + 20; x1 = x0 + 60
        m = img[40:80, x0:x1].reshape(-1, 3).mean(0); e = exp[40:80, x0:x1].reshape(-1, 3).mean(0)
        errs[name] = [int(round(v)) for v in (m - e)]
    out["patch_delta_rgb"] = errs
    out["patch_max_abs"] = int(max(max(abs(v) for v in d) for d in errs.values()))
    return out

def ffprobe(p):
    r = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                        "stream=codec_name,profile,pix_fmt,width,height,color_range,color_space,color_transfer,color_primaries,bit_rate",
                        "-of", "json", p], capture_output=True, text=True)
    return json.loads(r.stdout)["streams"][0]

def ff_decode(p, frame, out, force709=False):
    vf = f"select=eq(n\\,{frame})"
    if force709:
        vf += ",scale=in_color_matrix=bt709:in_range=tv:out_range=pc:flags=accurate_rnd+full_chroma_int"
    else:
        vf += ",scale=flags=accurate_rnd+full_chroma_int"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", p, "-vf", vf, "-frames:v", "1", "-pix_fmt", "rgb24", out], check=True)
    return load(out)

results = []
names = ["project-master-h264-gpu", "project-master-hevc-gpu", "video-balanced-h264-gpu", "video-best-h264-cpu",
         "video-444-balanced", "project-master-444-archival",
         "project-master-h264-gpu.export-h264-best", "project-master-444-archival.export-h264-best"]
for n in names:
    p = os.path.join(D, n + ".mp4")
    if not os.path.exists(p):
        print("MISSING", n); continue
    info = ffprobe(p); size = os.path.getsize(p)
    row = {"name": n, "MB": round(size / 1e6, 2), "Mbps": round(size * 8 / 6 / 1e6, 2), "probe": info}
    for fr in (45, 150):
        img = ff_decode(p, fr, os.path.join(D, f"{n}.ff-{fr}.png"))
        row[f"ffmpeg_tags_f{fr}"] = report(img, expected(fr), "ffmpeg (stream tags)")
    img = ff_decode(p, 45, os.path.join(D, f"{n}.ff709-45.png"), force709=True)
    row["ffmpeg_forced709_f45"] = report(img, expected(45), "ffmpeg forced BT.709 tv")
    for fr in (45, 150):
        ap = os.path.join(D, f"{n}.app-{fr}.png")
        if os.path.exists(ap):
            row[f"app_reader_f{fr}"] = report(load(ap), expected(fr), "app VideoReader+Compositor")
    results.append(row)

with open(os.path.join(D, "results.json"), "w", encoding="utf-8") as f:
    json.dump(results, f, indent=1)

def short(r):
    return (f"all {r['psnr_all']:5.2f} | txtL {r['text-light']:5.2f} txtD {r['text-dark']:5.2f} colTxt {r['color-text']:5.2f} "
            f"lines {r['1px-lines']:5.2f} chk {r['checker']:5.2f} ramp {r['ramp']:5.2f} | chromaErr {r['chroma_err_colortext']:5.2f} | patchMax {r['patch_max_abs']}")
for r in results:
    pr = r["probe"]
    print(f"\n== {r['name']}  {r['MB']} MB ({r['Mbps']} Mbit/s)  {pr.get('codec_name')} {pr.get('profile')} {pr.get('pix_fmt')} {pr.get('width')}x{pr.get('height')} "
          f"range={pr.get('color_range')} space={pr.get('color_space')} trc={pr.get('color_transfer')} prim={pr.get('color_primaries')}")
    for k in ("ffmpeg_tags_f45", "ffmpeg_tags_f150", "ffmpeg_forced709_f45", "app_reader_f45", "app_reader_f150"):
        if k in r: print(f"  {k:22s} {short(r[k])}")
    if "app_reader_f45" in r:
        print("  app patch dRGB:", {k: v for k, v in r["app_reader_f45"]["patch_delta_rgb"].items() if max(map(abs, v)) >= 3})
    print("  ff  patch dRGB:", {k: v for k, v in r["ffmpeg_tags_f45"]["patch_delta_rgb"].items() if max(map(abs, v)) >= 3})
