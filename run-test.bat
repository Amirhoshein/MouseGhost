@echo off
setlocal
cd /d "%~dp0"
title MouseGhost - GPU test variants

REM ---- find an exe: local builds first, installed copy last ----
set "EXE="
if exist "publish\MouseGhost.exe" set "EXE=publish\MouseGhost.exe"
if not defined EXE if exist "publish-normal\MouseGhost.exe" set "EXE=publish-normal\MouseGhost.exe"
if not defined EXE if exist "publish-net48\MouseGhost.exe" set "EXE=publish-net48\MouseGhost.exe"
if not defined EXE if exist "%ProgramFiles%\MouseGhost\MouseGhost.exe" set "EXE=%ProgramFiles%\MouseGhost\MouseGhost.exe"
if not defined EXE (
  echo ERROR: MouseGhost.exe was not found. Build it first ^(b2uild.bat or build-installer.bat^).
  pause
  exit /b 1
)

echo Using: %EXE%
echo.
echo Which variant?
echo   0 = normal one-window mode ^(for comparison^)
echo   1 = MINIMAL: a 1x1 almost-invisible window that moves every frame ^(nothing else^)
echo   2 = MOVE-ONLY: when the picture is identical to the last frame, only move the window ^(no new bitmap^)
echo   3 = HALF RATE: update only every 2nd frame ^(lower quality, just to see how cost scales^)
echo   4 = NO Z-ORDER FIGHTING: never re-raise the window above others
echo   5 = PLAIN WINDOW: a red 24x24 square ^(NOT a layered window^) moved every frame, 40 px from the mouse
echo   6 = STATIC LAYERED: layered window whose picture is set once, then only moved every frame
choice /c 0123456 /n /m "Choose 0-6: "
set "V=%errorlevel%"
set /a V=%V%-1
set "ARGS=--onewin"
if not "%V%"=="0" set "ARGS=--onewin --t%V%"

:checkrunning
tasklist /fi "imagename eq MouseGhost.exe" 2>nul | find /i "MouseGhost.exe" >nul
if not errorlevel 1 (
  echo.
  echo MouseGhost is already running. Exit it from the tray icon, then press any key...
  pause >nul
  goto checkrunning
)

echo.
echo Starting: %EXE% %ARGS%
echo Check the tray menu: the "Mode" line shows the test number.
echo Set the same rate/IBRS as in your other runs, then run measure-gpu.bat.
start "" "%EXE%" %ARGS%
