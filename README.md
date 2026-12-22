# Follow Recorder

A screen recorder and video editor for Windows, made for tutorials. The frame follows your mouse, and the video looks like the screen itself.

[What's new](CHANGELOG.md) · [Full guide (Arabic)](README-ar.txt) · [العربية](#بالعربية)

## What it does

**Records**
- Follows the mouse with a smooth frame, in vertical 9:16, wide 16:9, square and other shapes. It can also record the whole screen or a fixed area.
- Records one program only and hides everything else on the screen.
- Zooms in when you click.
- Records the microphone, the computer's sound and the camera.
- Lets you draw, number steps and type text on the screen while recording.

**Keeps the picture sharp**
- The screen is recorded without loss, at its real size and up to 60 frames per second.
- The MP4 keeps every screen pixel in its own colour, so small text and thin coloured lines stay clear.
- The MP4 is made automatically when you stop. You can keep it at the size of the screen, or choose 1080p or 720p.
- If the power or the program stops suddenly, the recording can still be opened.

**Edits**
- Cut, split and remove silence. The original recording is never changed.
- Change the frame, the zoom and the cursor after recording.
- Add arrows, boxes, spotlights, text, step numbers, blur, freeze frames, and an intro or outro.
- Make Arabic or English captions on your own computer. The speech model is downloaded once, and your voice is not sent anywhere.
- Add a voice-over or music, reduce noise and even out the sound level.

The interface is in Arabic and English.

## Requirements

Windows 10 or 11, 64-bit.

## Shortcuts

You can change these in Settings.

| Keys | Action |
| --- | --- |
| `Ctrl+Alt+F10` | Start / stop |
| `Ctrl+Alt+F12` | Pause / resume |
| `Ctrl+Alt+F9` | Zoom in / out |
| `Ctrl+Alt+D` | Draw on the screen |
| `Ctrl+Alt+F11` | Screenshot |
| `Ctrl+Alt+F8` | Show / hide the frame |

## The code

Written in C# with .NET 10 and WPF. Recording and rendering use Direct3D, Direct2D and Media Foundation. The layout of the code is described in [BUILD.txt](BUILD.txt).

## Rights

Copyright (c) 2026 Mahmoud Mahdi. All rights reserved. The code is published for viewing only: see [LICENSE.txt](LICENSE.txt). Third-party components keep their own licences: see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

---

<div dir="rtl">

## بالعربية

برنامج لتسجيل الشاشة وتحرير الفيديو على ويندوز، مصمم للشروحات. الإطار يتبع الماوس، والفيديو يظهر كأنك تنظر إلى الشاشة نفسها.

### التسجيل

- إطار يتبع الماوس بنعومة، بشكل طولي 9:16 أو عرضي 16:9 أو مربع وغيرها. ويمكن تسجيل الشاشة كلها أو منطقة ثابتة منها.
- تسجيل برنامج واحد فقط، مع إخفاء كل ما عداه على الشاشة.
- تكبير تلقائي عند النقر.
- تسجيل الميكروفون وصوت الجهاز والكاميرا.
- الرسم وترقيم الخطوات وكتابة النصوص على الشاشة أثناء التسجيل.

### وضوح الصورة

- تُسجَّل الشاشة بلا فقد، بحجمها الحقيقي وحتى 60 إطارًا في الثانية.
- يحتفظ فيديو MP4 بلون كل بكسل في الشاشة، فتبقى النصوص الصغيرة والخطوط الملونة الرفيعة واضحة.
- يُصنع فيديو MP4 تلقائيًا بعد الإيقاف، بمقاس الشاشة أو 1080p أو 720p.
- إذا انقطعت الكهرباء أو توقف البرنامج فجأة، يظل التسجيل قابلًا للفتح.

### التحرير

- القص والتقسيم وحذف فترات الصمت، دون أي تغيير في التسجيل الأصلي.
- تعديل الإطار والتكبير والمؤشر بعد التسجيل.
- إضافة أسهم وإطارات وإضاءة منطقة ونصوص وأرقام خطوات وتمويه وتجميد للصورة ومقدمة وخاتمة.
- ترجمة مكتوبة عربية أو إنجليزية تُصنع على جهازك. يُنزَّل نموذج التعرف على الكلام مرة واحدة، ولا يُرسَل صوتك إلى أي مكان.
- تعليق صوتي وموسيقى، مع تقليل الضوضاء وضبط مستوى الصوت.

واجهة البرنامج بالعربية والإنجليزية، ويعمل على ويندوز 10 و11 بنظام 64 بت. الشرح الكامل في [README-ar.txt](README-ar.txt).

### الحقوق

جميع الحقوق محفوظة © 2026 Mahmoud Mahdi. الكود منشور للاطلاع فقط، والتفاصيل في [LICENSE.txt](LICENSE.txt).

</div>
