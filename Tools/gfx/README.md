# T6 graphics evidence harness (M0)

Compares port frames with retail at fixed poses and gives a numeric brightness regression
(`Docs/T6GraphicsPortPlan.md` M0, `Docs/T6SceneRadianceContract.md` section 5).

| File | What it does |
| --- | --- |
| `capture.ps1` | Runs `FerriteLauncher` once per pose and backend, writes `<pose>.png`, `<pose>.lum.json`, `<pose>.log` and `capture.json` under `<OutRoot>/<Label>/<backend>/` |
| `lum.py` | Rec.709 luma statistics of a capture: whole frame, sky band (top 15 %), mid band (rows 35..80 %), channel means, percentiles, 16-bin histogram |
| `compare.py` | SSIM (luma, 11x11 Gaussian) plus per-band luma deltas and pixel differences between a reference and a capture, with optional gates |
| `../../Tests/Flow/gfx_town_poses.txt`, `gfx_raid_poses.txt` | The flows that put the player at the gameplay poses and prove them with `until pose` |

Python needs `numpy` and `Pillow`.

## The poses

Gameplay poses are the local player's origin (feet) and view. The eye is `player_standingViewHeight` (60) above the
origin. `viewpos` (CG_Viewpos_f) prints the eye as `(x y z) : yaw pitch`.

| Pose | Source | Player origin | Eye (what `viewpos` prints) | Pitch / yaw | Notes |
| --- | --- | --- | --- | --- | --- |
| `town-start` | gameplay: TranZit, TOWN / SURVIVAL, solo | 1544 -188 -61.875 | 1544 -188 -1.9 | 0 / -90 | the solo player's Town spawn, as the game spawns it (stand still after spawning); bank-1 world fog volume 24. The plan's camera `1380.5 -650.8 27.9` is the map's info_player_start at the edge of a lava pool, where a player burns and is downed within seconds. |
| `town-volume55` | static inspection viewer camera (no player) | - | 0 -300 60 | 0 / 0 | fog volume 55. The point is outside Town's playable area: the game relocates or kills a player there (in retail as in the port), so no player can stand there. The viewer's FOV is 75, not `cg_fov` 65. |
| `raid-spawn` | gameplay: Raid, Team Deathmatch, no bots | 4524.2 3080.2 32.125 | 4524.2 3080.2 92.1 | 0 / 180 | the authored `mp_tdm_spawn_allies_start` (4524.2 3080.2 68, angles 0 180 0) on its floor |
| `town-zombie` | gameplay: TranZit, TOWN / SURVIVAL, solo, `Tests/Flow/gfx_town_zombie.txt` (G-B14a) | 1544 -188 -61.875 (the town-start spawn) | 1544 -188 -1.9 | 0 / dynamic | the player waits at the spawn until the first round-1 zombie is within 2000 units, then the view turns to it (`fight nearestactor3d 1500 F10`, an unbound key, no fire) and holds; marker `log gfx pose town-zombie`. The yaw / pitch and the zombie position depend on where the zombie spawns: the flow logs `state probe:nearestactor3d` and `pos` so a fixed `t6diag_setviewpos` pose can be recorded. For the textured zombie head / arm check (G-B14c / G-B14d). `capture.ps1` does not know this pose yet (no calibrated screenshot frame); the flow is headless-only evidence until it is added. |

## Port captures (agents and users)

```powershell
# All three poses on DX12 and Vulkan, from a copy of bin/x64/Release:
powershell -ExecutionPolicy Bypass -File projects/BlackOps2CSharp/Tools/gfx/capture.ps1 -Label run1 -OutRoot <repo>/build/t6-gfx-<milestone>-<yyyymmdd>/capture
# One pose, one backend:
powershell -ExecutionPolicy Bypass -File projects/BlackOps2CSharp/Tools/gfx/capture.ps1 -Backend vulkan -Pose raid-spawn -Label check
# Vulkan only, with the validation layer (-LauncherArgs is appended to every launcher command line):
powershell -ExecutionPolicy Bypass -File projects/BlackOps2CSharp/Tools/gfx/capture.ps1 -Backend vulkan -Label run1 -LauncherArgs --gpu-validation
```

* `-LauncherArgs` adds launcher arguments after the backend switch and before `--frames` / `--screenshot-*`. Under
  `-File` a string array is not split, so pass one argument there; for several use
  `powershell -Command "& projects/BlackOps2CSharp/Tools/gfx/capture.ps1 -LauncherArgs '--gpu-validation','--other'"`.
* When a run writes no screenshot, the failure names the launcher's exit code (`0xc0000005` is an access violation;
  `unknown` when the process never reported one) next to the log path.

#### Evidence paths per backend

Each backend writes its own directory under `<OutRoot>/<Label>/` (default `OutRoot`: `<repo>/build/t6-gfx-<yyyymmdd>/capture`).
`-Backend vulkan` passes `--vulkan` to the launcher and writes the same files as DX12:

| DX12 (no switch) | Vulkan (`--vulkan`) | Content |
| --- | --- | --- |
| `<OutRoot>/<Label>/dx12/<pose>.png` | `<OutRoot>/<Label>/vulkan/<pose>.png` | the screenshot (BMP converted to PNG; the BMP is deleted) |
| `<OutRoot>/<Label>/dx12/<pose>.lum.json` | `<OutRoot>/<Label>/vulkan/<pose>.lum.json` | `lum.py` statistics of the PNG |
| `<OutRoot>/<Label>/dx12/<pose>.log` (+ `.log.err`) | `<OutRoot>/<Label>/vulkan/<pose>.log` (+ `.log.err`) | the launcher's stdout / stderr |
| `<OutRoot>/<Label>/dx12/<pose>.flow.txt` | `<OutRoot>/<Label>/vulkan/<pose>.flow.txt` | the generated cut-and-hold script (gameplay poses) |
| `<OutRoot>/<Label>/dx12/capture.json` | `<OutRoot>/<Label>/vulkan/capture.json` | per pose: frame, marker / proof ticks, size, arguments, environment, or the failure |

A milestone's evidence names both directories, for example `build/t6-gfx-m1-20261011/capture/run1/dx12/` and
`build/t6-gfx-m1-20261011/capture/run1/vulkan/`. Metal writes `<OutRoot>/<Label>/metal/` on the Mac.

* A gameplay pose runs its flow live (`T6_UI_SCRIPT`, plus `T6_DIAG_SETVIEWPOS=1` for the NOT RETAIL
  `t6diag_setviewpos` teleport). The flow stops after the pose's `log gfx pose <name>` line and holds there.
* The flow's tick follows the engine frame index. Under `--frames` the engine loads a level without presenting, so
  neither advances while it loads. Each gameplay pose has a calibrated screenshot frame per backend (the table at the
  top of `capture.ps1`): town-start 1450 (marker ~1341..1381, after the ZOMBIES switch) and raid-spawn 900 (marker
  ~669..673). `-GameplayFrame` overrides it. After the marker the generated script proves the pose again every 10
  frames with a tick-stamped `gfx hold` line, for 3000 frames (`-HoldSteps`). The run fails, naming the ticks, when the
  screenshot is not between the marker and a later proof (round-1 zombies reach a Town player who stands still).
* The inspection pose captures at `-InspectionFrame` (default 600), after the viewer's "world ready" line. Its frame
  carries the viewer's status banner on the top 45 rows.
* Only one `FerriteLauncher` may run on the machine. The script waits for any running one (`-WaitMinutes`) and never
  stops it.
* Headless check of the gameplay poses, with no renderer:
  `set T6_DIAG_SETVIEWPOS=1` and `T6_STANDIN=<project>/main/standin`, then
  `BlackOps2CSharpTests flow "<install>" Tests/Flow/gfx_town_poses.txt --product=zm` and
  `BlackOps2CSharpTests flow "<install>" Tests/Flow/gfx_raid_poses.txt` (add `--verbose` for the teleport's fog-volume line).

### Comparisons

```powershell
# Regression: two captures of the same build, identical or within 1/255 on average:
python Tools/gfx/compare.py <run1>/dx12/town-start.png <run2>/dx12/town-start.png --max-mean-diff 1
# Against a retail reference:
python Tools/gfx/compare.py build/t6-gfx-ref/town-start.png <run>/dx12/town-start.png --json town-start.compare.json --diff-image town-start.diff.png
# Backend parity of one build (same label, DX12 vs Vulkan):
python Tools/gfx/compare.py <run>/dx12/town-start.png <run>/vulkan/town-start.png --json town-start.dx12-vulkan.compare.json
# Each backend against the retail reference:
python Tools/gfx/compare.py build/t6-gfx-ref/raid-spawn.png <run>/dx12/raid-spawn.png --json <run>/dx12/raid-spawn.compare.json
python Tools/gfx/compare.py build/t6-gfx-ref/raid-spawn.png <run>/vulkan/raid-spawn.png --json <run>/vulkan/raid-spawn.compare.json
# Luma table of any images:
python Tools/gfx/lum.py build/t6-gfx-ref/*.png
```

`compare.py` takes two image paths (reference first), so the layout below is a convention the commands above rely
on, not something the script discovers. The reference's size is authoritative: a candidate of another size is
resampled (Lanczos) to it and the result says `"candidate_resampled": true`.

## Retail reference screenshots (user)

Agents never run retail, the recovered client (`E:/GitHub/BlackOps2`) or `t6mp.exe`, so the reference shots are yours.

Layout (flat: retail has one renderer, so one reference per pose serves the DX12, Vulkan and Metal captures alike):

```
<repo>/build/t6-gfx-ref/
    town-start.png        required   (gameplay, Zombies TranZit TOWN / SURVIVAL)
    raid-spawn.png        required   (gameplay, MP Raid TDM)
    town-volume55.png     optional   (free camera only; see below)
    notes.txt             optional   (what you used: resolution, viewpos output, anything that differed from the table)
```

The file names are the pose names `capture.ps1` uses (`-Pose`), so `build/t6-gfx-ref/<pose>.png` pairs with
`<run>/<backend>/<pose>.png`. Use PNG, or BMP converted to PNG, never JPEG (lossy blocks lower the SSIM). Any bit depth
or alpha is fine: `compare.py` and `lum.py` convert to 8-bit RGB. Do not crop or rescale the shot; take it at the size
in the table below instead.

Settings for every shot:

| Dvar | Value | Why |
| --- | --- | --- |
| `cg_drawgun` | `1` | the viewmodel is drawn, as in the port's gameplay captures |
| `cg_fov` | `65` | the default; the port's gameplay view uses 65 |
| `r_exposureTweak` | `0` | the map's authored exposure (mp_raid: 3), no manual override |
| vision set | default | no `+vision`, no script vision change active (stand still and do not take damage before the shot) |
| resolution | 1280x720, or the size of the port capture (`capture.json` `size`) | `compare.py` resamples a different size, but SSIM is then softer |

Also keep the defaults for gamma / brightness (`r_gamma` unchanged), turn off any post-processing injector or ReShade,
and take the shot with the in-game screenshot or a lossless capture tool.

How to stand at each pose:

1. **town-start**: Zombies, TranZit, TOWN / SURVIVAL, solo, original difficulty. Do not move after you spawn: the
   solo spawn is `1544 -188`, facing south (yaw -90), view level. Check with `viewpos`, which should print
   `(1544 -188 -2) : -90 0` to the nearest unit (if your spawn differs, walk there). Take the shot in the first
   seconds of round 1, before zombies arrive and while the round-start text is gone or still on screen as in the
   port capture. The plan's Town camera `1380.5 -650.8 27.9 0 62.4` (the map's info_player_start) is not used: it is at
   the edge of a lava pool where a player burns and is downed within seconds, and the port's capture is the spawn above
   (same fog volume, 24). A shot at the plan's camera has no port capture to compare with.
2. **raid-spawn**: Multiplayer, Raid, Team Deathmatch, no bots. Stand on the allies start point at `4524.2 3080.2`, view
   level and facing yaw 180 (west). `viewpos` should print `(4524 3080 92) : 180 0` (or -180).
3. **town-volume55** (optional): you need a free camera at the eye `0 -300 60`, pitch 0, yaw 0. A player cannot stand
   there because of the out-of-playable-area rule. Take it only if your client has a developer free camera.
   Otherwise skip it; the port's capture of this pose is then compared only against itself.

Positions within a unit or two and angles within half a degree are close enough: `compare.py` reports SSIM and band
luma, not an exact pixel match.

## Metal (Mac)

DX12 and Vulkan run on Windows. Metal does not run on the Windows machine. On the Mac:

```sh
pwsh projects/BlackOps2CSharp/Tools/gfx/capture.ps1 -Backend metal -Label run1
```

On macOS the script starts the native launcher in `bin/posix/Release` in place (the prerequisites are those of
`Tools/run_macos.sh`: the native .NET 10 SDK or `DOTNET_ROOT`, and `-GameDirectory` / `main/GameDirectory.txt`), passes
`--metal` and writes `<OutRoot>/<Label>/metal/`. `lum.py` and
`compare.py` are plain Python and run unchanged.

## Gaps

* The screenshot is keyed on an engine frame index, not on the pose marker. The frames are calibrated per backend and
  verified per run, but a load that presents a different number of frames can miss the window. The fix is an engine
  option that captures when the flow signals, which is an engine request. An uncommitted `--screenshot-trigger=<file>` and
  a `touch` flow verb were seen in the working tree from another lane on 2026-10-10. Once they land, capture.ps1
  should append `touch <file>` after the marker and pass the trigger instead of `--screenshot-frame`.
* `town-start` is the Town spawn, not the plan's camera (lava, see the pose table). Its fog volume is the same (24).
  The round-start text animates in the first seconds of round 1, which is when the port capture is taken.
* `town-volume55` comes from the inspection viewer: FOV 75, no viewmodel or HUD, the viewer's own fog publisher, and a
  status banner. It is not comparable to a gameplay frame or to a retail gameplay shot.

