@echo off
setlocal
cd /d "%~dp0"
title MouseGhost - test run with logging

REM ---- use the installed copy (Program Files) if there is one; it is always in one-window mode ----
if exist "%ProgramFiles%\MouseGhost\MouseGhost.exe" (
  set "EXE=%ProgramFiles%\MouseGhost\MouseGhost.exe"
  set "ARGS=--log"
  echo Using the installed copy: %ProgramFiles%\MouseGhost\MouseGhost.exe
  goto asklabel
)

REM ---- find the exe ----
set "EXE="
if exist "publish-net48\MouseGhost.exe" set "EXE=publish-net48\MouseGhost.exe"
if exist "publish\MouseGhost.exe" (
  if defined EXE (
    echo Both builds were found:
    echo   1 = .NET Framework 4.8  ^(publish-net48^)
    echo   2 = .NET 10             ^(publish^)
    choice /c 12 /n /m "Which one do you want to test? "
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

REM ---- one-window mode? ----
echo.
set "ARGS=--log"
choice /c YN /n /m "Use ONE-WINDOW mode (--onewin)? [Y/N] "
if not errorlevel 2 set "ARGS=--log --onewin"

:asklabel
REM ---- label for this run ----
echo.
set "LABEL="
set /p "LABEL=Name for this run, e.g. net48-4000hz-onewin : "
if "%LABEL%"=="" set "LABEL=run"

REM ---- the app allows only one instance ----
:checkrunning
tasklist /fi "imagename eq MouseGhost.exe" 2>nul | find /i "MouseGhost.exe" >nul
if not errorlevel 1 (
  echo.
  echo MouseGhost is already running. Exit it from the tray icon, then press any key...
  pause >nul
  goto checkrunning
)

if exist "%APPDATA%\MouseGhost\log.csv" del /q "%APPDATA%\MouseGhost\log.csv"

echo.
echo Starting %EXE% with %ARGS%
echo Move the mouse continuously for 20-30 seconds ^(the log holds up to 3000 frames^).
echo Then exit the app from the tray icon and this window will continue.
start "" /wait "%EXE%" %ARGS%

if not exist "%APPDATA%\MouseGhost\log.csv" (
  echo.
  echo No log file was created.
  pause
  exit /b 1
)

if not exist logs mkdir logs
copy /y "%APPDATA%\MouseGhost\log.csv" "logs\log_%LABEL%.csv" >nul
echo.
echo Saved: logs\log_%LABEL%.csv
echo.

REM ---- quick summary ----
powershell -NoProfile -Command "$r = Import-Csv 'logs\log_%LABEL%.csv'; if ($r) { 'frames      : ' + @($r).Count; 'targetHz    : ' + $r[0].targetHz; 'monitor Hz  : ' + $r[0].monHz; 'avg c       : ' + [math]::Round(($r | Measure-Object c -Average).Average, 1); 'avg d       : ' + [math]::Round(($r | Measure-Object d -Average).Average, 1); 'avg frameMs : ' + [math]::Round(($r | Measure-Object frameMs -Average).Average, 2); 'max frameMs : ' + ($r | Measure-Object frameMs -Maximum).Maximum }"
echo.
echo c = ghosts planned per frame, d = ghosts actually moved after removing duplicates.
echo Now check GPU of dwm.exe in Task Manager for each run and compare.
pause
