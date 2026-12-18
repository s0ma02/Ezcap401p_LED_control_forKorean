@echo off
rem Builds ezcap401p.exe with the C# compiler that ships with .NET Framework 4 (no install needed).
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found: %CSC%
  pause
  exit /b 1
)
"%CSC%" -nologo -codepage:65001 -target:winexe -platform:x86 -optimize -win32icon:app.ico -r:System.Windows.Forms.dll -r:System.Drawing.dll -out:ezcap401p.exe ezcap401p.cs
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)
echo Built ezcap401p.exe
