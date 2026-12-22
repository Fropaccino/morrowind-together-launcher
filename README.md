# Morrowind Together Launcher

The Windows launcher for Morrowind Together, a [TES3MP](https://github.com/TES3MP/TES3MP) 0.8.1 server for Morrowind.

- **Play**: signs in with Discord, picks your character, checks your mods and plugin order against the server's, starts the game and types your character name in.
- **Proximity voice chat**: push to talk, with whisper, normal and shout ranges. Players near you in game sound closer, and come from the left or right.
- **Install game**: downloads TES3MP 0.8.1 and the [occlusion culling build](https://github.com/Fropaccino/tes3mp-occlusion), and sets them up with your own copy of Morrowind.
- **Get mods**: opens the download page of each missing mod, then checks and unpacks the downloads.
- **Graphics**: presets and every OpenMW setting, without editing files.
- **Updates**: gets the version the server hands out.

You need your own copy of Morrowind with Tribunal and Bloodmoon. No game files or mods are included here.

## Building

You need the .NET 8 SDK. It builds on Windows and Linux; the launcher itself runs on Windows only.

```
dotnet publish Client -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
```

The exe is written to `Client/bin/Release/net8.0-windows/win-x64/publish/`.

The server address is blank in this source. Enter it in the launcher's Settings, or build it in with `-p:DefaultServerHost=your.server.address`.

A build you make yourself has a different hash from the launcher the Morrowind Together server hands out, so connecting to that server replaces it with the official one.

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
