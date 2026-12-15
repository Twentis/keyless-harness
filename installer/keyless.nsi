; Installer for keyless (Windows). Built by tools/KeylessHarness.Build ("exe") with NSIS:
;   makensis -DVERSION=x.y.z installer/keyless.nsi
; Installs for the current user only, no administrator rights needed.

Unicode true
; A 64-bit installer where this NSIS can make one (-DX64); the standard Windows NSIS makes a 32-bit one, which works too
!ifdef X64
  Target amd64-unicode
!endif
!ifndef VERSION
  !define VERSION "0.0.0"
!endif
!ifndef EXE_FILE
  !define EXE_FILE "..\dist\keyless.exe"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "../dist/keyless-setup.exe"
!endif
!define APP "keyless"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"

Name "${APP}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP}"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!define MUI_ICON "../assets/keyless.ico"
!define MUI_UNICON "../assets/keyless.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\keyless.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Start keyless"
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "FileDescription" "${APP} installer"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "MIT License"

Section "Install"
  ; a running copy cannot be replaced; /T also closes its window and its ngrok
  nsExec::Exec 'taskkill /F /T /IM keyless.exe'
  Pop $0
  Sleep 400

  SetOutPath "$INSTDIR"
  ; backslashes: on Windows, File does not find files given with forward slashes
  File /oname=keyless.exe "${EXE_FILE}"
  File "..\assets\keyless.ico"
  File "..\THIRD-PARTY-NOTICES.txt"
  WriteUninstaller "$INSTDIR\uninstall.exe"

  CreateShortcut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\keyless.exe" "" "$INSTDIR\keyless.ico"
  CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\keyless.exe" "" "$INSTDIR\keyless.ico"

  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\keyless.ico"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /F /T /IM keyless.exe'
  Pop $0
  Sleep 400
  Delete "$INSTDIR\keyless.exe"
  Delete "$INSTDIR\keyless.ico"
  Delete "$INSTDIR\THIRD-PARTY-NOTICES.txt"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APP}.lnk"
  Delete "$DESKTOP\${APP}.lnk"
  DeleteRegKey HKCU "${UNINST_KEY}"
  ; settings, chats and logs in %USERPROFILE%\.keyless are kept
SectionEnd
