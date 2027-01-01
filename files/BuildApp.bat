@echo off
cd /d "%~dp0"

rem The version number is set in version.txt next to the app
set "VER="
for /f "usebackq tokens=1" %%V in ("..\version.txt") do set "VER=%%V"
echo(%VER%|findstr /r /x "[0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*" >nul || (echo version.txt must contain a version like 1.2.3 & pause & exit /b 1)
set "VERCS=%TEMP%\AudioModMakerVersion.cs"
> "%VERCS%" echo [assembly: System.Reflection.AssemblyVersion("%VER%.0")]
powershell -NoProfile -Command "$ErrorActionPreference='Stop'; $p='..\README.txt'; if (Test-Path $p) { $p=(Resolve-Path $p).Path; $t=[IO.File]::ReadAllText($p); $n=[regex]::Replace($t,'\AAUDIO MOD MAKER [0-9.]+','AUDIO MOD MAKER %VER%'); if ($n -cne $t) { [IO.File]::WriteAllText($p,$n) } }" || (echo Could not set the version in the README. & pause & exit /b 1)

set ICON=
if exist icon.ico set ICON=/win32icon:icon.ico
echo Building the game file reader...
dotnet publish ..\BnkGet\BnkGet.csproj -c Release -o ..\Tools\BnkGet --nologo
if errorlevel 1 (echo Build failed: game file reader. & pause & exit /b 1)
set UPDATE=
if exist Update.cs set UPDATE=Update.cs
rem Developer extras, only where the release script is present (it isn't in the source zips)
set DEV=
if exist MakeRelease.ps1 set DEV=/define:DEV
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe %DEV% %ICON% /out:..\AudioModMaker.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll AudioModMaker.cs GameFiles.cs Theme.cs Extras.cs "%VERCS%" %UPDATE%
if errorlevel 1 (echo Build failed.) else (echo Built AudioModMaker.exe %VER%)
pause
