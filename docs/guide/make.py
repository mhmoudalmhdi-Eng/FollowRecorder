"""Builds the user guide PDF. Usage: python docs/guide/make.py <folder with the pictures> <result.pdf>
Pictures: python docs/guide/demo.py <folder>, then EngineTests guide <folder>."""
import glob, os, shutil, subprocess, sys
import pymupdf
from PIL import Image

src, target = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2]); here = os.path.dirname(os.path.abspath(__file__)); work = os.path.join(src, "page"); os.makedirs(work, exist_ok=True)
shot = lambda n: Image.open(os.path.join(src, f"shot-{n}.png"))
def save(im, name, width):
    if im.width > width: im = im.resize((width, round(im.height * width / im.width)), Image.LANCZOS)
    im.save(os.path.join(work, name), **({"quality": 90} if name.endswith("jpg") else {"optimize": True}))

save(shot("record").convert("RGB"), "record.png", 1700); save(shot("editor-frame").convert("RGB"), "editor-frame.png", 2000); save(shot("export").convert("RGB"), "export.png", 800)
save(shot("picker").convert("RGB"), "picker.png", 1000); save(shot("app-video").convert("RGB"), "app-video.jpg", 1500)
save(shot("library").convert("RGB").crop((0, 0, 2208, 660)), "library.png", 1800); save(shot("minibar"), "minibar.png", 2000); save(shot("drawbar"), "drawbar.png", 2000)
panels = {"frame": 1078, "zoom": 1122, "cuts": 1185, "captions": 1185, "look": 1185, "sound": 660}  # lower edge of the interesting part
for n, bottom in panels.items(): save(shot("editor-" + n).convert("RGB").crop((14, 214, 734, bottom)), f"panel-{n}.png", 720)
save(shot("editor-cuts").convert("RGB").crop((0, 1330, 2528, 1642)), "timeline-cuts.png", 2000)
def frame(name):
    f = next(x for x in glob.glob(os.path.join(src, "library", "*.mp4")) if name in os.path.basename(x)); p = os.path.join(work, "f.png")
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-ss", "9.9", "-i", f, "-frames:v", "1", p], check=True); return Image.open(p).convert("RGB")
wide = frame("يوتيوب"); save(wide, "youtube.jpg", 1600); save(frame("ريلز"), "reels.jpg", 900); save(wide.crop((1430, 700, 1920, 1080)), "camera.jpg", 490)
icon = Image.open(os.path.join(here, "..", "..", "src", "FollowRecorder", "app.ico")); icon.size = (256, 256); icon.convert("RGBA").save(os.path.join(work, "icon.png"))
shutil.copy(os.path.join(here, "guide.html"), work)

edge = next(p for p in (r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", r"C:\Program Files\Google\Chrome\Application\chrome.exe") if os.path.exists(p))
raw = os.path.join(src, "raw.pdf")
if os.path.exists(raw): os.remove(raw)
subprocess.run([edge, "--headless=new", "--disable-gpu", "--no-first-run", "--user-data-dir=" + os.path.join(src, "browser"), "--no-pdf-header-footer", "--print-to-pdf=" + raw, "file:///" + os.path.join(work, "guide.html").replace("\\", "/")], check=True, capture_output=True, timeout=90)
doc = pymupdf.open(raw); print(doc.metadata["title"], "|", doc.page_count, "pages")
if "OVERFLOW" in doc.metadata["title"] or doc.page_count != 15: print("CHECK THE LAYOUT")
doc.set_metadata({"title": "دليل استخدام Follow Recorder 1.6.0", "subject": "دليل المستخدم", "author": "Follow Recorder", "creator": "", "producer": ""})
names = ["الغلاف", "ما الذي يقدمه البرنامج؟", "التثبيت وأول فيديو", "شاشة التسجيل", "تسجيل برنامج واحد", "أثناء التسجيل", "الرسم على الشاشة والكاميرا", "التعرف على المحرر", "الإطار والتكبير", "القص وحذف الصمت", "الترجمة", "الشكل والصوت", "التصدير والمكتبة", "الاختصارات", "حل المشكلات"]
if doc.page_count == len(names): doc.set_toc([[1, n, i + 1] for i, n in enumerate(names)])
doc.save(target, garbage=4, deflate=True); print(target, os.path.getsize(target) // 1024, "KB")
for i, page in enumerate(doc): page.get_pixmap(dpi=80).save(os.path.join(src, f"view{i + 1:02}.png"))
for k in range(0, doc.page_count, 4):
    ims = [Image.open(os.path.join(src, f"view{i + 1:02}.png")) for i in range(k, min(k + 4, doc.page_count))]; s = Image.new("RGB", (sum(i.width + 10 for i in ims), ims[0].height), "gray"); x = 0
    for i in reversed(ims): s.paste(i, (x, 0)); x += i.width + 10
    s.save(os.path.join(src, f"pages{k // 4 + 1}.png"))
