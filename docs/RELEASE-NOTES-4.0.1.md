# Follow Recorder 4.0.1 — release notes

Files:
- `FollowRecorder-4.0.1-Setup.exe` installs for the current user (no administrator needed), over 4.0.0 or any 3.x in the same folder; recordings and settings stay.
- `FollowRecorder-4.0.1-Windows-x64.zip` is the portable copy: unzip anywhere and run `FollowRecorder.exe`.
- `FollowRecorder-4.0.1-source.zip` is the source (build with `build.ps1`, see BUILD.txt).
- `SHA256.txt` lists the checksums.

Needs Windows 10 (1903) or 11, 64-bit. .NET is included. Windows SmartScreen may warn because the files are not signed: More info, then Run anyway.

Everything in 4.0.0 (lossless screen recording, automatic MP4, new first screen) is included; see `RELEASE-NOTES-4.0.0.md` in the source.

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

