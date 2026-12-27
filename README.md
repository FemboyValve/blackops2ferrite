# BlackOps2CSharp

A C# port/inspection project built on [Ferrite Engine](https://store.steampowered.com/app/5459120/Ferrite_Engine/). It loads the user's own retail Black Ops II (T6) PC content; no retail assets are included.

Get Ferrite Engine on Steam: https://store.steampowered.com/app/5459120/Ferrite_Engine/

## Prerequisites

- An unmodified retail Black Ops II PC install. It is found through the `T6_GAME_DIR` environment variable, then `main/GameDirectory.txt`, then a `GameDirectory.txt` beside `main/`.
- .NET 11 SDK and the Ferrite native build dependencies.

## Build and run

```powershell
bin\x64\Release\FerriteCLI.exe generate projects\BlackOps2CSharp\BlackOps2CSharp.femproj
bin\x64\Release\FerriteCLI.exe build    projects\BlackOps2CSharp\BlackOps2CSharp.femproj --config Release
bin\x64\Release\FerriteCLI.exe run      projects\BlackOps2CSharp\BlackOps2CSharp.femproj --config Release --map mp_raid
```

With no `--map`, the retail front end is shown.

## Layout

- `BlackOps2CSharp.femproj`: main project.
- `BlackOps2Inspection.femproj`: developer-only zombies static inspection.
- `Plugins/`: `T6Content` (retail content loading) and `T6Editor` (editor panel).
- `Tools/`: authoring and script-preparation helpers.
- `Tests/`: unit and oracle harnesses.
- `main/`: external content root (see `main/README.md`).
