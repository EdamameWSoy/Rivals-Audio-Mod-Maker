# Adds voice lines to sound_ids.json for every hero in bnk_map.json that has none yet,
# using the voice event .json files exported from the game.
$ErrorActionPreference = "Stop"
$Root    = Split-Path -Parent $MyInvocation.MyCommand.Path
$DbPath  = Join-Path $Root "sound_ids.json"
$Config  = Get-Content (Join-Path $Root "config.json") -Raw | ConvertFrom-Json
$BnkMap  = Get-Content (Join-Path $Root "bnk_map.json") -Raw | ConvertFrom-Json
$Db      = [IO.File]::ReadAllText($DbPath) | ConvertFrom-Json

# BnkSourceDir is ...\Content\WwiseAudio; the events are under ...\Content\Marvel\Wwise
$EventRoot = ""
if ($Config.BnkSourceDir) { $EventRoot = Join-Path (Split-Path $Config.BnkSourceDir) "Marvel\Wwise\Assets\WwiseEvents\Characters" }
if (-not $EventRoot -or -not (Test-Path $EventRoot)) {
    $exports = (Read-Host "Voice events not found. Paste the path of your FModel 'Exports\Marvel\Content' folder").Trim('"')
    $EventRoot = Join-Path $exports "Marvel\Wwise\Assets\WwiseEvents\Characters"
}
if (-not (Test-Path $EventRoot)) { throw "Voice events not found: $EventRoot" }

$added = 0
foreach ($prop in $BnkMap.PSObject.Properties) {
    $hero = $prop.Name
    if ($Db.PSObject.Properties[$hero]) { continue }
    $bnk = if ($prop.Value -is [string]) { $prop.Value } else { $prop.Value.BnkFile }
    if ($bnk -notmatch '^bnk_sfx_(\d{4})001\.bnk$') { continue }
    $id  = $Matches[1]
    $dir = Join-Path $EventRoot "$id\${id}001"
    if (-not (Test-Path $dir)) { Write-Host "$hero : no exported events, skipped" -ForegroundColor Yellow; continue }

    $lines = New-Object System.Collections.Generic.List[object]
    $seen  = @{}
    $bad   = 0
    foreach ($file in Get-ChildItem $dir -Recurse -Filter "vo_*.json" | Sort-Object Name) {
        try { $parsed = [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json } catch { $bad++; continue }
        $akEvent = @($parsed)[0]
        $english = $akEvent.EventCookedData.EventLanguageMap | Where-Object { $_.Key.LanguageName -eq "English(US)" }
        foreach ($media in $english.Value.Media) {
            if ($media.MediaPathName -notlike "Media/English(US)/*" -or $seen[$media.MediaPathName]) { continue }
            $seen[$media.MediaPathName] = $true
            # Events with several variations only give the longest length
            $secs = [math]::Round([double]$akEvent.MaximumDuration, 2).ToString([Globalization.CultureInfo]::InvariantCulture)
            $lines.Add([PSCustomObject]@{
                EventName = $akEvent.Name
                DebugName = $media.DebugName
                WemPath   = "Marvel/Content/WwiseAudio/" + $media.MediaPathName
                Duration  = "${secs}s"
            })
        }
    }
    if ($bad) { Write-Host "$hero : $bad files could not be read" -ForegroundColor Yellow }
    if ($lines.Count -eq 0) { Write-Host "$hero : no voice lines found" -ForegroundColor Yellow; continue }
    $Db | Add-Member -NotePropertyName $hero -NotePropertyValue $lines.ToArray()
    Write-Host "$hero : $($lines.Count) lines"
    $added++
}

# Add the Chinese and Japanese file of every English line. The same recording has the same DebugName.
Write-Host "Looking up other languages (this can take a few minutes)..."
$other = @{}
foreach ($file in Get-ChildItem $EventRoot -Recurse -Filter "vo_*.json") {
    try { $akEvent = @([IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json)[0] } catch { continue }
    $byLang = @{}
    foreach ($entry in $akEvent.EventCookedData.EventLanguageMap) { $byLang[$entry.Key.LanguageName] = $entry.Value.Media }
    foreach ($english in $byLang["English(US)"]) {
        $found = @{}
        foreach ($name in "Chinese(CN)", "Japanese(JP)") {
            $match = @($byLang[$name] | Where-Object { $_.DebugName -eq $english.DebugName })
            if ($match.Count -eq 1) { $found[$name] = "Marvel/Content/WwiseAudio/" + $match[0].MediaPathName }
        }
        $other["Marvel/Content/WwiseAudio/" + $english.MediaPathName] = $found
    }
}
$filled = 0
foreach ($hero in $Db.PSObject.Properties) {
    foreach ($line in $hero.Value) {
        $found = $other[$line.WemPath]
        if (-not $found) { continue }
        foreach ($name in $found.Keys) {
            if ($line.PSObject.Properties[$name]) { continue }
            $line | Add-Member -NotePropertyName $name -NotePropertyValue $found[$name]
            $filled++
        }
    }
}

if ($added -eq 0 -and $filled -eq 0) { Write-Host "Nothing new to add."; return }
Copy-Item $DbPath "$DbPath.bak" -Force
[IO.File]::WriteAllText($DbPath, ($Db | ConvertTo-Json -Depth 5 -Compress))
Write-Host "Added $added heroes and $filled other-language lines. The old list is saved as sound_ids.json.bak." -ForegroundColor Green
