# Follow Recorder 4.1.0 — release notes

Files:
- `FollowRecorder-4.1.0-Setup.exe` installs for the current user (no administrator needed), over 4.0.x or any 3.x in the same folder; recordings and settings stay.
- `FollowRecorder-4.1.0-Windows-x64.zip` is the portable copy: unzip anywhere and run `FollowRecorder.exe`.
- `FollowRecorder-4.1.0-source.zip` is the source (build with `build.ps1`, see BUILD.txt).
- `SHA256.txt` lists the checksums.

Needs Windows 10 (1903) or 11, 64-bit. .NET is included. Windows SmartScreen may warn because the files are not signed: More info, then Run anyway.

Everything in 4.0.0 and 4.0.1 is included; see their release notes in the source.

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
