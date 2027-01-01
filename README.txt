AUDIO MOD MAKER 1.2.6 - ability SFX and voice line mods for Marvel Rivals
Unofficial fan tool. Not affiliated with NetEase or Marvel.
Mods are against Marvel Rivals' Terms of Use. Use at your own risk.

WHAT YOU NEED (not included)
- Windows 10 or 11
- Microsoft .NET 10 Desktop Runtime, x64 (dotnet.microsoft.com/download/dotnet/10.0)
- ffmpeg (ffmpeg.org, or run: winget install Gyan.FFmpeg)

SETUP
1. Put AudioModMaker.exe in a normal folder you can write to. On first run it creates
   its "files" and "Tools" folders there.
2. Run AudioModMaker.exe. Open Settings, check the tool paths, set your game Paks folder
   (...\MarvelGame\Marvel\Content\Paks), then Save. The AES key is downloaded for you;
   "AES key (optional)" is only used if that download fails.

MAKING A MOD
1. Pick "Ability SFX" or "Voice lines", then a hero.
2. Double-click a track to hear it.
3. Drag your audio file onto a track, or use "Assign file...".
4. Name the mod, tick "Install to ~mods" if you like, and click "Build mod".

PROJECTS AND BULK ASSIGN
- Your replacements are saved in a project as you work. Use Menu to start, open or
  copy projects ("Save as").
- "Bulk assign..." (or dropping several files or a folder on the list) matches files
  to the tracks in the open list by ID, name or subtitle. You can check the matches first.

UPDATING AN OLD MOD
- Menu, "Import old mod..." copies the changed sounds from a mod's .pak into a new
  project. Check them under "Replaced", click "Build mod", and remove the old pak.

EXPORTING GAME AUDIO
Select tracks (Ctrl+A for all shown), choose a format, click "Export selected...".

NOTES
- Voice lines can be English, Chinese or Japanese. Pick the language you play with.
- Game updates can break mods. If a replaced sound is no longer in the game, Build mod
  lists it and asks before leaving it out.
- Voice lines for new heroes are read from the game. If that fails, UpdateVoicelines.bat
  can add them from FModel .json exports of the voice events, with "BnkSourceDir" in
  Settings set to the exported Content\WwiseAudio folder.
- Source code is in the separate source zip. files\BuildApp.bat in it rebuilds the app.
