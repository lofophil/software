@echo off
setlocal
set "app=%ProgramFiles%\SubtitleDisplay\SubtitleDisplay.exe"
if not exist "%app%" set "app=%ProgramFiles(x86)%\SubtitleDisplay\SubtitleDisplay.exe"
if not "%~1"=="" set "app=%~1"
if not exist "%app%" exit /b 1
echo Exit any running Subtitle Display from the tray before starting.
echo Exit from the tray after testing. Results in %%LocalAppData%%\SubtitleDisplay\timing.csv
start "" /wait "%app%" --timing
