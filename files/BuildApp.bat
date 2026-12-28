@echo off
cd /d "%~dp0"
set ICON=
if exist icon.ico set ICON=/win32icon:icon.ico
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe %ICON% /out:..\AudioModMaker.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll AudioModMaker.cs Theme.cs
if errorlevel 1 (echo Build failed.) else (echo Built AudioModMaker.exe)
pause
