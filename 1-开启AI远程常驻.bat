@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0power-manager.ps1" -Action enable
if /i not "%~1"=="--no-pause" pause
