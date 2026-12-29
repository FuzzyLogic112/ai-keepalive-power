@echo off
setlocal

set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo [ERROR] Built-in .NET Framework 4.x compiler csc.exe not found.
    exit /b 1
)

set "ICON_ARG="
if exist "%~dp0assets\app.ico" set ICON_ARG=/win32icon:"%~dp0assets\app.ico"

"%CSC%" /nologo /target:winexe /optimize+ /utf8output %ICON_ARG% ^
  /out:"%~dp0AIKeepAliveTray.exe" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Management.dll ^
  "%~dp0src\AIKeepAliveTray.cs"

if errorlevel 1 (
    echo [ERROR] Compilation failed.
    exit /b 1
)

echo [OK] Built: "%~dp0AIKeepAliveTray.exe"
endlocal
