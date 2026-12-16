@echo off
setlocal
cd /d "%~dp0"

REM ---- 1) prefer the signed UIAccess install (ghosts above Task Manager) ----
if exist "%ProgramFiles%\MouseGhost\MouseGhost.exe" (
  set "EXE=%ProgramFiles%\MouseGhost\MouseGhost.exe"
  goto run
)

REM ---- 2) otherwise find a normal build next to this file ----
set "EXE="
if exist "publish-net48\MouseGhost.exe" set "EXE=publish-net48\MouseGhost.exe"
if exist "publish\MouseGhost.exe" (
  if defined EXE (
    echo Both builds were found:
    echo   1 = .NET Framework 4.8  ^(publish-net48^)
    echo   2 = .NET 10             ^(publish^)
    choice /c 12 /n /m "Which one do you want to run? "
    if errorlevel 2 set "EXE=publish\MouseGhost.exe"
  ) else (
    set "EXE=publish\MouseGhost.exe"
  )
)
if not defined EXE if exist "MouseGhost.exe" set "EXE=MouseGhost.exe"
if not defined EXE (
  echo ERROR: MouseGhost.exe was not found. Run build-net48.bat or b2uild.bat first.
  pause
  exit /b 1
)

:run
REM the app allows only one instance; exit it from the tray first if it is running
start "" "%EXE%" --onewin
