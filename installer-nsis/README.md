# Follow Recorder installer (NSIS)

Per-user Windows x64 installer, no administrator rights needed. Each version
installs side by side in its own folder, with its own Start-menu/desktop
shortcut and its own uninstall entry, so several versions can coexist for
comparison:

- Folder: `%LocalAppData%\Programs\Follow Recorder <version>`
- Shortcut: `Follow Recorder <version>`
- Uninstall entry: `Follow Recorder <version>` (HKCU)

The wizard offers Arabic and English, an optional desktop shortcut, and a
"run now" checkbox on the finish page. The payload is the version folder's
`publish/` output plus `README-ar.txt` and `THIRD-PARTY-NOTICES.txt`,
compressed with solid LZMA. The installer is not code-signed, so Windows
SmartScreen may warn on first run (More info → Run anyway).

## Rebuild

Requires NSIS 3.09+ with the amd64-unicode target (`sudo apt-get install nsis`
on Ubuntu; if apt is unavailable, download the `nsis` and `nsis-common` .deb
packages, extract both into one folder with `dpkg-deb -x`, and run
`NSISDIR=<extracted>/usr/share/nsis <extracted>/usr/bin/makensis`). From this folder:

```sh
makensis -DVERSION=2.2.0 -DSRCDIR=$HOME/workspace/follow-recorder-v220 \
  -DOUTFILE=$HOME/workspace/your_files/FollowRecorder-2.2.0-Setup.exe installer.nsi
makensis -DVERSION=2.3.0 -DSRCDIR=$HOME/workspace/follow-recorder-v230 \
  -DOUTFILE=$HOME/workspace/your_files/FollowRecorder-2.3.0-Setup.exe installer.nsi
makensis -DVERSION=2.4.0 -DSRCDIR=$HOME/workspace/follow-recorder-v240 \
  -DOUTFILE=$HOME/workspace/your_files/FollowRecorder-2.4.0-Setup.exe installer.nsi
```

For a future version, publish it first (`publish/` in its folder), then run
the same command with its version and folder.
