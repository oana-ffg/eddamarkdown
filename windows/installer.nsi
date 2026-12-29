; Installs EddaMarkdown for the current user. It asks nothing, and the app runs it with /S to update itself.
; Usage: makensis -DVERSION=1.2.3 -DSOURCE=<folder with the app> -DOUTPUT=<setup.exe> installer.nsi
Unicode true
SetCompressor /SOLID lzma
ManifestDPIAware true
RequestExecutionLevel user

!include LogicLib.nsh
!include FileFunc.nsh
!include WordFunc.nsh

!define APP "EddaMarkdown"
; Always this folder, because it is replaced as a whole.
!define FOLDER "$LOCALAPPDATA\Programs\${APP}"
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"
; Where the app keeps the setups that it downloads.
!define DOWNLOADS "$LOCALAPPDATA\${APP} Updates"
!define RUN_ONCE "Software\Microsoft\Windows\CurrentVersion\RunOnce"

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

!macro FAIL MESSAGE
  MessageBox MB_OK|MB_ICONEXCLAMATION "${MESSAGE}" /SD IDOK
  SetErrorLevel 2
  Quit
!macroend

; Setups and uninstallers use the same folders, so only one may run. Windows releases the name when it ends.
!macro BE_ALONE
  ReadEnvStr $0 USERNAME
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Global\${APP}.Setup.$0") p .r0 ?e'
  Pop $1
  ${If} $0 = 0
  ${OrIf} $1 = 183 ; ERROR_ALREADY_EXISTS
    !insertmacro FAIL "EddaMarkdown is already being installed or removed."
  ${EndIf}
!macroend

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
      DeleteRegValue HKCU "${RUN_ONCE}" "${APP}"
      !insertmacro FAIL "The installed EddaMarkdown cannot be replaced or removed. Close it and try again."
    ${EndIf}
    Sleep 500
  ${Loop}
!macroend

Section
  !insertmacro BE_ALONE
  ${If} ${FileExists} "${FOLDER}.old\*.*"
  ${AndIfNot} ${FileExists} "${FOLDER}\*.*"
    ; An earlier setup was interrupted.
    WriteRegStr HKCU "${RUN_ONCE}" "${APP}" '"$EXEPATH" /S'
    ClearErrors
    Rename "${FOLDER}.old" "${FOLDER}"
    ${If} ${Errors}
      ; Also with /S, because the app cannot start and say so itself.
      MessageBox MB_OK|MB_ICONSTOP "EddaMarkdown is in ${FOLDER}.old and could not be put back. Restart Windows or run this setup again: $EXEPATH"
      SetErrorLevel 2
      Quit
    ${EndIf}
    DeleteRegValue HKCU "${RUN_ONCE}" "${APP}"
  ${EndIf}
  ${If} ${Silent}
  ${AndIf} ${FileExists} "${FOLDER}\${APP}.exe"
    ; An update that waited may be older than what was installed meanwhile.
    ClearErrors
    ${GetFileVersion} "${FOLDER}\${APP}.exe" $0
    ${If} ${Errors}
      !insertmacro FAIL "The version of the installed EddaMarkdown could not be read."
    ${EndIf}
    ${VersionCompare} "$0" "${VERSION}" $1
    ${If} $1 = 1
      Quit
    ${EndIf}
  ${EndIf}

  ClearErrors
  RMDir /r "${FOLDER}.new"
  SetOutPath "${FOLDER}.new"
  File /r "${SOURCE}/*"
  WriteUninstaller "${FOLDER}.new\uninstall.exe"
  ${If} ${Errors}
    !insertmacro FAIL "The files of EddaMarkdown could not be written."
  ${EndIf}
  ; The current folder cannot be renamed.
  SetOutPath "$TEMP"

  ${If} ${FileExists} "${FOLDER}\*.*"
    ; If the computer stops while the folders change places, Windows starts this again.
    WriteRegStr HKCU "${RUN_ONCE}" "${APP}" '"$EXEPATH" /S'
    ${If} ${Errors}
      !insertmacro FAIL "Windows did not allow the installation."
    ${EndIf}
    !insertmacro MOVE_AWAY
  ${EndIf}
  ClearErrors
  Rename "${FOLDER}.new" "${FOLDER}"
  ${If} ${Errors}
    ClearErrors
    Rename "${FOLDER}.old" "${FOLDER}"
    ${IfNot} ${Errors}
      DeleteRegValue HKCU "${RUN_ONCE}" "${APP}"
    ${EndIf}
    !insertmacro FAIL "The new version of EddaMarkdown could not be put in place."
  ${EndIf}
  DeleteRegValue HKCU "${RUN_ONCE}" "${APP}"
  RMDir /r "${FOLDER}.old"

  ClearErrors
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
  ${If} ${Errors}
    !insertmacro FAIL "EddaMarkdown is installed, but not in the Start menu or the list of apps. Run this setup again."
  ${EndIf}
SectionEnd

Function .onInstSuccess
  ${IfNot} ${Silent}
    Exec '"${FOLDER}\${APP}.exe"'
  ${EndIf}
FunctionEnd

; Notes and settings stay.
Section Uninstall
  !insertmacro BE_ALONE
  SetOutPath "$TEMP"
  !insertmacro MOVE_AWAY
  DeleteRegValue HKCU "${RUN_ONCE}" "${APP}"
  ClearErrors
  RMDir /r "${DOWNLOADS}"
  Delete "$SMPROGRAMS\${APP}.lnk"
  DeleteRegKey HKCU "${UNINSTALL}"
  RMDir /r "${FOLDER}.old"
  ${If} ${Errors}
    !insertmacro FAIL "EddaMarkdown is removed, except for some files next to ${FOLDER} or in the Start menu."
  ${EndIf}
SectionEnd
