# Builds a single-exe release and zips it.
# Only the files listed here are zipped, so game audio and personal settings stay out.
$ErrorActionPreference = "Stop"
$Src = Split-Path -Parent $MyInvocation.MyCommand.Path   # the files folder
$Pkg = Split-Path -Parent $Src
$Out = Join-Path $Pkg "release"
$Zip = Join-Path $Pkg "AudioModMaker.zip"
New-Item -ItemType Directory -Path "$Out\files" -Force | Out-Null

$top = "README.txt", "UpdateVoicelines.bat"
$inner = "AudioModMaker.cs", "Theme.cs", "BuildApp.bat", "bnk_map.json", "sound_ids.json", "skin_names.json", "UpdateVoicelines.ps1"
if (Test-Path "$Src\icon.ico") { $inner += "icon.ico" }
foreach ($f in $top) { Copy-Item (Join-Path $Pkg $f) $Out -Force }
foreach ($f in $inner) { Copy-Item (Join-Path $Src $f) "$Out\files" -Force }

$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$icon = @()
if ($inner -contains "icon.ico") { $icon = "/win32icon:$Out\files\icon.ico" }
# Files built into the exe; it writes them out on first run
$res = @($top | ForEach-Object { "/resource:$Out\$_,$_" }) + @($inner | ForEach-Object { "/resource:$Out\files\$_,files/$_" })
& $csc /nologo /target:winexe $icon $res "/out:$Out\AudioModMaker.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll "$Out\files\AudioModMaker.cs" "$Out\files\Theme.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed, no zip was made." }

$db = [IO.File]::ReadAllText("$Out\files\sound_ids.json")
if ($db -notmatch '"Dracula"') { Write-Host "Warning: newer heroes have no voice lines. Run UpdateVoicelines.bat first, then run this again." -ForegroundColor Yellow }

# The download is just the exe
Compress-Archive -Path "$Out\AudioModMaker.exe" -DestinationPath $Zip -Force
Write-Host "Ready to upload: $Zip" -ForegroundColor Green
