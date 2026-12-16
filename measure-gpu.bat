@echo off
setlocal
cd /d "%~dp0"
title Measure GPU usage
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0measure-gpu.ps1" -Seconds 20
echo.
pause
