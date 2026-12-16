@echo off
setlocal
cd /d "%~dp0"
title Build MouseGhost (UIAccess)

where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: "dotnet" was not found. Install the .NET SDK from https://dotnet.microsoft.com/download
  pause
  exit /b 1
)

echo Which build do you want?
echo   1 = .NET 10             ^(needs the .NET 10 Desktop Runtime on the PC^)
echo   2 = .NET Framework 4.8  ^(needs the 4.8 Developer Pack to build^)
choice /c 12 /n /m "Choose 1 or 2: "
set "MODE=net10"
if errorlevel 2 set "MODE=net48"

if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if exist publish-uiaccess rmdir /s /q publish-uiaccess

if "%MODE%"=="net48" goto build48

dotnet publish MouseGhost.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:UIAccess=true -o publish-uiaccess
if errorlevel 1 goto fail
goto ok

:build48
dotnet restore MouseGhost.csproj -p:TargetFramework=net48 -p:UIAccess=true
if errorlevel 1 goto fail
dotnet build MouseGhost.csproj -c Release -p:TargetFramework=net48 -p:UIAccess=true --no-restore -o publish-uiaccess
if errorlevel 1 goto fail

:ok
echo.
echo Done: publish-uiaccess\MouseGhost.exe
echo This exe will NOT start by itself. Now run install-uiaccess.bat ^(it signs and installs it^).
pause
exit /b 0

:fail
echo.
echo BUILD FAILED. Scroll up to see the first "error" line.
pause
exit /b 1
