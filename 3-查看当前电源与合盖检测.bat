@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0power-manager.ps1" -Action status
if /i not "%~1"=="--no-pause" pause
