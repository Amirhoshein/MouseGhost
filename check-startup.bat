@echo off
setlocal
title Check Start with Windows

echo ===== Scheduled task "MouseGhost" =====
schtasks /Query /TN "MouseGhost" /V /FO LIST
if errorlevel 1 (
  echo.
  echo The task does not exist: Start with Windows is OFF. Turn it on from the tray icon menu.
)

echo.
echo ===== Last times the app started ^(from crash.log^) =====
powershell -NoProfile -Command "if (Test-Path \"$env:APPDATA\MouseGhost\crash.log\") { Select-String -Path \"$env:APPDATA\MouseGhost\crash.log\" -Pattern '\[start\]' | Select-Object -Last 6 | ForEach-Object { $_.Line } } else { 'crash.log not found' }"

echo.
echo Look at "Last Run Time" and "Last Result" above: Last Result 0 = the task started the app OK.
pause
