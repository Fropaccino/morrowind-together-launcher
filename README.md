# Morrowind Together Launcher

The Windows launcher for Morrowind Together, a [TES3MP](https://github.com/TES3MP/TES3MP) 0.8.1 server for Morrowind.

- **Play**: signs in with Discord, picks your character, checks your mods and plugin order against the server's, starts the game and logs you in as that character. Each character shows its level, race, class and playtime.
- **H in game**: opens the server's player menu (not while you type in chat or have a menu open). Another key can be picked in Settings.
- **Party ping key and quest menu key**: also in Settings. The game keeps those keys itself, so the launcher changes them in the game's own file (`input_tes3mp.xml`), after the game is closed.
- **Proximity voice chat**: push to talk, with whisper, normal and shout ranges. Players near you in game sound closer, and come from the left or right.
- **Discord profile**: while you play, your Discord profile shows the town, dungeon or region you're in and how many are in your party. It can be turned off in Settings.
- **Ping**: shows your connection time to the server, in green, yellow or red.
- **Install game**: downloads TES3MP 0.8.1 and sets it up with your own copy of Morrowind. It adds [our own build](https://github.com/Fropaccino/tes3mp-occlusion) when one is offered (see below).
- **Get mods**: opens the download page of each missing mod, then checks and unpacks the downloads.
- **Graphics**: presets and every OpenMW setting, without editing files. New players start with the Recommended preset; settings that are already there are never changed.
- **Report a problem**: sends your text and the log of your last game to the server's staff, without IP addresses or your Windows user name.
- **Updates**: downloads new versions from this repository's releases and checks them before installing, also when the server can't be reached.

You need your own copy of Morrowind with Tribunal and Bloodmoon. No game files or mods are included here.

## Building

You need the .NET 8 SDK. It builds on Windows and Linux; the launcher itself runs on Windows only.

```
dotnet publish Client -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
```

The exe is written to `Client/bin/Release/net8.0-windows/win-x64/publish/`.

The server address is blank in this source. Enter it in the launcher's Settings, or build it in with `-p:DefaultServerHost=your.server.address`.

The launcher talks to the server over HTTPS. The server uses its own certificate: the launcher remembers its key the first time and refuses a different one later. `-p:DefaultServerPin=...` builds the key's fingerprint in, so the first connection is checked too.

The Morrowind Together server only accepts the official launcher, so a build you make yourself replaces itself with the newest release when it connects there.

## Releasing

1. Raise `<Version>` in `Client/Client.csproj` and push it.
2. Run `./release.sh <server address> <certificate pin> [old addresses]` (the voice relay prints its pin when it starts). It builds the exe and writes `launcher.json` (version and SHA-256) to `dist/`.
3. Publish both files as release `v<version>`: push a branch `release/v<version>` with one commit on top of `main` that adds them (`git add -f dist/Morrowind.Together.Launcher.exe dist/launcher.json`), with the release notes in the commit message. The workflow "Publish launcher" checks them, makes the release and deletes the branch.
4. Then put the same exe on the game server. The server tells launchers which SHA-256 it expects, and they download the new version from GitHub.

## Which game build players get

`game-build.json` on the `main` branch decides it, and launchers read it each time, so no new launcher release is needed.

- `{"occlusion": null}`: the regular TES3MP 0.8.1. An occlusion culling build that the launcher installed earlier is replaced.
- `{"occlusion": {"tag": "build-8", "sha256": "...", "exe": "..."}}`: everyone needs that release of our build. `sha256` is the zip's, `exe` is that of the `tes3mp.exe` in it. A game folder that the launcher installed, with the regular TES3MP or another build, is updated by itself: when the launcher starts, within about 5 minutes while it's open, or after the player closes the game. Play checks it too. For a folder that was set up by hand, the launcher checks `tes3mp.exe` and offers to install the game in a new folder if it's another one. To try out a build of your own, put an empty file named `own-build.txt` next to its `tes3mp.exe`.

## Narrower characters

NPCs in doorways block the way less with a smaller collision box. When the server's mod list has the setting `Launcher|character width=22` (half the width; the game's own is about 29), Play copies the player's own skeleton meshes to `mods\_SlimCharacters` with a box of that size. Without the setting, the game's own sizes are used. No game files are downloaded for this.

## Voices that fit the place

From build 24 on, the game tells the launcher how voices should sound where the player is: how much the place echoes, who is behind a wall and who is under water. It sends that to 127.0.0.1, on the port that Play passes in `MT_VOICE_PORT` (see `Client/VoiceSurroundings.cs` for the format). `Client/VoiceEffects.cs` makes the sound. Players can switch it off in Settings.

## What's in here

| Folder | Contents |
| --- | --- |
| `Client/` | The launcher (C#, WinForms) |
| `Client/addon/` | The small add-on that shows a speaker icon over players who are talking |
| `Shared/` | The voice chat network format |
| `Assets/` | Python script that generates the add-on (needs Pillow) |

The server side (voice relay, server window and server scripts) isn't part of this repository. The launcher needs that relay for sign-in, the mod list and voice.

## Libraries

[NAudio](https://github.com/naudio/NAudio), [Concentus](https://github.com/lostromb/concentus), [SharpCompress](https://github.com/adamhathcock/sharpcompress) and System.IO.Hashing, all from NuGet.

## License

Copyright (C) 2026 Fropaccino. Licensed under the [GNU General Public License v3.0](LICENSE). The libraries above keep their own licenses.
