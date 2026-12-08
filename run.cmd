@echo off
rem Build and run ClassicDesk Clock (per-user .NET SDK) with diagnostic console output.
rem Usage: run.cmd [--layer desktop^|bottom^|topmost]
set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%DOTNET_ROOT%;%PATH%"
set DOTNET_NOLOGO=1
set "EXE=%~dp0src\ClassicDeskClock\bin\Release\net8.0-windows\ClassicDeskClock.exe"

echo [run] Stopping any running instance...
taskkill /im ClassicDeskClock.exe /f >nul 2>&1

echo [run] Building...
dotnet build "%~dp0src\ClassicDeskClock" -c Release -v q -nologo
if errorlevel 1 (
  echo [run] BUILD FAILED, see errors above.
  pause
  exit /b 1
)

echo [run] Starting: "%EXE%" --console %*
echo [run] Log file: %APPDATA%\ClassicDeskClock\log.txt
echo [run] Exit the clock from its tray/right-click menu; this window stays open.
"%EXE%" --console %*
echo.
echo [run] Clock process exited with code %errorlevel%.
pause
