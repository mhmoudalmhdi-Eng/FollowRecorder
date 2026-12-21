; Follow Recorder per-user installer (NSIS).
; Build: makensis -DVERSION=2.2.0 -DSRCDIR=/path/to/follow-recorder-v220 installer.nsi
; Each version installs side by side: its own folder, shortcuts and uninstall entry.

Unicode True
Target amd64-unicode
!include "MUI2.nsh"
!include "LogicLib.nsh"

!ifndef VERSION
  !error "Pass -DVERSION=x.y.z"
!endif
!ifndef SRCDIR
  !error "Pass -DSRCDIR=/path/to/version/folder"
!endif
!ifndef OUTFILE
  !error "Pass -DOUTFILE=/path/to/FollowRecorder-x.y.z-Setup.exe"
!endif

!define APPNAME "Follow Recorder ${VERSION}"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\FollowRecorder-${VERSION}"
!define APPKEY "Software\FollowRecorder-${VERSION}"

Name "${APPNAME}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\Follow Recorder ${VERSION}"
InstallDirRegKey HKCU "${APPKEY}" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 64
BrandingText "${APPNAME}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Follow Recorder"
VIAddVersionKey "FileDescription" "Follow Recorder ${VERSION} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "Follow Recorder"
VIAddVersionKey "LegalCopyright" "Follow Recorder"

!define MUI_ICON "${SRCDIR}/src/FollowRecorder/app.ico"
!define MUI_UNICON "${SRCDIR}/src/FollowRecorder/app.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\FollowRecorder.exe"
!define MUI_FINISHPAGE_RUN_TEXT "$(RunApp)"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "Arabic"
!insertmacro MUI_LANGUAGE "English"

LangString SecMain ${LANG_ARABIC} "البرنامج (مطلوب)"
LangString SecMain ${LANG_ENGLISH} "Program (required)"
LangString SecDesktop ${LANG_ARABIC} "اختصار على سطح المكتب"
LangString SecDesktop ${LANG_ENGLISH} "Desktop shortcut"
LangString RunApp ${LANG_ARABIC} "تشغيل Follow Recorder ${VERSION} الآن"
LangString RunApp ${LANG_ENGLISH} "Run Follow Recorder ${VERSION} now"

Function .onInit
  !insertmacro MUI_LANGDLL_DISPLAY
FunctionEnd

Section "$(SecMain)" SecMainId
  SectionIn RO
  SetOutPath "$INSTDIR"
  File /r "${SRCDIR}/publish/*.*"
  File "${SRCDIR}/README-ar.txt"
  File "${SRCDIR}/THIRD-PARTY-NOTICES.txt"

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${APPKEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTKEY}" "Publisher" "Follow Recorder"
  WriteRegStr HKCU "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegStr HKCU "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\FollowRecorder.exe"
  WriteRegDWORD HKCU "${UNINSTKEY}" "EstimatedSize" 169000
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTKEY}" "NoRepair" 1

  CreateDirectory "$SMPROGRAMS"
  CreateShortcut "$SMPROGRAMS\Follow Recorder ${VERSION}.lnk" "$INSTDIR\FollowRecorder.exe" "" "$INSTDIR\FollowRecorder.exe" 0
SectionEnd

Section "$(SecDesktop)" SecDesktopId
  CreateShortcut "$DESKTOP\Follow Recorder ${VERSION}.lnk" "$INSTDIR\FollowRecorder.exe" "" "$INSTDIR\FollowRecorder.exe" 0
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMainId} "$(SecMain)"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktopId} "$(SecDesktop)"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  Delete "$SMPROGRAMS\Follow Recorder ${VERSION}.lnk"
  Delete "$DESKTOP\Follow Recorder ${VERSION}.lnk"
  DeleteRegKey HKCU "${UNINSTKEY}"
  DeleteRegKey HKCU "${APPKEY}"
  ; Remove only this version's own install folder.
  ${If} $INSTDIR != ""
    RMDir /r "$INSTDIR"
  ${EndIf}
SectionEnd
