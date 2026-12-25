@echo off
rem Makes KioskLauncher.exe the Windows shell for the CURRENT user only (no desktop, no taskbar, no Start menu).
rem Run it while signed in as the kiosk user. Admin rights are not needed. Other users keep the normal desktop.
setlocal
set "EXE=%~dp0..\KioskLauncher.exe"
for %%I in ("%EXE%") do set "EXE=%%~fI"
if not exist "%EXE%" (
  echo KioskLauncher.exe was not found at "%EXE%".
  echo Keep this setup folder next to KioskLauncher.exe.
  pause
  exit /b 1
)

reg add "HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon" /v Shell /t REG_SZ /d "\"%EXE%\"" /f >nul || goto :fail

rem Lock down the Ctrl+Alt+Del screen and Task Manager for this user.
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableTaskMgr /t REG_DWORD /d 1 /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableLockWorkstation /t REG_DWORD /d 1 /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableChangePassword /t REG_DWORD /d 1 /f >nul

echo.
echo Done. Shell for user %USERNAME% is now:
echo   "%EXE%"
echo Sign out and sign in again as %USERNAME% to start the kiosk.
echo To undo, run restore-normal-shell.cmd as this user (Ctrl+Alt+Shift+F12 on the kiosk opens Explorer).
pause
exit /b 0

:fail
echo Could not write the registry value. Nothing was changed.
pause
exit /b 1
