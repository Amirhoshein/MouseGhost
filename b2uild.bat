@echo off
setlocal
cd /d "%~dp0"
title Build MouseGhost (.NET 10)

where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: "dotnet" was not found. Install the .NET SDK from https://dotnet.microsoft.com/download
  pause
  exit /b 1
)

if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if exist publish rmdir /s /q publish

REM Small single-file exe, needs the .NET 10 Desktop Runtime on the target PC
dotnet publish MouseGhost.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
if errorlevel 1 (
  echo.
  echo BUILD FAILED. Scroll up to see the first "error" line.
  pause
  exit /b 1
)

echo.
echo Done: publish\MouseGhost.exe
pause
