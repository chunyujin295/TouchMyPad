Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"

!define APP_EXE "..\publish\installer-payload\TouchMyPad.exe"
!define APP_ICON "..\assets\touchmypad.ico"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\TouchMyPad"
!define STARTUP_KEY "Software\Microsoft\Windows\CurrentVersion\Run"

!getdllversion "${APP_EXE}" Version_
!define APP_VERSION "${Version_1}.${Version_2}.${Version_3}"

Name "TouchMyPad"
OutFile "..\publish\TouchMyPad-${APP_VERSION}-win-x64-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\TouchMyPad"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"

VIProductVersion "${APP_VERSION}.${Version_4}"
VIAddVersionKey "ProductName" "TouchMyPad"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "FileVersion" "${APP_VERSION}.${Version_4}"
VIAddVersionKey "FileDescription" "TouchMyPad Setup"

!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_FINISHPAGE_RUN "$INSTDIR\TouchMyPad.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

LangString ArchitectureError ${LANG_SIMPCHINESE} "此安装包需要 64 位 Windows。"
LangString ArchitectureError ${LANG_ENGLISH} "This installer requires 64-bit Windows."
LangString InstallationError ${LANG_SIMPCHINESE} "无法完成安装。如果 TouchMyPad 正在运行，请从托盘退出后重试。"
LangString InstallationError ${LANG_ENGLISH} "Installation failed. If TouchMyPad is running, exit it from the tray and retry."
LangString UninstallationError ${LANG_SIMPCHINESE} "无法移除 TouchMyPad.exe。请从托盘退出 TouchMyPad 后重试。"
LangString UninstallationError ${LANG_ENGLISH} "Could not remove TouchMyPad.exe. Exit TouchMyPad from the tray and retry."

Function .onInit
    ${IfNot} ${RunningX64}
        MessageBox MB_ICONSTOP|MB_OK "$(ArchitectureError)" /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}
    SetShellVarContext current
    SetRegView 64
FunctionEnd

Section "TouchMyPad" AppSection
    SetOutPath "$INSTDIR"
    ClearErrors
    File "${APP_EXE}"
    IfErrors install_failed
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut /NoWorkingDir "$SMPROGRAMS\TouchMyPad.lnk" "$INSTDIR\TouchMyPad.exe"
    IfErrors install_failed

    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "TouchMyPad"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\TouchMyPad.exe,0"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
    SectionGetSize ${AppSection} $0
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
    IfErrors install_failed install_done

    install_failed:
        MessageBox MB_ICONSTOP|MB_OK "$(InstallationError)" /SD IDOK
        SetErrorLevel 1
        Abort
    install_done:
SectionEnd

Function un.onInit
    SetShellVarContext current
    SetRegView 64
FunctionEnd

Section "Uninstall"
    SetOutPath "$TEMP"
    ClearErrors
    Delete "$INSTDIR\TouchMyPad.exe"
    ${If} ${Errors}
        MessageBox MB_ICONSTOP|MB_OK "$(UninstallationError)" /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}

    ReadRegStr $0 HKCU "${STARTUP_KEY}" "TouchMyPad"
    ${If} $0 == '"$INSTDIR\TouchMyPad.exe" --startup'
        DeleteRegValue HKCU "${STARTUP_KEY}" "TouchMyPad"
    ${EndIf}
    Delete "$SMPROGRAMS\TouchMyPad.lnk"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
SectionEnd
