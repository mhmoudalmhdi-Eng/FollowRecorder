; Installs for the current user, so no administrator password is needed.
#ifndef Version
  #define Version "4.1.0"
#endif
[Setup]
AppId={{6B0C7F0E-52B4-4C0B-9B7E-2F3C1D0A91E4}
AppName=Follow Recorder
AppVersion={#Version}
AppVerName=Follow Recorder {#Version}
AppPublisher=Follow Recorder
VersionInfoVersion={#Version}
VersionInfoProductName=Follow Recorder
VersionInfoDescription=Follow Recorder {#Version} Setup
VersionInfoProductVersion={#Version}
UninstallDisplayName=Follow Recorder
DefaultDirName={localappdata}\Programs\Follow Recorder
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.18362
OutputDir=dist
OutputBaseFilename=FollowRecorder-{#Version}-Setup
SetupIconFile=src\FollowRecorder\app.ico
UninstallDisplayIcon={app}\FollowRecorder.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"
; 4.0 installs over 3.x in the same folder (same AppId), so recordings and settings stay.
Name: "cleanold"; Description: "Remove old 3.x shortcuts / إزالة اختصارات 3.x القديمة"

[InstallDelete]
Type: files; Name: "{autodesktop}\Follow Recorder 3.2.*.lnk"; Tasks: cleanold
Type: files; Name: "{autoprograms}\Follow Recorder 3.2.*.lnk"; Tasks: cleanold
Type: files; Name: "{autodesktop}\Follow Recorder 3.3.*.lnk"; Tasks: cleanold
Type: files; Name: "{autoprograms}\Follow Recorder 3.3.*.lnk"; Tasks: cleanold
Type: files; Name: "{autodesktop}\Follow Recorder 3.4.*.lnk"; Tasks: cleanold
Type: files; Name: "{autoprograms}\Follow Recorder 3.4.*.lnk"; Tasks: cleanold
Type: files; Name: "{autodesktop}\Follow Recorder 3.5.*.lnk"; Tasks: cleanold
Type: files; Name: "{autoprograms}\Follow Recorder 3.5.*.lnk"; Tasks: cleanold

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Follow Recorder"; Filename: "{app}\FollowRecorder.exe"
Name: "{autodesktop}\Follow Recorder"; Filename: "{app}\FollowRecorder.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FollowRecorder.exe"; Description: "{cm:LaunchProgram,Follow Recorder}"; Flags: nowait postinstall skipifsilent
