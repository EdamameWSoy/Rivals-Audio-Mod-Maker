# Audio Mod Maker

Make ability SFX and voice line mods for Marvel Rivals. You can also play and export the game's audio.

Unofficial fan tool, not affiliated with NetEase or Marvel. Mods are against Marvel Rivals' Terms of Use, so use them at your own risk.

## Build from source

Needs Windows with .NET Framework 4 (included in Windows 10 and 11). No other SDK is needed.

1. Run `files\BuildApp.bat`. This creates `AudioModMaker.exe` in the top folder.
2. To make a single-exe release instead, run `files\MakeRelease.bat`. The zip appears in the top folder.

## Tools you need (not included)

- [Audiokinetic Wwise](https://www.audiokinetic.com), with Windows platform support
- [ffmpeg](https://ffmpeg.org) (`winget install Gyan.FFmpeg`)
- [vgmstream-cli](https://vgmstream.org), for previews and exporting
- [retoc-rivals-cli and repak-gui](https://github.com/natimerry/repak-rivals/releases), to extract game audio and pack mods

## Use

1. Run `AudioModMaker.exe`, open **Settings**, set your tool paths and game Paks folder, then **Save**.
2. Click **Extract game audio**.
3. Pick **Ability SFX** or **Voice lines**, then a hero.
4. Drag your audio file onto a track.
5. Name the mod, click **Build mod**, and drag the folder it makes into repak-gui.

Voice lines are English (US) only. `UpdateVoicelines.bat` adds lines for new heroes from FModel `.json` exports.

## License

The code is under the MIT License (see `LICENSE`). The license does not cover Marvel Rivals content or the names in the data files, which belong to their owners. Do not commit extracted game audio.
