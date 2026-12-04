@echo off
rem Double-click to install LIMBOFILES for this Windows user (no administrator rights needed).
rem Add  -DesktopShortcut  after the .ps1 path below for a desktop icon too.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
echo.
pause
