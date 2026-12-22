# Changelog

## 4.1.0 — 2026-12-22

The screen as it is, with one Size list instead of four settings.

### Changed
- **The MP4 shows every screen pixel with its own colour.** MP4 video (4:2:0) stores one colour sample per
  2×2 video pixels, so at 1:1 red and blue lines, icons and ClearType text lost their colour while their
  brightness stayed sharp: hard edges, washed-out colour. Each screen pixel now covers 2×2 video pixels, copied
  and never resampled, in ordinary H.264 that plays everywhere. A 4:5 recording of a 1080p screen is
  1728×2160 instead of 864×1080; the whole screen is 3840×2160.
- **Best encoder tier always** (it was Balanced for most profiles).
- **Text stays sharp while the frame moves.** The frame moves in half-pixel steps on whole video pixels; before,
  text turned soft during a pan and sharp again after it.
- **One Size list instead of resolution, quality, codec and "lock 1:1 pixels"**: As on the screen (the default),
  1080p or 720p, in More options on the Record page. The automatic MP4 and the export window use it; quality is
  always the best and the codec H.264. Saved settings and presets move to the new look once; shape, frames per second, zoom and cursor stay.
  New profiles start at 60 fps. Small files for messaging: "Upload copy" in the Library, as before.
- An encoder that refuses the doubled size gets the screen's own size, so there is always a video.

### Fixed
- H.264 level is computed from the real size and rate (4K at 60 fps said 5.1, it needs 5.2).

### Measured (a real 1080p recording, 4:5, 60 fps)
- Picture 32.5 → 39.9 dB, strongly coloured pixels 21.1 → 29.2 dB through Windows' decoder. In the file itself a
  still picture is 55.6 dB: the rest is how a player interpolates colour.
- A 5:14 recording: 233 → 423 MB (5.9 → 10.8 Mbit/s), exported in 66 s instead of 42 s on the RTX 3050 (4× the pixels).

### Known
- Screens above about 2048 pixels in the recorded frame (for example a whole 1440p screen) stay 1:1: doubling
  would pass what H.264 hardware accepts.
- "Straight to MP4" mode (More options) still records at 1:1.

## 4.0.1 — 2026-12-22

### Changed
- **The editor has the look of the new first screen.** Glass cards on the same backdrop: a top bar
  with the video shape (all shapes, once; it was in the toolbar and again in the Frame tab) and
  Undo, Redo, Picture and Export; the preview in its own card with one line under it saying what
  the export will be (shape, length, cuts, zooms, captions, notes; "from the lossless recording"
  for 4.0 projects) and the Safe area and Whole screen switches; the tabs and their cards in one
  side card; a round Play button, the editing tools (Split, 2x speed, Blur, Delete) in one group,
  and the timeline in the bottom card. Tabs are more compact and scroll on short windows.
- Nothing the editor does changed: every tool, panel, shortcut and the timeline work as before,
  with old (`screen.mp4`) and new (`screen.frs`) projects.

## 4.0.0 — 2026-12-21

A new recording engine for projects, built the way professional screen recorders
(for example Camtasia) record: the exact screen, the cursor kept apart, a frame
only when something changed.

### New
- **Lossless screen master (`screen.frs`).** A project now records the exact
  pixels of the screen at its native size, 1:1, with no scaling and no colour
  loss (the MP4 4:2:0 path lost the colour of thin lines and ClearType text,
  measured 24.5 dB PSNR even uncompressed). Format: 64×64 tiles, only changed
  tiles stored (XOR against the previous picture, Brotli level 1), a key frame
  every 3 s, a CRC per record. See `src/FollowCore/ScreenMaster.cs`.
- **Variable frame rate up to 60 fps.** A frame is written only when the
  screen changed; a still screen costs nothing. Each frame carries the moment
  Windows presented it (DXGI `LastPresentTime`), not when the loop woke up.
- **No size limit in project mode.** The old 4096-pixel cap (an H.264 encoder
  limit) no longer applies to the recording; a 5120×1440 screen is kept whole.
- **Crash safe.** The master is append-only and readable at every moment; after
  a crash the project opens with everything up to the last second.

- **A finished MP4 after stopping, made from the lossless project.** Every recording is now a
  project; when it stops, the MP4 is exported in the background next to it (its frame shape,
  follow and zooms, the chosen size and frame rate), with progress, cancel and Play/Edit/Folder.
  A new recording pauses a running export. Video mode (MP4 straight away) is still in More options.
- **Export on the strongest graphics card.** On laptops the discrete GPU is used: a 30 s 60 fps
  recording exports in 9-11 s instead of 17-22 s, and H.264 quality rose from 24.4 to 25.2 dB.
- **New first screen.** A large live preview, one line saying what you get after stopping, and one
  control bar in three groups: what is recorded (follow the mouse with its shape, whole screen or a
  region, plus screen or program), inputs (microphone with level, PC sound, camera) and zoom on clicks
  (strength and duration), beside a large round Record button. "Room ahead" and "frame calmness"
  moved to More options; the old quality presets left the sidebar.
- **Library: one card per recording.** A project and the MP4 made from it share a card
  (badge "MP4 + project"): Play opens the MP4, the pen the project, delete moves both to the
  Recycle Bin. The sidebar count no longer counts that MP4 twice.
- The camera is encoded on its own thread in project mode, so it never delays the screen.
- Installer: product name and version in Setup.exe, old 3.x versioned shortcuts removed; installs
  over 3.x in the same folder, keeping recordings and settings. The build stops when app.manifest
  and the project version disagree, and signs with your own certificate when one is configured.
- The free-space estimate counts the lossless project; the version shown comes from the one
  `<Version>` in the project file (it said 3.5.0 by hand before).

### Fixed
- HEVC videos had no colour description inside the stream (Windows' HEVC encoders, Intel and
  NVIDIA, leave it out; only the MP4 box had it), so ffmpeg-based players and upload sites read
  them as BT.601: red darker, green lighter. The encoder is now asked for BT.709, and when FFmpeg
  is on the computer it writes it into the stream without re-encoding.
- Full Color 4:4:4 without FFmpeg fell back to HEVC that is not crash safe; it now falls back to
  H.264, written crash safe while recording.
- app.manifest still said 1.6.0.0.
- HEVC videos decoded as 1920×1088 were shown squashed with black lines (the
  reader ignored the decoder's display aperture). Export from a 4:4:4 master
  went from 12.4 dB to the format's ceiling.

### Known
- The editor keeps its 3.x look; everything in it works with old and new projects.
- The installer is not signed unless built with your own certificate (see BUILD.txt).
- The user guide PDF and the tutorial video were not remade for 4.0.

### Measured (i7-13650HX, Intel UHD + RTX 3050 Laptop, 1080p screen)
- Master round trip through the GPU: 0 pixels differ.
- Export from the master: H.264 24.4 dB (4:2:0 ceiling 24.5), HEVC 4:4:4 54.9 dB.
- Whole screen scrolling (every tile changes every frame): 60 fps kept at
  1080p, 56 at 1440p, 30 at 4K; ~450 MB per minute of such full motion at
  1080p. Ordinary screen work is a small fraction of that.
- Audio/picture offset unchanged from 3.5.0 video mode (the test rig's own
  output latency, ~95–105 ms, in both paths).

### Unchanged
- Video mode (finished MP4 straight away) records as in 3.5.0.
- The editor, export, captions and library work with both old (`screen.mp4`)
  and new (`screen.frs`) projects.

## 3.5.0
Baseline imported from `FollowRecorder-3.5.0-source.zip` (tag `v3.5.0`).
