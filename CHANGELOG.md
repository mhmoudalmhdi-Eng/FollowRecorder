# Changelog

## 4.0.0 — in progress (branch `dev/4.0.0`)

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

### Fixed
- HEVC videos decoded as 1920×1088 were shown squashed with black lines (the
  reader ignored the decoder's display aperture). Export from a 4:4:4 master
  went from 12.4 dB to the format's ceiling.

### Measured (i7-13650HX, Intel UHD, 1080p screen)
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
