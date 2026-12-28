AUDIO MOD MAKER - ability SFX and voice line mods for Marvel Rivals
Unofficial fan tool. Not affiliated with NetEase or Marvel.
Mods are against Marvel Rivals' Terms of Use. Use at your own risk.

WHAT YOU NEED (not included)
- Windows 10 or 11
- Audiokinetic Wwise, installed with Windows platform support (audiokinetic.com)
- ffmpeg (ffmpeg.org, or run: winget install Gyan.FFmpeg)
- vgmstream-cli.exe, for previews and exporting (vgmstream.org)
- retoc-rivals-cli.exe, to extract game audio (github.com/natimerry/repak-rivals/releases)
- repak-gui.exe, to pack your mod (github.com/natimerry/repak-rivals/releases)

SETUP
1. Unzip to a normal folder you can write to, not Program Files.
2. Optional: make a "Tools" folder next to AudioModMaker.exe and put the tool .exe files in it.
3. Run AudioModMaker.exe. Open Settings, check the tool paths, set your game Paks folder
   (...\MarvelGame\Marvel\Content\Paks) and the current game AES key, then Save.
4. Click "Extract game audio". This can take a while and use a lot of disk space.

MAKING A MOD
1. Pick "Ability SFX" or "Voice lines", then a hero.
2. Double-click a track to hear it.
3. Drag your audio file onto a track, or use "Assign file...".
4. Name the mod and click "Build mod". Drag the folder it makes into repak-gui.

EXPORTING GAME AUDIO
Select tracks (Ctrl+A for all shown), choose a format, click "Export selected...".

NOTES
- Voice lines are English (US) only.
- Game updates can break mods or add lines this version doesn't list.
- UpdateVoicelines.bat adds voice lines for new heroes. It needs FModel .json exports of the
  voice events, with "BnkSourceDir" in Settings set to the exported Content\WwiseAudio folder.
- Source code is included in the "files" folder. files\BuildApp.bat rebuilds the app.
