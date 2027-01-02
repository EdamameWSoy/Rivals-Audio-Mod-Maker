# Audio Mod Maker

Make audio mods for marvel rivals super easily! Drag and drop support, Batch import and file detection, pak file to project conversion, and more!

https://discord.gg/AEGtSHVug

## Features

- Support for all in-game audio files including streamed assets
- Hero and skin selection for voice lines and skin sfx
- English, Chinese and Japanese voice lines
- Filter tracks by name or length (`>10`, `5-15` seconds)
- Play the original or your replacement, or autoplay through tracks
- Drag and drop or pick WAV, MP3, OGG, M4A or FLAC files
- Adjust the volume of your replacements in Settings
- Export original audio as WAV, MP3, OGG, FLAC or M4A
- Build a mod and optionally install it straight to `~mods`
- Reads audio directly from the game files, so no extraction step is needed
- Auto updater (Only in GitHub version)
- Audio trimmer
- Dynamic volume matcher
- Project saving and importing
- Favorite audios
- Themes

## Requirements

- Windows 10 or 11
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Repak-gui](https://github.com/natimerry/repak-rivals) (optional, for use when normal methods don't work)
- 

## Use

1. Download the exe from [releases](https://github.com/EdamameWSoy/Rivals-Audio-Mod-Maker/releases) and put it in its own folder.
2. Run `AudioModMaker.exe` and open **Settings**. Click **Auto-detect**, check the game Paks folder and AES key, then **Save**.
3. Pick **Ability SFX** or **Voice lines**, **In game** or **Lobby**, then a hero.
4. Select a track, then drag your audio file onto it or click **Assign file...**.
5. Enter a mod name, tick **Install to ~mods** if you want, and click **Build mod**.

If the app can't pack the mod itself, it creates a folder for you to drag into repak-gui.

`UpdateVoicelines.bat` adds lines for new heroes from FModel `.json` exports.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and .NET Framework 4 (included in Windows).

1.Download the latest 
2. Run `files\BuildApp.bat`. This creates `AudioModMaker.exe` in the top folder.
3. Put these tools in a `Tools` folder next to the app:
   - [ffmpeg](https://ffmpeg.org)
   - [vgmstream-cli](https://vgmstream.org)
   - [XzoundWave](https://github.com/X-zant/XzoundWave-Rivals-Sound-Toolkit/)
   - [repak](https://github.com/natimerry/repak-rivals/releases): `repak.exe` in `Tools\repak-direct`, or use repak-gui instead

To make single-exe releases, run `files\MakeRelease.bat`. The GitHub and Nexus editions appear in the `release` folder, with the contents of `Tools` built into each exe.

## Running on Linux (Fedora / Steam Deck)

While **Audio Mod Maker** is built for Windows, it runs on Linux via **Bottles** (Wine):

1. **Install Bottles & Flatseal:** Install both **Bottles** and **Flatseal** from your distro's software store (Flathub).
2. **Download .NET 10:** Download the **Windows x64 .NET 10.0 Desktop Runtime** installer (`.exe`) from [Microsoft's .NET 10 download page](https://microsoft.com).
3. **Create a Bottle:** Open **Bottles**, create a new bottle using the **Application** preset, click **Run Executable...**, and install the `.NET 10` runtime `.exe`.
4. **Grant Folder Access:** Open **Flatseal**, select **Bottles**, scroll to **Filesystem**, and enable **All user files** (or add your `MarvelRivals` game directory) so the app can read your game files.
5. **Run the App:** In Bottles, click **Run Executable...**, select `AudioModMaker.exe`, open **Settings**, and point it to your `MarvelRivals/MarvelGame/Marvel/Content/Paks` folder (accessible via the `Z:\` drive in the file picker).

## License

The code is under the MIT License (see `LICENSE`). The license does not cover Marvel Rivals content or the names in the data files, which belong to their owners. Do not commit extracted game audio.
