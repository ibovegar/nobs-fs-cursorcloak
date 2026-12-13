; Nobs CursorCloak: Windows installer (NSIS 3, Unicode, per user, no admin rights).
;
; Installs, for the current user, the app (dist\app: "Nobs CursorCloak.exe", its .config and
; icon) in %LOCALAPPDATA%\Programs\Nobs CursorCloak, with Start menu and desktop shortcuts,
; optionally starts it with Windows, and registers an uninstaller under Settings > Apps.
; Nothing goes into MSFS: the in-sim page is part of Nobs SimTools (optional).
;
; Build with `pnpm installer` (scripts/build-installer.ts), which passes:
;   /DVERSION=x.y.z[-pre]  /DVERSION_NUMERIC=x.y.z  /DAPP_DIR=<dist\app>  /DOUT_FILE=<setup.exe>
;
; Command line (tests): /S silent, /APPDIR=<folder> a separate test install (own registry
; keys, no shortcuts, no Start with Windows; never touches the real install or the data folder).
; Same look as the other Nobs installers (Nobs SimTools, Nobs Comms).

Unicode true
ManifestDPIAware true
SetCompressor /SOLID lzma

!ifndef VERSION
  !error "Pass /DVERSION=x.y.z: build with `pnpm installer`."
!endif
!ifndef VERSION_NUMERIC
  !define VERSION_NUMERIC "${VERSION}"
!endif
!ifndef APP_DIR
  !error "Pass /DAPP_DIR=<path to dist\app>: build with `pnpm installer`."
!endif
!ifndef OUT_FILE
  !define OUT_FILE "nobs-fs-cursorcloak_${VERSION}_setup.exe"
!endif

!define PRODUCT_NAME "Nobs CursorCloak"
!define PUBLISHER "Nobs FS"
!define APP_EXE "Nobs CursorCloak.exe"
!define SIM_EXE "FlightSimulator2024.exe"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
; The VR layer's registration with OpenXR (the app writes it; the uninstaller removes it).
!define OPENXR_LAYERS_KEY "SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit"
!define LAYER_MANIFEST "nobs-cursorcloak-layer.json"
!define LAYER_DLL "nobs-cursorcloak-layer.dll"
!define UNINSTALL_KEY_REAL "Software\Microsoft\Windows\CurrentVersion\Uninstall\NobsCursorCloak"
!define UNINSTALL_KEY_TEST "Software\Microsoft\Windows\CurrentVersion\Uninstall\NobsCursorCloakTest"
!define TEST_MARKER "test-install.txt"
!define DEFAULT_APP_DIR "$LOCALAPPDATA\Programs\Nobs CursorCloak"
!define DATA_DIR "$LOCALAPPDATA\Nobs CursorCloak"

Name "${PRODUCT_NAME}"
OutFile "${OUT_FILE}"
RequestExecutionLevel user
InstallDir "${DEFAULT_APP_DIR}"
BrandingText "${PRODUCT_NAME} ${VERSION}"

VIProductVersion "${VERSION_NUMERIC}.0"
VIAddVersionKey "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "FileDescription" "${PRODUCT_NAME} installer"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "${PUBLISHER}"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

Var TestMode
Var UninstallKey

; ── Look & feel (same assets as the other Nobs installers) ─────────────────────
!define MUI_ICON "assets\icon.ico"
!define MUI_UNICON "assets\icon.ico"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_BITMAP "assets\header.bmp"
!define MUI_HEADERIMAGE_UNBITMAP "assets\header.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP "assets\sidebar.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "assets\sidebar.bmp"
!define MUI_ABORTWARNING

; ── Pages ──────────────────────────────────────────────────────────────────────
!define MUI_WELCOMEPAGE_TITLE "Install ${PRODUCT_NAME} ${VERSION}"
!define MUI_WELCOMEPAGE_TEXT "Keeps a motion rig's vibration from waking the mouse cursor in Microsoft Flight Simulator, so it stays out of your view in VR.$\r$\n$\r$\nSmall movements of the mouse are held back; move it on purpose and the cursor follows as usual. It runs in the tray and only filters while MSFS is the window in front.$\r$\n$\r$\nWith Nobs SimTools you can also tune it from inside the sim (optional)."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES

!define MUI_FINISHPAGE_TITLE "${PRODUCT_NAME} installed"
!define MUI_FINISHPAGE_TEXT "It runs in the tray (near the clock): click its icon to tune the deadzone.$\r$\n$\r$\nTip: start it, put your hands off the mouse with the rig running, and press Calibrate."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${PRODUCT_NAME} now"
; The "readme" checkbox, used for Start with Windows (checked).
!define MUI_FINISHPAGE_SHOWREADME ""
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Start ${PRODUCT_NAME} with Windows"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION EnableAutostart
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ── Shared by installer and uninstaller ────────────────────────────────────────
!macro SHARED_FUNCTIONS un
  ; In: $R0 = haystack, $R1 = needle.  Out: $R2 = "1" if found, else "0". Clobbers $R3–$R6.
  Function ${un}StrContains
    StrCpy $R2 "0"
    StrLen $R3 $R1
    StrLen $R4 $R0
    IntOp $R4 $R4 - $R3
    ${For} $R5 0 $R4
      StrCpy $R6 $R0 $R3 $R5
      ${If} $R6 == $R1
        StrCpy $R2 "1"
        ${ExitFor}
      ${EndIf}
    ${Next}
  FunctionEnd

  ; Its files are in use while it runs: ask the pilot to exit it from the tray (Retry / Cancel).
  Function ${un}AskToCloseApp
    ${Do}
      nsExec::ExecToStack 'tasklist /FI "IMAGENAME eq ${APP_EXE}" /NH'
      Pop $0
      Pop $R0
      StrCpy $R1 "${APP_EXE}"
      Call ${un}StrContains
      ${If} $R2 != "1"
        ${ExitDo}
      ${EndIf}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "${PRODUCT_NAME} is running.$\r$\n$\r$\nRight-click its tray icon and choose Exit, then click Retry." /SD IDCANCEL IDRETRY retry
      Quit
    retry:
    ${Loop}
    ; MSFS holds the VR layer's DLL while it runs.
    ${Do}
      nsExec::ExecToStack 'tasklist /FI "IMAGENAME eq ${SIM_EXE}" /NH'
      Pop $0
      Pop $R0
      StrCpy $R1 "${SIM_EXE}"
      Call ${un}StrContains
      ${If} $R2 != "1"
        ${ExitDo}
      ${EndIf}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Microsoft Flight Simulator is running, and it uses ${PRODUCT_NAME}'s VR layer.$\r$\n$\r$\nClose the sim, then click Retry." /SD IDCANCEL IDRETRY retrySim
      Quit
    retrySim:
    ${Loop}
  FunctionEnd
!macroend

!insertmacro SHARED_FUNCTIONS ""
!insertmacro SHARED_FUNCTIONS "un."

Function .onInit
  Call AskToCloseApp
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/APPDIR=" $1
  ${If} ${Errors}
  ${OrIf} $1 == ""
    StrCpy $TestMode "0"
    StrCpy $UninstallKey "${UNINSTALL_KEY_REAL}"
  ${Else}
    StrCpy $INSTDIR $1
    StrCpy $TestMode "1"
    StrCpy $UninstallKey "${UNINSTALL_KEY_TEST}"
  ${EndIf}
FunctionEnd

Function EnableAutostart
  ${If} $TestMode != "1"
    WriteRegStr HKCU "${RUN_KEY}" "${PRODUCT_NAME}" '"$INSTDIR\${APP_EXE}" --background'
  ${EndIf}
FunctionEnd

; ── Install ────────────────────────────────────────────────────────────────────
Section "Install"
  ; Every OpenXR app loads the VR layer (Pimax Home, for one), and a loaded DLL can't be
  ; overwritten, but it can be renamed: move it aside, so the new one can be written. The app
  ; holding it keeps its copy until it restarts; the next install deletes it (RMDir below).
  ${If} ${FileExists} "$INSTDIR\${LAYER_DLL}"
    Delete "$INSTDIR\${LAYER_DLL}"
    ${If} ${FileExists} "$INSTDIR\${LAYER_DLL}"
      GetTempFileName $0 "$INSTDIR"
      Delete $0
      Rename "$INSTDIR\${LAYER_DLL}" "$0"
    ${EndIf}
  ${EndIf}
  ; Replace the previous version completely (a file still in use stays). The settings (data
  ; folder) are kept.
  RMDir /r "$INSTDIR"
  SetOutPath "$INSTDIR"
  File /r "${APP_DIR}\*.*"
  WriteUninstaller "$INSTDIR\uninstall.exe"

  ${If} $TestMode == "1"
    FileOpen $0 "$INSTDIR\${TEST_MARKER}" w
    FileWrite $0 "A test install: its uninstaller leaves the real install alone."
    FileClose $0
  ${Else}
    CreateShortCut "$SMPROGRAMS\${PRODUCT_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\icon.ico" 0
    CreateShortCut "$DESKTOP\${PRODUCT_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\icon.ico" 0
    ; A silent install starts with Windows too (the finish page, where the pilot chooses, is skipped).
    ${If} ${Silent}
      Call EnableAutostart
    ${EndIf}
  ${EndIf}

  WriteRegStr HKCU "$UninstallKey" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr HKCU "$UninstallKey" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "$UninstallKey" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "$UninstallKey" "DisplayIcon" "$INSTDIR\icon.ico"
  WriteRegStr HKCU "$UninstallKey" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "$UninstallKey" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "$UninstallKey" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "$UninstallKey" "NoModify" 1
  WriteRegDWORD HKCU "$UninstallKey" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegDWORD HKCU "$UninstallKey" "EstimatedSize" $0

  ; The shortcuts keep the icon's path, and Windows caches icons by path: tell it they changed,
  ; or an update shows the old logo on the shortcuts and the taskbar (SHCNE_ASSOCCHANGED).
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

; ── Uninstall ──────────────────────────────────────────────────────────────────
Function un.onInit
  Call un.AskToCloseApp
  ${If} ${FileExists} "$INSTDIR\${TEST_MARKER}"
    StrCpy $TestMode "1"
    StrCpy $UninstallKey "${UNINSTALL_KEY_TEST}"
  ${Else}
    StrCpy $TestMode "0"
    StrCpy $UninstallKey "${UNINSTALL_KEY_REAL}"
  ${EndIf}
FunctionEnd

Section "Uninstall"
  ${If} $TestMode != "1"
    DeleteRegValue HKCU "${RUN_KEY}" "${PRODUCT_NAME}"
    DeleteRegValue HKCU "${OPENXR_LAYERS_KEY}" "$INSTDIR\${LAYER_MANIFEST}"
    Delete "$SMPROGRAMS\${PRODUCT_NAME}.lnk"
    Delete "$DESKTOP\${PRODUCT_NAME}.lnk"
  ${EndIf}

  RMDir /r "$INSTDIR"

  ; The settings and the small log. Asked; a silent uninstall keeps them.
  ${If} $TestMode != "1"
  ${AndIf} ${FileExists} "${DATA_DIR}\*.*"
    MessageBox MB_YESNO|MB_ICONQUESTION "Also delete your ${PRODUCT_NAME} settings?$\r$\n$\r$\n${DATA_DIR}$\r$\n$\r$\nKeep them (No) if you will install it again." /SD IDNO IDNO keep
    RMDir /r "${DATA_DIR}"
  keep:
  ${EndIf}

  DeleteRegKey HKCU "$UninstallKey"
SectionEnd
