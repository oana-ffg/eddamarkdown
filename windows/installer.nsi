; Installs EddaMarkdown for the current user. It asks nothing, and the app runs it with /S to update itself.
; Usage: makensis -DVERSION=1.2.3 -DSOURCE=<folder with the app> -DOUTPUT=<setup.exe> installer.nsi
Unicode true
SetCompressor /SOLID lzma
ManifestDPIAware true
RequestExecutionLevel user

!define APP "EddaMarkdown"
; Always this folder, because it is replaced as a whole.
!define FOLDER "$LOCALAPPDATA\Programs\${APP}"
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"

Name "${APP}"
OutFile "${OUTPUT}"
Icon "..\assets\AppIcon.ico"
UninstallIcon "..\assets\AppIcon.ico"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "FileDescription" "${APP} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "MIT License"
ShowInstDetails nevershow
AutoCloseWindow true
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

; Moves the installed version away. That works only when nothing uses it, so the app has ended then.
!macro MOVE_AWAY
  RMDir /r "${FOLDER}.old"
  StrCpy $0 0
  ${Do}
    ClearErrors
    Rename "${FOLDER}" "${FOLDER}.old"
    ${IfNot} ${Errors}
      ${Break}
    ${EndIf}
    IntOp $0 $0 + 1
    ${If} $0 = 40
      RMDir /r "${FOLDER}.new"
      MessageBox MB_OK|MB_ICONEXCLAMATION "EddaMarkdown is still in use. Close it and try again." /SD IDOK
      SetErrorLevel 2
      Quit
    ${EndIf}
    Sleep 500
  ${Loop}
!macroend

!include LogicLib.nsh

Section
  RMDir /r "${FOLDER}.new"
  SetOutPath "${FOLDER}.new"
  File /r "${SOURCE}/*"
  WriteUninstaller "${FOLDER}.new\uninstall.exe"
  ; The current folder cannot be renamed.
  SetOutPath "$TEMP"

  ${If} ${FileExists} "${FOLDER}\*.*"
    !insertmacro MOVE_AWAY
  ${EndIf}
  ClearErrors
  Rename "${FOLDER}.new" "${FOLDER}"
  ${If} ${Errors}
    Rename "${FOLDER}.old" "${FOLDER}"
    MessageBox MB_OK|MB_ICONSTOP "The new version of EddaMarkdown could not be put in place." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  RMDir /r "${FOLDER}.old"

  CreateShortcut "$SMPROGRAMS\${APP}.lnk" "${FOLDER}\${APP}.exe"
  WriteRegStr HKCU "${UNINSTALL}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINSTALL}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL}" "DisplayIcon" "${FOLDER}\${APP}.exe"
  WriteRegStr HKCU "${UNINSTALL}" "Publisher" "EddaMarkdown contributors"
  WriteRegStr HKCU "${UNINSTALL}" "InstallLocation" "${FOLDER}"
  WriteRegStr HKCU "${UNINSTALL}" "UninstallString" '"${FOLDER}\uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL}" "QuietUninstallString" '"${FOLDER}\uninstall.exe" /S'
  SectionGetSize 0 $0
  WriteRegDWORD HKCU "${UNINSTALL}" "EstimatedSize" $0
  WriteRegDWORD HKCU "${UNINSTALL}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL}" "NoRepair" 1
SectionEnd

Function .onInstSuccess
  ${IfNot} ${Silent}
    Exec '"${FOLDER}\${APP}.exe"'
  ${EndIf}
FunctionEnd

; Notes and settings stay.
Section Uninstall
  SetOutPath "$TEMP"
  !insertmacro MOVE_AWAY
  RMDir /r "${FOLDER}.old"
  Delete "$SMPROGRAMS\${APP}.lnk"
  DeleteRegKey HKCU "${UNINSTALL}"
SectionEnd
