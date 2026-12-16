@echo off
setlocal
cd /d "%~dp0"
title Build MouseGhost Setup

where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: "dotnet" was not found. Install the .NET SDK from https://dotnet.microsoft.com/download
  pause
  exit /b 1
)

echo Which app build should go inside the installer?
echo   1 = .NET 10             ^(the PC needs the .NET 10 Desktop Runtime^)
echo   2 = .NET Framework 4.8  ^(nothing extra on Windows 10/11; building needs the 4.8 Developer Pack^)
choice /c 12 /n /m "Choose 1 or 2: "
set "MODE=net10"
if errorlevel 2 set "MODE=net48"

if exist Installer\bin rmdir /s /q Installer\bin
if exist Installer\obj rmdir /s /q Installer\obj
if exist publish-uiaccess rmdir /s /q publish-uiaccess
if exist publish-normal rmdir /s /q publish-normal
if exist publish-setup rmdir /s /q publish-setup

echo.
echo [1/3] Building the normal app...
if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if "%MODE%"=="net48" goto normal48
dotnet publish MouseGhost.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-normal
if errorlevel 1 goto fail
goto normaldone
:normal48
dotnet restore MouseGhost.csproj -p:TargetFramework=net48
if errorlevel 1 goto fail
dotnet build MouseGhost.csproj -c Release -p:TargetFramework=net48 --no-restore -o publish-normal
if errorlevel 1 goto fail
:normaldone

echo.
echo [2/3] Building the UIAccess app...
if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if "%MODE%"=="net48" goto ui48
dotnet publish MouseGhost.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:UIAccess=true -o publish-uiaccess
if errorlevel 1 goto fail
goto uidone
:ui48
dotnet restore MouseGhost.csproj -p:TargetFramework=net48 -p:UIAccess=true
if errorlevel 1 goto fail
dotnet build MouseGhost.csproj -c Release -p:TargetFramework=net48 -p:UIAccess=true --no-restore -o publish-uiaccess
if errorlevel 1 goto fail
:uidone

echo.
echo [3/3] Building the installer...
dotnet build Installer\Installer.csproj -c Release -o publish-setup
if errorlevel 1 goto fail

echo.
echo Done: publish-setup\MouseGhost-Setup.exe
echo Copy that single file to any Windows 10/11 PC and run it.
pause
exit /b 0

:fail
echo.
echo BUILD FAILED. Scroll up to see the first "error" line.
pause
exit /b 1
