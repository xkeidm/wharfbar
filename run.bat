@echo off
REM WharfBar launcher - builds, then starts a copy OUTSIDE the workspace.
REM
REM Two apps are staged, both outside the sandboxed workspace folder: WharfBar itself and the
REM vendored WharfBeing tracker under .\WharfBeing (the shell resolves it as a sibling of its own
REM exe, so the dev run matches the installed layout).
REM
REM A process started from a sandboxed workspace folder gets a low-integrity token even
REM when Explorer launches it: Windows then silently drops the taskbar hide and the AppBar
REM reservation, and settings cannot be written (startup warns and the run is not valid
REM manual QA). The same binary copied into %LOCALAPPDATA% starts at normal (medium)
REM integrity. See docs/04-gotchas.md.
REM
REM The app is detached from this console, so closing the window does NOT kill it and
REM leave the taskbar hidden. Quit via the tray menu or the top-bar menu.
setlocal
cd /d "%~dp0"

dotnet build "%~dp0WharfBar.sln" -v q
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)

set "SRC=%~dp0src\WharfBar\bin\Debug\net8.0-windows10.0.19041.0"
set "SRC_BEING=%~dp0src\WharfBeing\bin\Debug\net8.0-windows10.0.19041.0"
set "DST=%LOCALAPPDATA%\WharfBar\run"
if not exist "%SRC%\WharfBar.exe" (
  echo Executable not found:
  echo   %SRC%\WharfBar.exe
  pause
  exit /b 1
)
if not exist "%SRC_BEING%\WharfBeing.exe" (
  echo WharfBeing executable not found:
  echo   %SRC_BEING%\WharfBeing.exe
  pause
  exit /b 1
)

REM /MIR on WharfBar's output clears the old staging first (including a stale WharfBeing\ copy);
REM the tracker is then mirrored into the sibling folder the shell resolves.
robocopy "%SRC%" "%DST%" /MIR /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (
  echo Copy failed:
  echo   %SRC% --^> %DST%
  pause
  exit /b 1
)

robocopy "%SRC_BEING%" "%DST%\WharfBeing" /MIR /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (
  echo WharfBeing copy failed:
  echo   %SRC_BEING% --^> %DST%\WharfBeing
  pause
  exit /b 1
)

start "" "%DST%\WharfBar.exe"
