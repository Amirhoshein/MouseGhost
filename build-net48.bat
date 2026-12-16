@echo off
setlocal
cd /d "%~dp0"
title Build MouseGhost (.NET Framework 4.8)

where dotnet >nul 2>nul
if errorlevel 1 (
  echo ERROR: "dotnet" was not found. Install the .NET SDK from https://dotnet.microsoft.com/download
  pause
  exit /b 1
)

set "DEVPACK=%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\mscorlib.dll"
if exist "%DEVPACK%" goto devpack_ok

if exist "%~dp0redist\NDP48-DevPack-ENU.exe" (
  echo Installing .NET Framework 4.8 Developer Pack from redist folder ^(approve the UAC prompt^)...
  powershell -NoProfile -Command "Start-Process -FilePath '%~dp0redist\NDP48-DevPack-ENU.exe' -ArgumentList '/q /norestart' -Verb RunAs -Wait"
  if not exist "%DEVPACK%" (
    echo.
    echo ERROR: Developer Pack installation failed or was cancelled.
    pause
    exit /b 1
  )
  echo Developer Pack installed.
) else (
  echo WARNING: Developer Pack not found in redist folder. Trying NuGet download ^(needs internet^)...
)
:devpack_ok

echo Cleaning old build files...
if exist bin rmdir /s /q bin
if exist obj rmdir /s /q obj
if exist publish-net48 rmdir /s /q publish-net48

echo Restoring packages for .NET Framework 4.8...
dotnet restore MouseGhost.csproj -p:TargetFramework=net48
if errorlevel 1 (
  echo.
  echo RESTORE FAILED. Scroll up to see the first "error" line.
  pause
  exit /b 1
)

echo Building for .NET Framework 4.8...
dotnet build MouseGhost.csproj -c Release -p:TargetFramework=net48 --no-restore -o publish-net48
if errorlevel 1 (
  echo.
  echo BUILD FAILED. Scroll up to see the first "error" line.
  pause
  exit /b 1
)

echo.
echo Done: publish-net48\MouseGhost.exe
echo Keep MouseGhost.exe.config next to the exe.
pause
