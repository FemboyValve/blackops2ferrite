# T6 MP gameplay — scope, architecture and plan for the Ferrite C# port

Research of 2026-09-26. `BO2:` = the reference reconstruction `E:\GitHub\BlackOps2` (server addresses are
`CoDMPServer_s_PC.exe`, t6mp addresses are the decrypted client `C:\Users\USER\Downloads\t6mp.exe`). Every number
below was measured on this machine (retail install `zone\all`, the plugin's loader, the reference tree) unless it is
marked *hypothesis*. Companion docs: `T6FrontEndScope.md` (LUI / HUD), `T6HksPortContract.md` (the HKS port rules this
plan reuses), `E:\the legacy game\docs\csharp_scripting.md` (the C# SDK).

## 1. How retail BO2 MP gameplay is structured (facts)

### 1.1 Process and clock
- t6mp is client **and** listen server: a system-link host runs `SV_*` + the server game `G_*` in the same process
  and its own client talks to it through the loopback snapshot path (`CL_FirstSnapshot`, `T6FrontEndScope.md`).
- The server ticks at 20 Hz: `SV_RunFrame` (server 00693980) adds `0x32` (50 ms) to `svs.time` and calls
  `G_RunFrame(svs.time)` (server 005a5190), then the actor / vehicle antilag archives. Player movement is not in that
  tick: each client usercmd runs `ClientThink` -> `Pmove` (server 008521f0) -> `PmoveSingle` (008510b0) at the
  client's command rate.

### 1.2 Code families (reference sizes: objects / functions with banners / decompiled lines)
| family | what | reference |
|---|---|---|
| `bg_*` shared (server + cgame prediction) | pmove (`bg_pmove`, `bg_slidemove`, `bg_jump`, `bg_mantle`), weapons (`bg_weapons*`: 6 objs, `PM_Weapon_FireWeapon` 00869cf0), perks, animation (`bg_animation`, `bg_animstatedef`, `bg_animconditions`), unlockables (ported: d3dc481b), clientfields | `Game/Shared/Modules`: 49 objs, 802 fns, 55.5k lines |
| `g_*` server game | `G_InitGame` 005a26c0, `G_RunFrame`, `ClientSpawn` 00577260, `ClientBegin` 00577210, `G_Damage` 0058f480, `player_die` 0058e910, `FireWeapon` 0062bf20, `Bullet_Fire` 005682a0, hud elems, movers, missiles, spawn system (`g_spawnsystem_mp`: 56 fns), bots (`bot*`), script builtins (`g_scr_main_mp`: 108 fns, `g_client_script_cmd_mp`: 93) | `Game/Server/Modules`: 106 objs, 1705 fns, 120.5k lines, plus parts inside the CIL modules |
| `cg_*` / `cl_*` client | prediction, snapshot transition, entities, view, weapons (`CG_FireWeapon` 004c19f0), HUD (LUI; ported for the HUD's reads) | `Game/Client/Modules`: 108 objs, 1776 fns |
| script VM (`cscr_*`) | `cscr_main` (`Scr_LoadScriptInternal` 0076fad0), `cscr_obj_compiler` (`GscObjLink` 00772290), `cscr_variable`, `cscr_stringlist`, `cscr_vm` + `VM_Execute` (CIL part134: 123 distinct opcode cases, ~2.8k lines), `cscr_animtree`, `cscr_readwrite` | ~9.5k lines outside `VM_Execute` |

### 1.3 The gametypes are GSC bytecode (measured)
- Every gametype is script: compiled T6 GSC objects (`GSC_OBJ`, magic `80 'GSC' 0d 0a 00 06`, layout in
  `BO2:Engine/Include/ghidra_types.h:39921`) stored as `ScriptParseTree` assets (type 48). The plugin's loader already
  loads them (`Load_ScriptParseTree` 00523c10).
- MP resident zones (the port's `LoadMpResidentZones`): **300 script assets** — 217 server `.gsc` (2.10 MB, 869 kB of
  code segment, 4,347 exported functions) and 83 client `.csc` (340 kB). All MP gametype scripts are in `patch_mp`:
  `tdm dm sd dom koth hq ctf dem conf oic gun shrp sas oneflag`, the `_globallogic_{actor,audio,defaults,player,score,
  spawn,ui,utils,vehicle}` parts, `_callbacksetup`, `_spawnlogic`, `_spawning`, `_class`, `_rank`, `_weapons`,
  `_gameobjects`, `_hud_util`, `_persistence`, `_killcam`, `maps/mp/killstreaks/*`, `maps/mp/_utility`,
  `common_scripts/utility`. Each map zone adds its own (`mp_raid.ff`: 13, e.g. `maps/mp/mp_raid_fx.gsc`).
- The engine enters script through the `CodeCallback_*` exports of `maps/mp/gametypes/_callbacksetup.gsc`
  (t6mp strings 007ffb98 / 007edad0 / 007ddf5c): `codecallback_startgametype`, `_finalizeinitialization`,
  `_playerconnect`, `_playerdisconnect`, `_playerdamage`, `_playerkilled`, `_playerlaststand`, `_playermelee`,
  `_actordamage/killed`, `_vehicledamage/radiusdamage`, `_menuresponse`, `_glasssmash`, `_hostmigration*`,
  `_faceeventnotify`. The gametype script is `maps/mp/gametypes/<g_gametype>` (t6mp string 007fd640).
- With the mp_raid level zones loaded: 323 script objects (235 server incl. `common_scripts/default` and three `.gsh`
  headers, 88 client). **Import closure of TDM on mp_raid** (`tdm.gsc` + `_callbacksetup.gsc` + `mp_raid.gsc`,
  following includes and namespaced calls): **133 script files**; its bare calls that the resolver's builtin arm
  binds are engine builtins: **294 functions + 467 methods** (every loaded object together: 5,483 builtin call
  sites; 7,056 imports go to the script arm). Retail data quirks the link reports: `maps/mp/_teargrenades.gsc` calls
  the developer builtin `line` outside a devblock ("Dev only calls must be wrapped..."), and two calls pass more than
  max_args (`getstance` in `clientscripts/mp/mp_hydro.csc`, `canplayerplaceturret` in
  `maps/mp/killstreaks/_turret_killstreak.gsc`). They span every server subsystem: spawn and
  influencers (`addsphereinfluencer`, `getsortedspawnpoints`, `spawn`), match state (`setgameendtime`, `setteamscore`,
  `setmatchflag`, `setscoreboardcolumns`, `exitlevel`, `map_restart`), HUD elems (`newhudelem`, `settext`,
  `fadeovertime`), objectives, weapons / loadouts (`giveweapon`, `getloadoutweapon`, `setspawnweapon`, `weaponclipsize`),
  damage (`radiusdamage`, `finishplayerdamage`, `dodamage`), traces (`bullettrace`, `sighttracepassed`,
  `physicstrace`), stats / DDL (`adddstat`, `getdstat`, `addrankxp`), bots (`addtestclient`, `botsetdefaultclass`,
  `addgoal`), vehicles / helicopters / turrets (killstreaks), clientfields, fx / sound, dvars, string tables.
- Builtin tables in t6mp (`BuiltinFunctionDef` / `BuiltinMethodDef`, 0x18 bytes: name, constId, min, max, handler,
  dev type): 14 tables, **2,068 builtins** (54 developer-only), each found through its lookup in the order the
  linker's resolver `GscObjResolve` (004c4bd0) asks them. Server functions: `Scr_GetFunction` 00659130 over
  `functions` 00d4dcf8 (334), then `common_functions` 00c74de0 (220). Server methods: `Scr_GetMethod` 0056b290 over
  Player 00c722d8 (278), ScriptEnt 00c76bc0 (22), ScriptVehicle 00c771e0 (114), HudElem 00c741b8 (29), Helicopter
  00c74b18 (29), Actor 00c86f60 (109), common 00c76280 (95), builtin 00d4fc48 (286). Client: `CScr_GetFunction`
  005dd610 over 00d46168 (250) + 00d47968 (90); `CScr_GetMethod` 00604cf0 over 00c6cc78 (166) + 00c6dca0 (46).
  Generated into `Source/T6Content/Gsc/GscBuiltins.g.cs` (G0).

### 1.4 `maps/mp/gametypes/_globallogic.gsc` is not on disk (blocking fact)
- `tdm.gsc` includes `maps/mp/gametypes/_globallogic` and calls `_globallogic::init`, `::setupcallbacks`,
  `::registerfriendlyfiredelay`, `::determineteamwinnerbyteamscore`...; the MP scripts reference that namespace 110
  times. It holds the match flow itself (in the community decompilation: `updategametypedvars`, the time-limit clock,
  `checkscorelimit`, `endgame`).
- It is **in no fastfile of the install**: not registered after the resident zones + `mp_raid` + its faction zones
  (`T6ContentTests database ... --find ScriptParseTree:maps/mp/gametypes/_globallogic.gsc`), and absent from every
  `zone\all` fastfile loaded one by one (a scratch scan of all 130; `zone\english` has no scripts; `zone\dedicated` is the
  dedicated format the loader rejects). Only its parts `_globallogic_<part>.gsc` ship. The reference hit the same on
  the dedicated zones and serves an object compiled with gsc-tool from the plutoniummod/t6-scripts decompilation
  (`BO2:Engine/Include/ghidra_embedded_globallogic.h`, `docs/ZOMBIES_CLIENT.md`: t6zm embeds no GSC and its
  `GscObjResolve` 00649760 is a fatal Com_Error, so retail cannot link TDM without it).
- *Hypothesis:* it ships in the fastfile of the day that t6mp downloads from Demonware (`LiveFetchFFOTD`,
  "retrieved ffotd", `exec mp/ffotd_settings.cfg`; the dedicated server's `DB_InitFastFileNames` builds
  `sv_ffotd_tu17_mp_147` and the only on-disk FFOTD, `zone\dedicated\ffotd_tu0_mp_147.ff`, is 3 KB:
  `BO2:docs/CLIENT_INIT_PLAN.md`). To confirm: capture the FFOTD a live retail session fetches (its zone name and
  asset list).
- Consequence: no retail TDM match flow is possible from this install. **Decision (user, 2026-09-26): use a NOT RETAIL
  stand-in until retail bytes exist.** Search of 2026-09-26: no public copy of the retail compiled object was found.
  Checked: plutoniummod/t6-scripts (decompiled sources, no licence file; `_globallogic.gsc` header "Generated by
  https://github.com/xensik/gsc-tool"; its history includes "Add Origins scripts from the latest ffotd fastfile", so
  the project had FFOTD zones), JezuzLizard/Recompilable-gscs-for-BO2-zombies-and-multiplayer (decompiled, repaired),
  AlexAnimateMp4/t6-gsc-dump (decompiled per fastfile with OpenAssetTools + gsc-tool; it has **no**
  `_globallogic.gsc` either, which confirms the absence from the shipped zones). The stand-in:
  plutoniummod/t6-scripts commit `2d8440321602f22f63f5335817110d60ddf223d5`, `MP/Core/maps/mp/gametypes/_globallogic.gsc`
  (sha256 2a702c87...), compiled by xensik/gsc-tool 1.4.10 (`gsc-tool.exe` sha256 3eff023c..., GPL-3.0)
  `-m comp -g t6 -s pc -d` (sha256 01e20614...), then its `GSC_OBJ.name` set to the asset name (appended string; sha256
  5e8e3a5c805de123b4720c04b8aeb47bbc37b8f6412b6255930355c809c61c47, 52,161 bytes). Built reproducibly by
  `Tools/build_globallogic_standin.py` into the gitignored `<project>/main/standin/`; not committed.
- Why these sources: gsc-tool 1.4.10 decompiles of all 296 retail MP objects of this install compared with the pinned
  MP/Core sources (comments, blank lines, whitespace, `/# #/` markers ignored): 274 identical, 22 differ only in
  decompiler artefacts (string escapes such as `"
"`, createfx / art developer helpers) — the pinned tree is this
  install's script version. `-d` because retail objects carry their developer blocks: a `-d` compile of the same
  sources lands 80-134 bytes below the retail object sizes (`_spawnlogic` 28,222 vs 28,354), a non-dev compile
  thousands below. gsc-tool output is not byte-identical to Treyarch's compiler (string / table layout), so the
  stand-in is behaviourally, not binarily, equivalent at best.
- Verified (`T6ContentTests gsc <install> mp_raid --standin <file>`): it parses (83 exports, 271 imports, 49
  includes); all 110 namespaced call sites into it find an export with enough parameters (the script arm's match rule);
  its own namespaces are loaded; its developer builtin calls are all inside devblocks.
- Licence situation: the sources are decompiled Activision / Treyarch game code published without a licence (no
  redistribution right is granted); gsc-tool is GPL-3.0 (used as a tool only, not linked). Hence nothing is committed:
  the build script downloads, verifies hashes and compiles locally.

### 1.5 Who owns each HUD field the port is missing (the cgame gaps listed in `GameStateCgameSource`)
| cgame field | retail source |
|---|---|
| `cgs.gameEndTime` (timer) | GSC `setgameendtime(t)` -> `GScr_SetGameEndTime` 005e4f10 -> `SV_SetGameEndTime` -> `CS_GAME_ENDTIME` configstring; the script computes `t` in `_globallogic` (missing) |
| `matchState.teamScores` | GSC `setteamscore` -> `GScr_SetTeamScore` 005dffa0: `level.teamScores[team] = n`, server command `i <team> <score>`, `level.bUpdateScoresForIntermission = 1` -> snapshot matchState |
| `clientinfo.team` | the player's session team, written by GSC (`self.sessionteam`, `_globallogic_ui` team menu / auto-assign) -> the player configstring |
| `ps.weapon`, ammo, `heldWeapons` | `giveweapon` / `setspawnweapon` from `_class.gsc` loadouts (+ `getloadoutweapon` natives over the CAC state) -> playerState, `PM_Weapon` |
| `predictedPlayerState.viewangles` | pmove (`PM_UpdateViewAngles`) + cgame prediction |
| spawn point | `tdm::onspawnplayer` -> `_spawning::onspawnplayer_unified` / `_spawnlogic::getspawnpoint_*` (GSC) over the native influencer system (`g_spawnsystem_mp`, `getsortedspawnpoints`) -> `spawn(origin, angles)` method -> `ClientSpawn` |
| score limit / time limit | `registerscorelimit` / `registertimelimit` in `tdm::main` from `getgametypesetting` (the ported `ComGametypeSettings` buffer) |

Everything in the list except the view angles is produced by GSC. A hand-written C# TDM that sets these fields would
be a re-implementation of `_globallogic` by guess, which the port rules forbid.

### 1.6 Weapons and damage (facts)
- Data: `WeaponVariantDef` / `WeaponDef` / `WeaponAttachment` assets (loaded by the plugin), `mp/statstable.csv` and
  the CAC state (ported with the unlockables).
- Fire: `PM_Weapon_FireWeapon` (shared, state machine in pmove) -> server `FireWeapon` -> `Bullet_Fire` -> locational
  traces against hit boxes posed from the server-side skeleton (`DObj` + XAnim; `bg_animation` / `bg_animstatedef`),
  surface-type penetration, `BG_GetWeaponDamageForRange` -> `G_Damage` -> `Scr_PlayerDamage` 005ef9f0 ->
  `codecallback_playerdamage` (GSC) -> `finishplayerdamage` (builtin) -> `player_die` -> `Scr_PlayerKilled` 005efb70.
- So hit registration needs server-side animated skeletons with retail hit locations, and the damage rules are
  again GSC (`_globallogic_player::callback_playerdamage` ships; the kill / score path reaches `_globallogic`).

## 2. What Ferrite gives a C# project today (facts, `docs/csharp_scripting.md`, `managed/Ferrite.Managed.Abstractions`)
| area | available | missing for BO2 |
|---|---|---|
| actors | `Actor` / `Pawn` / `Character` (UE conventions), reflected classes, Schematics | spawning / destroying actors from C#, attaching models, components beyond capsule + CharacterMovement |
| movement | UE-style CharacterMovement (walking, `MIN/MAX_FLOOR_DIST`), capsule size, eye height, `AddMovementInput` / `AddLookInput` | a pawn whose movement the game computes (UE `UPawnMovementComponent` / `MOVE_Custom` `PhysCustom`): writing `Position` of a capsule pawn is rejected |
| collision queries | `World.SweepSingle` (box / sphere / capsule) with `HitResult` (location, impact point, normal, time, start-penetrating) | line traces by channel, entity-vs-world filtering (collision channels / object types), `PhysMaterial` / surface type, hit component / bone (`FHitResult::BoneName`), multi-hit |
| rules | `GameMode` (StartPlay / Tick / EndPlay, `ChoosePlayerStart`, spawn hooks), `GameState` / `PlayerState` (match states, world time, elapsed time, score) | respawn (`RestartPlayer`), more than one player, teams (UE: `IGenericTeamAgentInterface` / `FGenericTeamId`), damage (`UDamageType`, `Object::TakeDamage`, `UGameplayStatics::ApplyPointDamage`) |
| players / network | one local player, one pawn | more players (bots or remote), replication (UE `NetDriver` / replicated properties / RPCs); the native engine has its own replication (the legacy game heritage) but none of it is exposed to C# |
| animation | none in C# | skeletal meshes on actors, animation instance / pose evaluation, bone transforms for hit tests (UE `USkeletalMeshComponent`, `UAnimInstance`, `GetSocketTransform`) |
| sound | none in C# (the native host has play/stop) | `UGameplayStatics::PlaySoundAtLocation` / `SpawnSoundAttached` |
| scene | runtime textures / materials / meshes / primitives (`WorldScene`) | enough to draw entity models once animation exists |
| UI / input | full (the LUI HUD runs on it) | — |

## 3. Architecture decisions (evidence-based)

**A1 — Port the GSC VM 1:1 in C#; run the retail script objects. Required for fidelity.** All match flow, team
logic, spawn choice, loadouts, scoring, killstreaks and HUD messages are GSC bytecode (§1.3, §1.5); transcribing ~217
scripts by hand into C# would be a decompilation by guess. It is the same call as the HKS port for LUI, and smaller
in core: the VM is ~9.5k reference lines + `VM_Execute` (~2.8k lines, 123 opcode cases) against HKS's 10-12k. The
large part is not the VM but its **builtins**: 294 + 467 for TDM (of the 2,068 in t6mp's tables), each a wrapper over
a server system — they are milestones of the systems they touch, not of the VM. Contract to write before coding
(like `T6HksPortContract.md`): the VM keeps retail's index-based variable pools (`scrVarGlob` object / child value
arrays, free lists, refcounts) so iteration order, `getarraykeys`, thread / notify order and error text match; code
positions are offsets into the loaded object buffer (the contract must first verify that no script-observable
behaviour depends on a heap address — verified, `T6GscVmContract.md`); builtins bind by the t6mp table (name, min / max args, dev
flag, handler address) and unported handlers are loud traps naming the t6mp address (the `HksNatives` pattern).

**A2 — Port BG pmove 1:1 (not Ferrite CharacterMovement).** Movement feel, prediction and many GSC checks
(`isonground`, `ismantling`, `getstance`, `issprinting`) read the retail `playerState_s` that pmove writes; T6
player traces are capsule GJK traces against brush vertices (`PM_playerTrace` 00846d50 -> `gjk_player_trace`
00853d20, `T6WorldCollision.cs`), which the engine's capsule sweep over the same convex brushes reproduces
geometrically. The engine side therefore needs a **generic** "game-driven pawn movement" feature (§4 S1), not a
T6-specific mode; `WalkingCharacter` (UE CharacterMovement with the retail hull) stays until the pmove milestone.

**A3 — The T6 server game is an authoritative C# simulation owned by the project; clients only see snapshots.**
`level_locals_t`, `gentity_t[1024]`, `gclient_t`, `playerState_s`, the 20 Hz `G_RunFrame` (accumulated from the
GameMode's fixed step) and the usercmd-rate `ClientThink` are ported with their t6mp / server banners; Ferrite
supplies collision queries, rendering of entities, input, time and possession. **Decision (user, 2026-09-26): host +
bots first, real players next — no single-process shortcut.** The design therefore keeps retail's server / client split
from day one, with the transport as the only thing that changes when SDK replication (S8) lands:
- Server side (authority): `SV_*` + `G_*` + the server GSC instance (0). Clients reach it only through usercmds
  (`usercmd_s`: serverTime, buttons, angles, movement) and client commands (`menuresponse`, `team` ...), exactly the
  retail inputs; the local player is client 0 over the same path, bots are fake clients (`SV_AddTestClient` /
  `bot*`), as in retail.
- Snapshot building: `SV_BuildClientSnapshot` (visibility, `entityState_s`, `playerState_s`, `clientState_s`,
  `MatchState`), configstrings and reliable server commands (`SV_SendServerCommand`, e.g. the team-score `i` command)
  are ported as the replication payload, per client.
- Transport seam (`ISnapshotTransport`, project module): today a loopback that hands each client its own snapshot /
  configstring / server-command stream (no shared objects); later the SDK's replication (S8) or retail netchan over
  the SDK socket. The cgame side (`CG_*` prediction, the client GSC instance 1, the LUI HUD) consumes only that stream:
  the project's `ILuiCodCgameSource` reads the client's received snapshot, never `gentity_t`.
- Prediction: the client runs the same BG pmove over its predicted `playerState_s` (retail `CG_PredictPlayerState`),
  so remote play needs no redesign.
Opponents first come from retail bots, which are server-side — how the reference reached its full-match milestone
(`BO2:docs/STATUS.md`: 12-bot TDM on mp_nuketown_2020 ending on the score limit).

**A4 — Placement.** Format and runtime pieces that ZM would reuse go in the plugin: the GSC VM (`Source/T6Content/Gsc`,
namespace `T6.Content.Gsc`, headless-testable like Hks), the builtin catalog, the script inventory. Game rules
(`bg_*`, `g_*`, builtin handlers, the project's cgame source) go in the project module
(`Source/BlackOps2CSharp`, namespace `T6.Game`), which registers handlers into the VM's builtin table.

**A5 — Generic engine features only, UE-mirrored** (§4). BO2 contents masks map onto UE collision channels / object
types and physical-material surface types that the provider emits; nothing T6-named enters the engine.

## 4. Missing generic SDK features (engine work, each mirrors a real UE API in `E:\UnrealEngine`)
| id | feature | UE reference | needed by |
|---|---|---|---|
| S1 | game-computed pawn movement: a pawn / movement component whose location, velocity and view the game sets each step with sweep-and-slide primitives (`SafeMoveUpdatedComponent`, `SlideAlongSurface`, teleport) | `GameFramework/PawnMovementComponent.h`, `CharacterMovementComponent::PhysCustom` (`MOVE_Custom`) | G3 pmove |
| S2 | line / shape traces by channel + object-type filtering, multi-hit, ignore lists, `HitResult.PhysMaterial` (surface type) / hit component / `BoneName` / face index | `Engine/HitResult.h`, `UWorld::LineTraceSingleByChannel` / `SweepMultiByChannel`, `ECollisionChannel`, `UPhysicalMaterial::SurfaceType` | G3, G5 |
| S3 | provider-emitted collision metadata: per-brush / per-triangle surface type and collision channel responses (a WJ01 extension, `FerriteProviderContract.md` "not expressible today") | `FBodyInstance` collision profile, `EPhysicalSurface` | G3, G5 |
| S4 | multiple players in one session: `RestartPlayer`, `PostLogin`/`Logout`, AI-controlled players (bots) with PlayerStates, pawn possession per controller | `AGameModeBase::RestartPlayer`, `AController::Possess`, `AAIController` | G4 |
| S5 | actor spawn / destroy / attach from C#, skeletal-mesh components with pose evaluation and bone / socket transforms (server-side too, for hit tests) | `UWorld::SpawnActor`, `USkeletalMeshComponent`, `UAnimInstance`, `GetSocketTransform` | G5, G6 |
| S6 | damage framework as a generic plumbing layer the game may use or bypass (BO2's damage rules stay in `G_Damage` + GSC) | `UDamageType`, `Object::TakeDamage`, `UGameplayStatics::ApplyPointDamage` / `ApplyRadialDamage` | optional |
| S7 | positional sound | `UGameplayStatics::PlaySoundAtLocation` / `SpawnSoundAttached` | G6 |
| S8 | replication for C# actors / GameState / PlayerState (listen server + remote clients) | `NetDriver`, `FE_REPLICATE`, RPCs | G8 |

### 4.1 What the BO2 port needs from S1-S3 (approved 2026-09-26; built by the engine agent, generic, UE-shaped)
The game code (G2 / G3) will call these; T6 names below say what they serve, the engine API must not contain them.
- **S1 game-driven pawn movement.** A possessed pawn without CharacterMovement physics whose transform the game owns:
  per fixed step (and per input frame, see below) the game sets location (teleport, no sweep: pmove already
  collided), velocity (for interpolation / animation / later replication) and control rotation with roll (T6 view
  angles are pitch / yaw / roll; `PM_UpdateViewAngles`, the view kick). Capsule size and eye height changeable at run
  time with no floor correction (stance: stand 70 / crouch / prone hull heights and view heights change every frame
  during transitions, `BG_*` view height lerp). The camera must be able to follow a game-supplied eye position and
  view angles each rendered frame (cgame prediction interpolates between 50 ms server frames). Input: raw per-frame
  axis / button state and the frame's msec, so the game can build retail `usercmd_s` at the client frame rate (not
  only the fixed step). UE shape: `UPawnMovementComponent` subclass / `MOVE_Custom` with `SetActorLocation(teleport)`,
  `AController::SetControlRotation`, `UCapsuleComponent::SetCapsuleSize`.
- **S2 traces.** `LineTrace` and `Sweep` (capsule, box = axis-aligned mins / maxs, sphere) single and multi, by
  channel / object-type query params with an ignore list (retail `passEntityNum` and its owner), returning: blocking
  flag, `Time` (retail fraction, 0..1), `StartPenetrating` **and** "all solid" (the whole sweep stayed inside:
  retail `allsolid`), impact normal, impact point, hit actor / component id (-> entity number), the hit body's
  collision **object type / channel bits** (retail `cflags` contents), its **surface type** and the surface's
  per-face flags (retail `sflags`: surface type index + ladder / no-steps / no-impact bits), bone name for skeletal
  hits (G5). Plus a point / shape overlap query returning the union of contents at a point (retail
  `SV_PointContents` / `CM_PointContents`: water, player clip, ladder volumes). Tolerance: a documented skin width;
  retail's player trace is GJK capsule vs convex brush vertices, so the engine sweep over the same convex hulls is the
  intended match (the port will measure differences against retail traces).
- **S3 provider collision metadata.** Per collision body / convex / triangle, the provider emits a surface type
  index (UE `EPhysicalSurface`, 0..62, the provider owns the names) and a 32-bit game "contents" word (UE: object type
  + channel responses; the provider supplies its own mapping table, e.g. T6 contents SOLID 0x1, GLASS 0x10,
  PLAYERCLIP 0x10000, water, ladder) and optional per-face flag bits; volumes (water) as overlap-only bodies; brush
  submodels (T6 `cmodels[n > 0]`: doors, script brush models) as movable bodies attached to actors the game can move.
  Today the provider drops everything but player-solid geometry (`T6WorldCollision.cs`), so G3 cannot start its
  surface-dependent paths (ladders, water, glass, footsteps, bullet penetration) until S3 exists.

## 5. Phased plan (milestones, dependencies, parallel lanes)
Sizes: S ≤ 1 agent-day, M 2-3, L ~1 week, XL multi-agent. Every item follows the HKS rules: 1:1 transcription with
t6mp / server banners, loud traps, headless tests in `T6ContentTests`, 0 warnings.

- **G0 — GSC foundation data (S, landed with this doc: §6).** `GSC_OBJ` reader, the builtin tables generated from
  t6mp with their lookup chains, the resolver's builtin arm as a headless report, the TDM import closure.
- **G1 — GSC VM core (XL, 3-4 agents in parallel after the contract).** Contract doc first (A1). Lanes:
  (a) script strings `SL_*` + `scr_const` (`cscr_stringlist`, `scr_const`); (b) variables / objects / arrays / GC
  (`cscr_variable`); (c) loader + linker (`Scr_LoadScriptInternal`, `GscObjLink`, `GscObjResolve`, animtrees);
  (d) `VM_Execute` + threads / notify / waittill / endon / wait, `Scr_ExecThread`, `Scr_RunCurrentThreads`, error
  paths. Acceptance: every loaded MP object loads and links (GscObjResolve 004c4bd0 with its script arm 00570760)
  with retail's messages (G0 pins the builtin arm's: one dev refusal, two over max_args); a scripted headless run of `common_scripts/utility` helpers; opcode coverage report.
  Depends on G0. Independent of every engine item.
- **G2 — Server game skeleton (L).** `level_locals_t`, `gentity_t`/`gclient_t`/`playerState_s` layouts (generated from
  `ghidra_types.h` like `HksLayout.g.cs`), `G_InitGame` / `G_RunFrame` / `SV_RunFrame` 50 ms cadence on the
  GameMode tick, `ClientConnect` / `ClientBegin` / `ClientSpawn`, the entity / client script fields
  (`g_client_fields`, `g_entity_fields`), the `CodeCallback_*` dispatch, `g_gametype` / gametype settings
  (`ComGametypeSettings` exists), configstrings + the snapshot the cgame reads (project `ILuiCodCgameSource`).
  Depends on G1 (a)+(b) for script objects. Parallel with G3. Order to keep (the GSC linker and VM rely on it):
  `SV_SpawnServer` sets `com_sv_running` before `G_InitGame` loads the server scripts (`IGscHost.com_sv_running`,
  `T6GscVmContract.md`).
- **G3 — BG pmove (L, 2 agents).** `Pmove` / `PmoveSingle` / slide-move / jump / mantle / sprint / stance / ladders /
  view angles, `PM_playerTrace` over S1+S2, then cgame prediction. Depends on S1, S2 (S3 for ladders / glass /
  surfaces). Independent of GSC. Replaces `WalkingCharacter`. First visible fidelity win (movement feel + compass
  view angles on the HUD).
- **G4 — Builtins wave 1 + match flow (L, 3-4 agents by subsystem).** The TDM closure's builtins that do not need
  weapons / vehicles: math / string / array / dvar / table, spawn + influencers (`g_spawnsystem_mp`), hud elems,
  objectives, match state (`setgameendtime`, `setteamscore`, `setmatchflag`, `exitlevel`), players / teams, stats DDL
  (offline), bots (`addtestclient`, `bot*` nav + combat). Runs `_globallogic` from the NOT RETAIL stand-in (§1.4).
  Milestone: system-link TDM on mp_raid, local host + retail bots, retail timer / score limit / teams / spawns on the
  HUD. Depends on G1, G2; S4 for bot pawns.
- **G5 — Weapons and damage (XL).** `bg_weapons*`, `PM_Weapon`, `FireWeapon` / `Bullet_Fire` / penetration, missiles
  and grenades, `G_Damage` / `player_die`, server-side DObj pose + hit locations, weapon builtins, loadouts from the CAC
  state. Depends on G3, S2, S5. Can start (data + BG weapon state machine) in parallel with G4.
- **G6 — Presentation (L, parallel).** Player / weapon models and animation (`bg_animation`, viewmodel), fx,
  sound (S5, S7), killcam, obituaries into `setupGameMessages`.
  Models and animation: `T6ModelAnimScope.md` (formats, extraction through KJ01 / AJ01, the S5 skeletal-mesh SDK request,
  the game-side animation layer).
- **G7 — Killstreaks, gametypes beyond TDM, perks, wager / league (L-XL).** Vehicle / helicopter / turret builtins,
  remaining gametypes (they are already data once G4 exists).
- **G8 — Networking (XL, engine + game).** S8, then SV snapshots / client delta over the SDK's transport; until then
  system link is host + bots only.

Critical path to the first faithful match: **G0 -> G1 -> G2 -> G4** (with the `_globallogic` stand-in), with G3 and S1/S2 in
parallel, G5 after. Engine lanes S1-S3 can start now, owned by engine agents (avoid the CSM and UI3D agents' files).

## 6. First slice delivered with this doc (G0)
Why G0 and not a TDM match flow: every HUD field still missing is written by GSC (§1.5), the match flow lives in
`_globallogic.gsc`, which the install does not ship (§1.4), and the VM does not exist yet — a hand-written TDM would
be the forbidden guess. G0 is the faithful foundation every later lane needs:
- `Tools/generate_gsc_builtins.py` -> `Source/T6Content/Gsc/GscBuiltins.g.cs`: the 14 retail builtin tables (2,068
  entries: name, constId, min / max args, t6mp handler address, dev type), each located through its t6mp lookup
  (table base and bound read from the lookup's code).
- `Source/T6Content/Gsc/GscBuiltins.cs`: the lookups the resolver asks, transcribed with t6mp banners:
  `Scr_GetFunction` 00659130 (+ 005a5640), `Scr_GetMethod` 0056b290 and its eight-link chain, `CScr_GetFunction`
  005dd610 (+ 006ff1b0), `CScr_GetMethod` 00604cf0 (+ 00483a40).
- `Source/T6Content/Gsc/GscObj.cs`: `GSC_OBJ` / `GSC_EXPORT_ITEM` / `GSC_IMPORT_ITEM` reader over a `ScriptParseTree`
  buffer, with the resolver's import cases (flags & 0xf: reference / call / thread / method / method thread; 0x10 dev).
- `T6ContentTests gsc <install> [map]` (GscCommand.cs): parses every loaded object, runs the builtin arm of
  `GscObjResolve` (dev refusal, too many parameters, below min_args -> unresolved external, with the retail message
  texts), lists the script arm's missing namespaces and the TDM closure. Result on this install with mp_raid: 323
  objects parse; 5,483 builtin call sites resolve; one dev refusal and two over-max calls (pinned, §1.3); TDM closure
  133 files missing only `maps/mp/gametypes/_globallogic.gsc`; 294 functions + 467 methods; "gsc checks passed".

## 7. Decisions (user, 2026-09-26) and what remains open
1. `_globallogic.gsc`: NOT RETAIL stand-in (§1.4) until retail bytes are found; no public retail object exists as of
   2026-09-26. Open: capture the FFOTD zone from a live Demonware session to replace it.
2. GSC VM memory model: index-based pools, code positions in the loader's zone address space — verified not
   script-observable; recorded in `T6GscVmContract.md`.
3. Networking: host + bots first; G2 / G4 are built authoritative + snapshot-fed so S8 drops in (A3).
4. S1-S3 approved and assigned to an engine agent; this port's requirements are §4.1.
