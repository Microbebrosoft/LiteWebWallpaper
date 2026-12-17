Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!ifndef APP_VERSION
  !error "Use scripts/Release.ps1 to set APP_VERSION from the project."
!endif
!ifndef PUBLISH_DIR
  !define PUBLISH_DIR "..\dist\portable"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "..\dist\LiteWebWallpaper-Setup-win-x64.exe"
!endif
Name "LiteWebWallpaper ${APP_VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\LiteWebWallpaper"
RequestExecutionLevel user
SetCompressor /SOLID lzma
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Нужна 64-разрядная Windows."
    Abort
  ${EndIf}
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\LiteWebWallpaper_SingleInstance_v1") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "Закройте LiteWebWallpaper через значок в трее перед установкой."
    Abort
  ${EndIf}
FunctionEnd
Section "LiteWebWallpaper"
  SetOutPath "$INSTDIR"
  File /r "${PUBLISH_DIR}\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateDirectory "$SMPROGRAMS\LiteWebWallpaper"
  CreateShortcut "$SMPROGRAMS\LiteWebWallpaper\LiteWebWallpaper.lnk" "$INSTDIR\LiteWebWallpaper.exe"
  CreateShortcut "$SMPROGRAMS\LiteWebWallpaper\Удалить.lnk" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteWebWallpaper" "DisplayName" "LiteWebWallpaper"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteWebWallpaper" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteWebWallpaper" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteWebWallpaper" "NoModify" 1
SectionEnd
Function un.onInit
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\LiteWebWallpaper_SingleInstance_v1") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONSTOP "Сначала закройте LiteWebWallpaper."
    Abort
  ${EndIf}
FunctionEnd
Section "Uninstall"
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "LiteWebWallpaper"
  ${If} $0 == '"$INSTDIR\LiteWebWallpaper.exe"'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "LiteWebWallpaper"
  ${EndIf}
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\LiteWebWallpaper"
  RMDir /r "$SMPROGRAMS\LiteWebWallpaper"
  ; Delete only build files listed at packaging time; keep user config, data and imported wallpapers.
  !include "payload-uninstall.nsh"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
