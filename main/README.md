This is the project-local external content mount used by the managed T6Content plugin.

Create `GameDirectory.txt` here with the absolute path to an unmodified Call of Duty: Black Ops II
PC installation, for example `C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II`.
The file is user configuration and is ignored. The plugin also accepts `T6_GAME_DIR`; the
environment variable takes precedence.

The Ferrite editor writes this file for you: open the project in the editor, use the "Black Ops II"
panel (Plugins > Open Black Ops II Panel) and press Browse... to pick the install. The panel validates
the directory (`zone/all`, localization language, map count) before writing `GameDirectory.txt`, and
reports when `T6_GAME_DIR` overrides it. See [the editor plugin notes](../Docs/T6EditorPlugin.md).

Before multiplayer startup in a fresh checkout, prepare the required missing
`_globallogic.gsc` script content with
`./projects/BlackOps2CSharp/Tools/PrepareScriptContent.ps1` from the repository
root. The generated replacement is explicitly NOT RETAIL and ignored by Git;
script discovery alone cannot supply it. See
[the content preparation workflow](../Docs/T6ScriptContentPreparation.md)
for verification and deployment.

The descriptor also requires the separate Zombies reconstruction and its provenance
receipt. Prepare them with `./projects/BlackOps2CSharp/Tools/PrepareScriptContent.ps1 -Mode zombies`
and verify with `./projects/BlackOps2CSharp/Tools/VerifyScriptDeployment.ps1 -Mode zombies`.
This is NOT RETAIL content and does not establish working Zombies gameplay. The current
startup probe and remaining barricade/actor gates are recorded in
[the Zombies plan](../Docs/T6ZombiesGameplayPlan.md#18-zombies-bootstrap-and-authored-spawners--7-october-2026).

The project's `Content/` (ignored) holds the authored walking character the descriptor's `Gameplay`
block names (`/Game/Schematics/SC_ManagedCharacter`, `/Game/Input/IMC_Character`). Author it once
from the repository root with
`python projects/BlackOps2CSharp/Tools/author_character.py --world-import bin/x64/Release/FerriteWorldImport.exe --content-root projects/BlackOps2CSharp/Content`,
then play a map with `ferrite run projects/BlackOps2CSharp/BlackOps2CSharp.femproj --map mp_raid`.
Booting without a map shows the retail front end.

## macOS source bring-up

For an already built checkout, launch from any directory with
`projects/BlackOps2CSharp/Tools/run_macos.sh` (use the absolute script path when
outside the repository). It locates a native .NET 10 runtime on PATH or in
`~/.dotnet`, `/usr/local/share/dotnet`, or `/opt/homebrew/share/dotnet`, and accepts
an explicit `DOTNET_ROOT`. The content directory comes from `T6_GAME_DIR`, then
`main/GameDirectory.txt`, then `~/Desktop/Call of Duty Black Ops II`.
Additional arguments are passed to the launcher, for example
`projects/BlackOps2CSharp/Tools/run_macos.sh +map mp_raid`.

The descriptor also targets macOS/ARM64. The managed build uses the .NET SDK to build
the generated solution as AnyCPU and stages the host platform's native `nethost`
library. Hardware discovery uses macOS sysctl and CoreGraphics; unavailable GPU PCI
and CPU-clock facts remain empty/zero rather than borrowing Windows values.

Install the native .NET 10 SDK and put `dotnet` and a current `sighmake` on PATH.
`DOTNET_ROOT` must identify that SDK's root when it is installed outside the standard
location. The engine's native build also needs working SDL3, Vulkan and Slang tools.
From the repository root, refresh the engine binaries before building this project:

```sh
./GenerateProject.sh
make -C build -j8 FerriteCLI.Release the legacy launcher.Release FerriteEngineRuntime.Release FerriteWorldImport.Release
./CompileShaders.sh
bin/posix/Release/FerriteCLI register-engine --path "$PWD"
bin/posix/Release/FerriteCLI build projects/BlackOps2CSharp/BlackOps2CSharp.femproj --config Release
```

Set the install directory (the retail files stay in place), then validate the content
and retail UI boot before opening a window:

```sh
export T6_GAME_DIR="$HOME/Desktop/Call of Duty Black Ops II"
dotnet projects/BlackOps2CSharp/Plugins/T6Content/Binaries/Programs/T6ContentTests/T6ContentTests.dll provider "$T6_GAME_DIR" mp_raid
dotnet projects/BlackOps2CSharp/Plugins/T6Content/Binaries/Programs/T6ContentTests/T6ContentTests.dll lui-cod "$T6_GAME_DIR" --frames 4
bin/posix/Release/FerriteCLI run projects/BlackOps2CSharp/BlackOps2CSharp.femproj --config Release
```

To author the walking character into an empty project Content directory and launch Raid:

```sh
python3 projects/BlackOps2CSharp/Tools/author_character.py --world-import bin/posix/Release/FerriteWorldImport --content-root projects/BlackOps2CSharp/Content
bin/posix/Release/FerriteCLI run projects/BlackOps2CSharp/BlackOps2CSharp.femproj --config Release --map mp_raid
```

On Apple Silicon, the native Release build, managed solution build, retail front-end
probe (`lui-cod`) and 20-frame Raid server startup have passed with .NET 10.0.100.
The System Link flow also ran Raid with three friendly and four enemy bots in both
the headless harness and the native window; the live server logged combat after
class selection. A fresh 7 October 2026 Release run passed 218 provider checks,
booted the retail front end, and captured consecutive 2560x1440 Metal frames with
the textured Raid world, a bot, first-person hands/weapon, minimap and HUD. The
new captured-world and rigid-material instancing buffers use native Metal slots
8 and 7 respectively, matching their pipeline layouts. Drawable readback is
enabled and diagnostic copies retain the drawable without presenting it twice.
Overall rendering parity and physical device input have not been fully verified.
The managed math retains SSE instructions on x86 and uses scalar equivalents on ARM;
reciprocal estimates may differ in their final bits.

The Metal backend compiles generated material HLSL through the source engine's
bundled Slang compiler. Installed engines need `slangc` and its dependencies beside
the runtime. Metal sampler/buffer slots are mapped to its native limits, and
translated `precise` declarations use strict Metal math with contraction disabled.
The FX view-depth contract remains unsatisfied in this run. The broad movement
regression suite also fails its weapon-switching check; neither is a passing claim.
Apple's pipeline archiver used to report `expecting 'fragment' stage` on this M4. That came
from depth-only pipelines (no fragment function) in the archive, and from re-serializing an
archive opened from disk. As of 9 October 2026 the loaded file is a read-only seed, new
pipelines go to a fresh session archive, and fragment-less pipelines are not archived.
Three consecutive Raid runs saved the cache with no failures. Nine pipelines still miss
the archive on every run.

The script preparation tool also accepts a native `gsc-tool` compiler built from its
pinned 1.4.10 source checkout. For multiplayer, pass `--compiler <executable>` and
`--compiler-source <checkout>` to
`Plugins/T6Content/Tools/build_globallogic_standin.py` from this project's directory.
Source and compiled-object hashes remain mandatory; the receipt records the native
compiler's actual hash and source commit. Zombies runtime receipt validation currently
requires the original Windows compiler identity.
