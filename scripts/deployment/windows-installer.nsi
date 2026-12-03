; SkyBattle 3D Windows x64 Installer (NSIS 3+)
; Built cross-platform on macOS via Homebrew `makensis`.
;
; Required defines passed via -D:
;   APP_VERSION  - Release version string (e.g. 1.2.0)
;   SOURCE_DIR   - Directory containing SkyBattle3D.exe, SkyBattle3D.pck, data_*, updater/
;   ICON_FILE    - Path to app_icon.ico
;   OUT_FILE     - Output path for SkyBattle3D-<version>-windows-x64-Setup.exe

Unicode True
!include "MUI2.nsh"
!include "FileFunc.nsh"

!define APP_NAME "SkyBattle 3D"
!define APP_PUBLISHER "JieXiangTech"
!define APP_EXE "SkyBattle3D.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\SkyBattle3D"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "${OUT_FILE}"
; Install inside %LocalAppData%\SkyBattle3D\SkyBattle3D so the in-game auto-updater
; can atomically swap the install directory without requiring UAC admin privileges.
InstallDir "$LOCALAPPDATA\SkyBattle3D\SkyBattle3D"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUnInstDetails show

; Modern UI configuration
!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APP_NAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Section "Install" SecInstall
    SetOutPath "$INSTDIR"

    ; Copy full Windows client directory (exe, pck, .NET data folder, updater, install marker)
    File /r "${SOURCE_DIR}\*.*"

    ; Create uninstaller
    WriteUninstaller "$INSTDIR\Uninstall.exe"

    ; Create Desktop shortcut with embedded game icon
    SetOutPath "$INSTDIR"
    CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0

    ; Create Start Menu shortcuts
    CreateDirectory "$SMPROGRAMS\${APP_NAME}"
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Uninstall.exe" 0

    ; Register in Windows Apps & Features (per-user HKCU)
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${APP_NAME}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "${APP_PUBLISHER}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE},0"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1

    ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
    IntFmt $0 "0x%08X" $0
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" "$0"
SectionEnd

Section "Uninstall"
    ; Remove shortcuts
    Delete "$DESKTOP\${APP_NAME}.lnk"
    RMDir /r "$SMPROGRAMS\${APP_NAME}"

    ; Remove installed files
    RMDir /r "$INSTDIR"

    ; Remove parent folder only if empty
    RMDir "$LOCALAPPDATA\SkyBattle3D"

    ; Remove Apps & Features entry
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
