# T6 HUD data path port (lane G4) -- ledger

Scope: `T6GameplayScope.md` 1.5 / 5 (G4) and `T6FrontEndScope.md` "In-game HUD". Lane G4 ports the server-side GSC builtins
of the HUD family (hud elems, objectives, game messages, client HUD builtins), the client's matching state (configstrings,
server commands, hud elem / objective / message state the LUI cgame model reads) and the special 2D shader of the
horizontal compass. Rules: 1:1 with retail (t6mp is the byte-level source; the BlackOps2 reconstruction is the guide and
carries known decompiler defects, `T6GscVmContract.md` "Verification technique"), loud traps for untranscribed paths,
address banner `// ===== t6mp XXXXXXXX: Name (server YYYYYYYY) =====` above every function.

Files (new files only; shared-file hunks are listed under "Hunks outside the lane's files"):

| side | file | content |
|---|---|---|
| server | `Source/BlackOps2CSharp/Server/GHud.cs` | g_hudelems global (t6mp 021c5140, 1116 x 0x88), `RegisterHud()` |
| server | `Server/GHudElem.cs`, `Server/GHudUpdate.cs` | hud elems: alloc / free, fields, HECmd_* methods, per-client update |
| server | `Server/GObjective.cs` | `objective_*` builtins, level.objectives, G_UpdateObjectiveToClients |
| server | `Server/GHudMessages.cs` | iprintln / announcement / setclient* / luinotify ... |
| client | `Plugins/T6Content/Source/T6Content/LuiCod/GHud*.cs`, `LuiCodCgame.Hud.cs` | configstrings, server commands, hud elem / objective / message state |
| shader | `Ferrite/LuiSpecialShaders.cs` (+ `Tools/transcribe_ps4.py` data) | sw4_2d_tick_mark_gauge |

## Status (2026-10-02)

Server: hud elems, objectives, game messages / client HUD builtins, stats gates, match state, the client-field system are ported with rig
suites (`BlackOps2CSharpTests hud <install> rig matchstate hudelem hudelem-oracle objective messages stats clientfields`) and unicorn
replays of t6mp's own handlers (hud elems 874 cases, client fields 821 steps). Client: configstrings, server commands, the snapshot receiver,
objectives, team scores, minimap, LUI notify / client dvars / script menus, and the native 2D hud elem pass (layout, text and picture
emission, string / material elems) are ported (`T6ContentTests hud-client`, `hud-draw`: 3098 checks). Shader sw4_2d_tick_mark_gauge done.
Open: the G2 transport (nothing feeds `LuiCodCgameHudState` yet, so the live HUD still shows the generic `GameStateCgameSource` values), the
weapon gates of the draw pass (G5), the clock / perk / waypoint hud elem types, the console message buffer, obituaries, a live mp_raid check.

## Connected (2026-10-02, after G2's transport landed)

Applied: `CgameSnapshotFeed.Parse` also keeps the raw playerState / MatchState images (`LuiCodPlayerState.image`, `LuiCodMatchState.image`,
GHudClientFields.cs) so the client-field system reads received words (`ImageWords`: world set over the match state image, toplayer /
allplayers over the ps image); `HudElem_ClientDisconnect(ent)` in ClientDisconnect (SvClient.cs); `G_UpdateObjectiveToClients` /
`G_UpdateHudElemsToClients` / `G_PopulateMatchState` were wired by G2 in G_RunFrame; the host frame runs the hud elem passes
(`LuiCodHost.Hud.cs`, called in the CA_ACTIVE frame after the visibility bits) and REPORTS ONCE that it does not run while the weapon gates
(`hudDraw.Gates`) or the view environment (`HudViewEnvironment`) are not supplied. Round trip proof: rig suite `roundtrip` (server hud elem,
objective, team score, world client field and configstring -> loopback -> CgameSnapshotFeed -> LuiCodCgameHudState -> cg state).
Findings: `G_UpdateObjectivesForClient` belongs to the spectator-follow path (SV_GetClientPlayerState 0055f370, caller 0044b2e0 in ClientEndFrame),
not the snapshot builder; `HudElem_DestroyAll` has no call position yet (G_ShutdownGame / restart / G_LoadGame, callers 0040dd00 / 0040dfc0); structure
problem for G2: the gamestate does not carry the client's current reliable sequence (the receiver starts at 0 while `client_t.reliableSequence` keeps
counting across slot reuse: CL_CGameNeedsServerCommand traps "past the received commands").
`lui-cod` (r_applyPicmip 007751b0) and `lui-render frame` (49 vs 57 elements) fail identically at f09a59b9, before any G4 commit. (`lui-cod` is green since the video options' commands landed: `r_applyPicmip` 007751b0 and `vid_restart` 006e4fd0, `LuiCodCmd.Client.cs`.)

## G2 hooks the lane needs (server game, `Server/*` is G2's)

(filled in as the lane lands; every entry names the touchpoint, the retail position and the lane function to call)

- Hud elems (S1, `GHudElem*.cs`, `GHudUpdate.cs`):
  - `GFields.cs` `Scr_GetObjectField` / `Scr_SetObjectField` case 1 -> `Hud_GetObjectField(entnum, offset)` / `return Hud_SetObjectField(entnum, offset)` (APPLIED in the working tree by S1, 2 lines; they replace the two "hud elems are not ported" traps).
  - `G_RunFrame` (`GMain.cs`, the `PortOmitted(0x00549220, "G_UpdateHudElemsToClients"...)` line, retail 00647547, after G_UpdateObjectiveToClients, before ClientEndFrame): call `G_UpdateHudElemsToClients()`.
  - `ClientDisconnect` (retail `HudElem_ClientDisconnect` 00701090, called with the leaving client's gentity): call `HudElem_ClientDisconnect(ent)`.
  - game shutdown / restart (retail `HudElem_DestroyAll` 004a5660, callers 0040dd00 / 0040dfc0 / 0041f150: G_ShutdownGame and the map restart paths): call `HudElem_DestroyAll()`. `G_InitGame` needs nothing (g_hudelems is .bss, mapped zero on first use).
  - `ps.hud` (client + 0xbfc current[31], + 0x1b00 archival[31], hudelem_s 0x7c each) is what the snapshot builder must copy into the snapshot's playerState (the cgame side draws from it).

- Stats (S3): no hook: `RegisterStats()` is called by `RegisterHud()` (GHud.cs). To lift the online traps G2/lane Live need the Demonware
  stats buffers (`svs.clients[n] + 0x40298 / 0x4c6b8 ...`, g_statsDDL).
- Consolidated list of what G2 must call (all public on `T6ServerGame`, none applied except where a section says so):
  `RegisterHud()` (applied, GScrBuiltins.cs); `G_UpdateObjectiveToClients()` then `G_UpdateHudElemsToClients()` at the G_RunFrame positions
  00647542 / 00647547; `G_PopulateMatchState()` at 00830f60's call position (G_RunFrame, after SaveRegisteredItems);
  `HudElem_ClientDisconnect(ent)` in ClientDisconnect; `HudElem_DestroyAll()` at shutdown / restart; `G_UpdateObjectivesForClient(n, ps)` and the
  copy of `ps.hud`, `ps.objective`, `level.matchState` (incl. worldFields[8]) and the client-field words into the snapshot; BG_InitClientFields /
  BG_FinalizeClientFieldRegistration in G_InitGame (applied, GMain.cs, S4). Client side: the snapshot transport calls `LuiCodCgameHudState`
  (`ReceiveGamestate`, `ReceiveServerCommand`, `ReceiveSnapshot`, section C1) and the host calls `DrawHudElems` (section C2).

## Hunks outside the lane's files

(every shared-file hunk, with the commit that carries it)

- `Source/BlackOps2CSharp/Server/GFields.cs` (G2): `Scr_GetObjectField` / `Scr_SetObjectField` case 1 call `Hud_GetObjectField` / `Hud_SetObjectField` (S1, 2 lines, replacing the "hud elems are not ported" traps).

## Ported functions (ledger)

Columns: t6mp address, server address, function, file, evidence (O = oracle/unicorn run, D = disassembly read against the
reference, T = headless test).

| t6mp | server | function | file | ev |
|---|---|---|---|---|
| 00845760 / 00845920 | ? | getdstat / getdstatarraycount (gates -> int 0; path walk 00628b30 -> trap 00628b92) | GStats.cs | D, T |
| 008459d0 / 008469b0 | ? | setdstat / adddstat (scr_disableSetDStat, 006ec760 gates) | GStats.cs | D, T |
| 008467a0 / 00846870 (via 00846970, 00846990) | ? | addplayerstat / addplayerstatwithgametype / addgametypestat | GStats.cs | D, T |
| 00846a60 / 00846c00 / 00846f50 | ? | addbonuscardstat / addweaponstat / trackweaponfirenative (online-game gates) | GStats.cs | D, T |
| 00845e40 | ? | updatestatratio | GStats.cs | D, T |
| 00826ce0 | ? | incrementplayerstat (online + sv_running gate) | GStats.cs | D, T |
| 0083f320 / 0083f260 / 0083f4b0 | ? | registerxp, XP entry writer, hash lookup | GStatsRank.cs | D, T |
| 00847250 / 008462d0 | ? | addrankxp / addrankxpvalue (offline arms; popup / online arms trap) | GStatsRank.cs | D, T |
| 00829850 | ? | setrank | GStatsRank.cs | D, T |
| 00840580 | ? | uploadstats (checks; uploads trap) | GStatsRank.cs | D, T |

## Gaps

(documented loud traps and PORT-OMITTED items, with their t6mp address)

- Stats: the Demonware stat buffers are not modelled (LiveStats.cs): every arm past the session gates traps
  (00628b92 MoveToStatPath, 008463d0 AddPlayerStat, 00607480 / 00840230 addbonuscardstat, 00846c83 addweaponstat,
  00846fd6 trackweaponfirenative, 00845f93 updatestatratio, 006cbc50 incrementplayerstat, 006bde00 / 006bde26 rank xp).
  addrankxp traps for a weapon parameter (0062c7f0, G5), the popup arm (00847402) and the score-event arm (0084747f).
  Not ported (lane E/client profile, not server stats): setlocalprofilevar/arrayvar, getlocalprofile* (576cc0, 54cb60,
  517960, 5ea690, 628c00, 521150, 56dff0). getsessstat / setsessstat family = the shared stub 00909e90 (registered by lane E).

## Stats

How retail holds stats (t6mp, measured): no DStat/session-stat buffer in `gclient_t` or `level`. A client's stats live in
the Demonware-fed LiveStorage buffers (`svs.clients` 0291c0c0 + n * 0x4e180, derived tables at +0x40298 / +0x4c6b8,
`ddl_mp/stats.ddl` as `g_statsDDL` 02f5ef1c, see `LuiCod/LiveStats.cs`); the same shapes serve the client UI. Every stat
builtin gates on the session first (`sSessionModeState` 02562ac4: bit 1 system link, bit 2 online, bit 3 private; `sGameModeState`
02560890): getdstat / getdstatarraycount answer 0 for session bit 1 or game mode bit 2; setdstat / adddstat gate on dvar
`scr_disableSetDStat` (025e4588) and 006ec760 (online public); addplayerstat / updatestatratio / addplayerstatwithgametype
on `scr_disableStatTracking` (02562b6c) and 006ec760; addbonuscardstat / addweaponstat / trackweaponfirenative on
0043e970 (online) and 0052f750 (private online). So a system-link or offline listen server never touches a buffer.
The dedicated-server reference builds the same paths; t6mp differs in small ways found while reading (setrank stores
at client + 0x5558 / 0x555c; the XP table is sorted by hash with duplicates after). `registerxp` entries are
`{hash, value, flags}` (bit 0 = 3rd parameter, bit 1 = popup, bit 2/3 = mp/scoreinfo.csv columns 7/8, bits 4..10 = 5th,
bits 11..19 = score-info row); rig suite: `BlackOps2CSharpTests hud <install> stats`.

## Shader: sw4_2d_tick_mark_gauge (horizontal compass, pitch meter)

| t6mp program | materials | file | ev |
|---|---|---|---|
| `pimp_shader_sw4_2d_tick_mark_gauge_ea6e8722.hlsl` (ps_4_0, 8 instr., DXBC 32539162...) | hud_horizontal_compass_minimap, hud_pitch_meter (alpha blend) | `Ferrite/LuiSpecialShaders.cs` `TickMarkGauge` | O: `verify_ui_shaders` bit-identical on D3D11 WARP (retail / transcribed / UI-material compile, 0/262144 differ), 1-ulp mutation detected |
| `pimp_shader_sw4_2d_tick_mark_gauge_d6dbe6b9.hlsl` (ps_4_0, 10 instr., DXBC 837c40dd...) | hud_horizontal_compass_white (additive) | `TickMarkGaugeWhite` | O: same |

Binding: cb1[23] = scriptVector0 (code constant 0xa9; x scale, y offset of u), t0/s1 = TickMarkMaterial (material sampler state 0x42),
inputs v0 = colour, v1 = uv; transcribed by `Tools/transcribe_ps4.py` (driver bindings `cb1[23]=scriptVector0,t0=TickMarkMaterial,s1=TickMarkMaterial`).
Both materials resolve as `Special` (`lui-canvas find-ps <install> <dir> tick mp_raid`, which also dumps the zone programs). No engine change.
Open: live check on mp_raid with a moving view yaw (the strip scrolls with scriptVector0.y); the in-game headless frame draws it with no report.

## S2: objectives, messages, client HUD builtins (server)

Files: `Server/GObjective.cs`, `GObjectiveUpdate.cs`, `GHudMessages.cs`, `GHudHints.cs`, `GHudMap.cs`, `GMessageString.cs`;
suites `hud ... objective messages` (116 checks). Evidence D = t6mp disassembly read in full; T = rig suite. t6mp differs from
the reference: objective state codes (empty 0, active 1, invisible 2 via 006ddf50); G_UpdateObjectivesForClient tests word +0x22
(name) not teamMask.

| t6mp | function | ev |
|---|---|---|
| 0084bf10..0084c780, 0085ac10/60, 0085acb0, 0084c730 | objective_add/delete/state/icon/position/onentity/clearentity/setvisible*/setinvisible*/setplayerusing/clearplayerusing/clearallusing/setsize/setprogress/setgamemodeflags/getgamemodeflags/team/visibleteams | D,T |
| 0084be90 | SetObjectiveIcon | D,T |
| 00443170 | Scr_GetEntity (public) | D |
| 004fde40 / 0059c2c0 | G_UpdateObjectiveToClients / G_UpdateObjectivesForClient (public) | D,T |
| 00475cb0, 00847ca0, 00521e60 | Scr_ConstructMessageString (public), Scr_ValidateLocalizedStringRef, CS_DisplayName | D,T |
| 0083ccb0/0083cd10, 00826530/008265b0 | iprintln(bold), player.iprintln(bold) | D,T |
| 00853a70, 00853c50, 00852210, 00852270 | allclientsprint, clientprint, announcement, clientannouncement | D,T |
| 00852110/00852190, 008522e0, 00852380, 008523d0 | setwinningplayer/team, getteamscore, setclientnamemode, updateclientnames | D,T |
| 00853700/20/70/30, 00855650..008556d0, 00853ad0..00853bd0 | rounds, initialplayers, bombtimer, talkflag, spyplane/satellite, vote cs | D,T |
| 008274d0..00827650 (13), 00827670, 00827840 | setclient* via 008273f0, thirdperson, uivisibilityflag | D,T |
| 00842210/00653b70/00858170 (63e250) | luinotifyevent, to spectators | D,T |
| 00825b10/30, 00825cf0, 00825d70 | openmenu(nomouse), closemenu, closeingamemenu | D,T |
| 00853640 | setplayercurrentstreak | D |
| 0084b990, 0084baf0, 0084bc00, 0085aad0 | setcursorhint, sethintstring, sethintstringforperk, setrevivehintstring | D |
| 008552a0, 008554d0, 00854330, 008552c0 | setmapcenter, setminimap, getgametypeenumfromname, setdemointermissionpoint (omitted) | D |

### Server commands (SV_GameSendServerCommand, type in parens; clientNum -1 = all)
`; "<text>"` iprintln (0), `< "<text>"` iprintlnbold (0), `O "<text>"` print (0), `) "<text>" <int>` announcement (0),
`^ <setting> "<value>"` client setting (1; 0 aimlock, 1 ammocounterhide, 2 cgobjectivetext, 3 compass, 4 drawtalk, 5 fov,
6 hudhardcore, 7 sprinttime, 8 miniscoreboardhide, 9 numlives, 10 pushamount, 12 scriptmainmenu, 14 thirdpersonangle),
`N <menu>[ 1]` open menu (1), `M` close menu (1), `@` close ingame menu (1), `D <event> <n>[ args]` LUI notify (1),
`i <team> <score>` (G2), `2 <idx> <cs>` configstring (G2).

### G2 hooks needed
`G_UpdateObjectiveToClients()` at G_RunFrame (t6mp 00647542, replaces the PortOmitted); `G_UpdateObjectivesForClient(n, ps)`
from the snapshot builder; the objective reset at G_InitGame 006aa200 (memset level+0x...: objective array 0x380 bytes at 02421f98
is a separate game array: not level.objectives -- unverified, left unported).

### Gaps (loud traps)
obituary 0084c8d0 / reviveobituary 00473d30 (G_TempEntity 006e8150, weapons G5); setcursorhint HINT_WEAPON (006f80f0, G5);
setclientprofilevar 008276e0 (profile name table 0040f410); closeingamemenu integrity stub 00668d20 omitted.
Not done: setobjectivepointstatus/setplayercurrentobjective (shared empty stub 00909e90 in retail), setteamhasmeat (lane G).
Structure note: playerState objective copy is byte-copy of 0x30 records; the client read model (LuiCodObjective) needs the snapshot
transport to carry ps.objective -- client fork.

## S1: hud elems (server)

Files: `Server/GHudElem.cs` (g_hudelems alloc / free / defaults / lerps, the constructors), `GHudElemFields.cs` (the 28-entry
field table callbacks), `GHudElemMethods.cs` (the 29 HudElem methods), `GHudUpdate.cs` (the per-client playerState update),
`GHudElemTests.cs` (rig suites `hudelem` and `hudelem-oracle`), `GHudElemOracle.g.cs` (`Tools/hudelem_oracle.py --emit-cs`).
Run: `BlackOps2CSharpTests hud <install> hudelem hudelem-oracle`.

| t6mp | server | function | ev |
|---|---|---|---|
| 00495cf0 / 005328b0 / 004e2f40 / 005aaea0 / 0042fe20 | 00597190 / 00597220 / 00597340 / 005972c0 / 00597200 | newhudelem / newclienthudelem (= newdamageindicatorhudelem) / newteamhudelem / newscorehudelem / newdebughudelem | D, T |
| 0061a970, 006c8db0 | 00595830 | HudElem_Alloc, the class-1 object push | D, T |
| 0082ca20 | 00595770 | HudElem_SetDefaults (not the same member set as Alloc) | D, O |
| 005276f0 / 004a5660 / 00701090 / 00495670 | 00595930 / 005959c0 / 00597100 | HudElem_Destroy (inlined in the server), DestroyAll, ClientDisconnect, FreeConstStrings | D, T |
| 00553da0 / 00471c40 | (inlined) | BG_LerpHudColors / font scale lerp | D, O |
| 006644a0 / 00554360 | 00597090 / 005f3b60 | Scr_GetHudElemField / the setter dispatch (`Hud_GetObjectField` / `Hud_SetObjectField`) | D, T |
| 0082cc30..0082e050 (28 fields: label, fontscale, font, alignx/y, horz/vertalign, color, alpha, glowcolor, glowalpha, archived, ui3dwindow, fontstyle3d, 12 flag bits) | 00595c40..00597070 | HudElem_Set* / Get* (HudElem_SetEnumString 0082cae0) | D, O (all but label: istring through G_LocalizedStringIndex, T) |
| 0082e070 clearalltextafterhudelem, 0082e0f0 cleartargetent, 0082e140 setvalue, 0082e1d0 reset, 0082e210 destroy, 0082e260 setplayernamestring, 0082e2f0 setgametypestring, 0082e3a0 setmapnamestring, 0082e440 settext, 0082e4f0 setshader, 0082e600 settargetent, 0082e650/930/950/970/990 settimer family, 0082e740/9b0/9d0 setclock(up), 0082e9f0 setwaypoint, 0082eab0 setperks, 0082eb00 fadeovertime, 0082ebf0 changefontscaleovertime, 0082ece0 scaleovertime, 0082edf0 moveovertime, 0082eef0 setpulsefx, 0082f020 setcod7decodefx, 0082f100 setredactfx, 0082f210 settypewriterfx, 004c1f30 gettextwidth, 00909e90 setwargamedata (shared stub) | 00597xxx / 00598xxx | HECmd_* | D, O (all numeric / text-free ones), T (the rest) |
| 00549220 / 005446c0 | 005a3de0 / 00598f90 | G_UpdateHudElemsToClients / HudElem_UpdateClient (the unrolled 4x loop = one loop over 1116) | D, T |
| 004231f0, 0085a750 (names only) | | Scr_GetGameTypeNameForScript over `maps/mp/gametypes/_gametypes.txt` | D, T |

Evidence: `D` = the t6mp function read in full against the reference (differences below); `O` = `Tools/hudelem_oracle.py` runs
t6mp's own callbacks / methods in unicorn on a hand-built script stack and hud elem (x87 control word 0x27f) and the port
replays the same 874 cases (colour / alpha clamps and rounding, every timer / clock / over-time float, the fade / font
lerps in progress, the pulse sound id wrap, the enum and flag fields, the error texts): 0 mismatches
(`hudelem-oracle`); `T` = `hudelem` suite expectations worked by hand from the instructions.

Differences found between t6mp and the reference (the port follows t6mp): setplayernamestring has no Com_Printf paths
(returns for a NULL / non-client entity); setgametypestring / setmapnamestring print nothing on failure; HECmd_Destroy is
HudElem_Destroy (005276f0) + type = 0; settargetent also reads the weapon table with the entity's `s.weapon` (005846f0,
result dropped: not ported); HudElem_SetDefaults (0082ca20) differs from HudElem_Alloc (ui3dWindow, the word stores); the
over-time builtins' product is SSE `mulss` (fade / scale / move / font), the timers' and clocks' an x87 `fmul` of the double
(the double-rounded-to-float result is the same, the 0.49999999 constant differs from the 2^-30 one); newscorehudelem
(005aaea0) has no out-of-hudelems test (retail stores through NULL: loud trap 005aaed2); the colour setters clamp with
`comiss`, which passes a NaN through to the x87 store (NaN -> 0x80000000 -> byte 0).

Gaps (loud traps): `gettextwidth` on a text elem (UI font widths: trap at 00434570); `setmapnamestring` (SV_MapExists
00485f50 -> FS_ReadFile of `maps/mp/<map>.d3dbsp`, the file system is not ported: trap at 00677160); the `label` field and
`settext` use the configstrings of the server's localized-string table (G_LocalizedStringIndex, G2). Open item shared with
the VM lane: the x87 precision the retail game runs with after its D3D device exists (24-bit unless FPU_PRESERVE) would
change the timers' `(float)ms + 0.49999999` rounding for odd millisecond values; the port and the oracle use the process
default (53-bit, control word 0x27f).

## C1: client HUD data path (cgame state the LUI HUD reads)

Verified by `T6ContentTests hud-client <install>` (24 checks, `HudClientCommand.cs`) through the real in-game host; lui-canvas
loading, lui-bindings, unlockables, database, ui-assets, lui-core and gsc-builtins stay green (lui-cod stopped at the console command `r_applyPicmip` 007751b0 at the time; that command and `vid_restart` are ported since).

### The transport contract G2 must call (`LuiCod/GHudState.cs`, class `LuiCodCgameHudState`, an `ILuiCodCgameSource`)

The client never shares an object with the server game. The transport (loopback now, SDK replication / netchan later) feeds one
receiver per local client, then the host pulls it once per client frame (`LuiCodHost.CG_ProcessSnapshots_desc`):

| call | retail equivalent | content |
|---|---|---|
| `ReceiveGamestate(IReadOnlyList<string> configstrings)` | `CL_ParseGamestate` | the whole configstring table (0xaf6 slots, `Sv.cs` `sv_configstrings` as text); the gamestate pass (t6mp 00610db1) and CG_Init's `CG_SetConfigValues` (006f4d80) run at the next pulled snapshot |
| `ReceiveServerCommand(string text)` | the reliable command stream | in order, exactly the text `SV_SendServerCommand` queues (`client_t.reliableCommands`); an argument with spaces must be quoted (`^ 2 "Capture the flag"`), the tokenizer is the client's `Cmd_TokenizeString` |
| `ReceiveSnapshot(LuiCodSnapshotMessage)` | `CL_ParseSnapshot` | `serverTime`, `snapFlags`, `serverCommandSequence` (how many commands the server had queued for this client when it built the snapshot: commands up to it execute before the snapshot transitions, `CG_ExecuteNewServerCommands`), `ps` (`LuiCodPlayerState`: hud current/archival[31], objective[32], ...), `matchState` (teamScores, roundsPlayed), `clients` (`LuiCodClientStateMessage`: clientIndex, team, ffaTeam, name, clanAbbrev, rank, clientUIVisibilityFlags) |

`T6Client.ClientEngine` / `ClientDvars` expose the host's engine state to the transport glue. Setting `CgameSource` to the receiver
replaces `GameStateCgameSource` once G2's transport lands (the Ferrite generic source keeps reporting the fields it cannot source).

### Ported functions

| t6mp | reference | function | file | ev |
|---|---|---|---|---|
| 0063c1d0 | - | configstring getter (stringOffsets[index] + stringData) | GHudConfigstrings.cs `LuiCodGameState.Get` | D |
| 007e8680 | - | CL_ConfigstringModified (bad index, MAX_GAMESTATE_CHARS budget, server id of CS 3 via 00563e80) | GHudConfigstrings.cs | D, T |
| 00511420 | 004cf410 | CL_CGameNeedsServerCommand: big configstring assembly ('%' '&' and the closing quote form, BIG_INFO_STRING bound), '2', '5' (trap), 'e', 'J'/'U' (Con_ClearNotify 00639d00) | GHudServerCommands.cs | D, T |
| - | 00497ad0 | CG_ExecuteNewServerCommands (sequence loop) | GHudServerCommands.cs | D, T |
| 007d0950 | 00496e50 | CG_DeployServerCommand (jump table 007d12c4/007d121c; "Unknown client game command"; loud trap for unported cases) | GHudServerCommands.cs | D, T |
| 007d0dc0 | - | 'i' team score into cg+0x6885c | GHudServerCommands.cs | D, T |
| 007d0670 | - | CG_ConfigStringModified dispatch: 0xc, 0xd, 0xf/0x10/0x11/0x12, 0x16, 0x168..0x187, 0x423 ported; renderer/asset cases reported once ("not ported: nothing the LUI HUD reads") | GHudCgConfig.cs | D, T |
| 006966f0 | - | CG_ParseGameEndTime (cgs.gameEndTime + the game timer publication 00408ca0) | GHudCgConfig.cs | D, T |
| 0062d860 | - | map center (CS 0xd) | GHudCgConfig.cs | D, T |
| 005b10c0 | - | objective info (CS 0x168 + i: ent, offs, mat, offmat, flags) into cg+0x820e8 | GHudCgConfig.cs | D, T |
| 00610db1 / 006f4d80 | - | the gamestate pass and CG_SetConfigValues (ported parts) | GHudCgConfig.cs | D |
| 004959f0 | - | CG_ParseMinimap now reads CS 0x423 (shared hunk in LuiCodMinimap.cs) | LuiCodMinimap.cs | D, T |
| 006a9f00 | - | CG_ParseLUINotify ('D'): event name from CS 0x1e8+index, "controller", "data" int array | GHudCommands.cs | D, T |
| 007d00e0 / 007d0d24 | 004966e0 | CG_SetClientDvarFromServer ('^', dvar_cmd_t 0..14; jump table 007d0200) | GHudCommands.cs | D, T |
| 007cfea0 / 006e8cd0 | - | CG_OpenScriptMenu ('N'): CS 0x80a+index -> "popup_script_menu" {menuName, useMouse} | GHudCommands.cs | D |
| 00425b80 / 006537f0, 00575ab0 | - | CG_CloseScriptMenu ('M'), closeingamemenu ('@': UI_SetActiveMenu(lcn, 0) + "close_all_ingame_menus") | GHudCommands.cs | D |
| (reference 0049a8d0) | - | CG_SetNextSnap client-state copy: oldteam / infoValid / team / ffaTeam / clanAbbrev / name / uiVisibilityFlags into cg.bgs.clientinfo | GHudState.cs | D, T |

Model additions (`LuiCodCgame.Hud.cs`, `GHudState.cs`): `cgs.vote*`, `cgs.redCrosshairs`, `cgs.serverCommandSequence`,
`cg.serverTeamScores`, `cg.objectiveText` (+0x682cd), `cg.scriptMainMenu` (+0x68754), `cg.objectiveConfig[32]`,
`LuiCodPlayerState.hudCurrent/hudArchival/objective`, `LuiCodHudElem` (hudelem_s, 0x7c), `LuiCodObjective.CopyFrom`.

### Differences found between t6mp and the BlackOps2 reference

- The reference's client addresses (cg_servercmds_mp.cpp 004949e0 ...) are not t6mp's; the t6mp twins were found by structure.
- t6mp parses the objective configstrings (0x168..) only when they change, not at the gamestate; `ui_hud_hardcore` (dvar_cmd_t 6) has a
  NULL dvar pointer in t6mp (no instruction ever writes 029867f0), so `setclienthudhardcore` is a no-op there.
- `cg_fov` and other cheat-flagged dvars refuse a script-source set (Dvar_CanChangeValue), so `setclientfov` is a no-op without cheats.
- The client record (name / team / clan tag) travels in the snapshot, not in configstrings (CG_SetNextSnap).

### Gaps (loud traps / reported)

- Server commands not transcribed (the trap names the case address): `h` 007d09a1 (select weapon: weapon agent), `+` 007d0b6e / `j` 007d0bb2 (chat), `?` 007d0df6 (CG_MenuShowNotify 005548c0), and
  7, B, C, V, (, d, W, r, Y, p, #, 0, X, c, o, :, s, m, n, _, backslash, e/f (stats), J/U (CG_MapRestart).
- Game-message windows now retain owned translated text and render font-wrapped, timed lines using the recovered final-PC renderer. See [GameMessagePort.md](../../../Docs/GameMessagePort.md) for allocation adaptations and validation boundaries.
- Obituaries / the kill feed come from entity events in the snapshot (CG_Obituary), not server commands: needs the snapshot entity list (G2/G3).
- hud elem drawing (CG_Draw2dHudElemList and the DrawHudElem* family, reference source_part47) is not ported; the elements are carried in `ps.hud` only.
- CS cases reported as "not ported": serverinfo (0), 0x17.. pairs, 0x143.. party registry, cull dist (7), fog (0xa), time scale (0xe), vision
  sets (0x424/0x425; 0x422 is CS_NORTHYAW, ported: CG_NorthDirectionChanged 006832e0 in LuiCodMinimap.cs sets compassNorthYaw /
  compassNorth and tail-calls CG_ParseMinimap; before it the compass north stayed (0, 0), which collapsed the minimap's placement), model / fx / material / icon precaches, registered weapons (0xa81, weapon agent).
- Client-side hud_visible and the other `clientinfo` fields still come from the Ferrite generic source until the transport lands.


### C1 shared-file hunks (commits 2120bacf, bfb22e79, db30da4a)

- `LuiCod/LuiCodCgame.cs`: `LuiCodCgs` made `partial`; `LuiCodPlayerState.CopyFrom` calls `CopyHudFrom(o)` (GHudState.cs).
- `LuiCod/LuiCodMinimap.cs`: `CG_ParseMinimap_desc` parses the configstring 0x423 (was the fixed "").
- `Ferrite/T6Client.cs`: `internal LuiCodEngine ClientEngine`, `internal Dvars ClientDvars`.
- `T6ContentTests/Program.cs`: the `hud-client` dispatcher line.
- `Docs/T6FrontEndScope.md`: the G4 note in "In-game HUD".

## S4: client fields (replicated state; server builtins + shared system)

Files: `Plugins/T6Content/Source/T6Content/LuiCod/BgClientFields.cs` (the shared bg_clientfields system: registration, finalization,
bit packing, hash, value accessors; used by the server game and by any cgame bgs), `Server/GClientFields.cs` (level_bgs's system and the
eight script builtins), tests `Server/GClientFieldsTests.cs`, `Server/GClientFieldsBuiltinTests.cs`, oracle
`Tools/clientfields_oracle.py` -> `Server/GClientFieldsOracle.g.cs`. Run: `BlackOps2CSharpTests hud <install> clientfields`.

How retail keeps it (t6mp, measured with the oracle): `bgs` is a thread-local pointer (fs:[0x2c] -> tls[343aa74] -> block + 0x1a50);
the server's is `level_bgs` (0234b770) whose `pClientFields` (bgs + 4) is the 0x1ea0-byte global 023498a8. 12 sets (world, actor, vehicle,
allplayers client 3 / server 4, toplayer, scriptmover, helicopter, plane, turret, missile, zbarrier) of up to 160 fields; a field is a bit
range of one 32-bit word of the set's state record. BG_InitClientFields (00616fb0, reached through the 006a7cc0 thunk) fills each set's
words from the netfield tables by name: world = matchState.archivedState.worldFields[0..7] (MatchState + 0x14..0x30), the entity sets = the
lerp state's clientFields (entity + 4 + 0x78), allplayers (server) = playerState.entityStateClientFields (ps + 0x508), toplayer =
playerState.clientFields / clientFields2 (ps + 0x4fc / 0x500; clientFields3 is looked up and dropped, the set takes two words).
There is no storage of its own: the values live in game memory the snapshot already carries.

| t6mp | server | function | file | ev |
|---|---|---|---|---|
| 00616fb0 (thunk 006a7cc0) | 004096b0 | BG_InitClientFields | BgClientFields.cs `InitClientFields`, GClientFields.cs `BG_InitClientFields` | O |
| 0054b4a0 / 006b2ef0 / 0046b420 | 0040b2c0 | BG_RegisterClientFieldInternal (+ the float wrapper that sets min / max) | BgClientFields.cs | O |
| 004c4b30 | 0040b1f0 | BG_GetClientField | BgClientFields.cs | O |
| 0054d240 | 0040afc0 | BG_GetClientFieldVersion (does not release the interned name, as t6mp) | BgClientFields.cs | O |
| 00662370 / 00685360 | 0040a930 / 0040aa90 | set name <-> index | BgClientFields.cs, ClientFieldSet | D, T |
| 00432060 | 0040b160 | BG_FinalizeClientFieldRegistration | BgClientFields.cs | O |
| 006ae810 / 00424d90 / 005218e0 / 00690140 | 0040ae70 / 0040af80 / 0040b040 / 0040abd0 | remove obsolete, sort (I_stricmp), allocate bit space, hash (CRC-32 006b0f60) | BgClientFields.cs | O |
| 004f5cb0 / 004840e0 | 0040b530 / 0040b620 | BG_SetClientFieldIntVal / FloatVal (SSE, clamps to 2^bits, not 2^bits - 1) | BgClientFields.cs | O |
| 0044e3b0 / 00642d20 | - | BG_GetClientFieldIntVal / FloatVal (x87, double) | BgClientFields.cs | O |
| 00858400 | 005eb580 | registerclientfield | GClientFields.cs | D, T |
| 00858550 | - | GScr_GetFieldSetForEntityType (eType -> set + record) | GClientFields.cs | D, T |
| 00858640 / 00858870 | 005eb820 / 005ebb70 | codesetclientfield / codegetclientfield | GClientFields.cs | D, T |
| 00858740 / 00858950 | 005eb990 / 005ebcb0 | codesetplayerstateclientfield / codegetplayerstateclientfield | GClientFields.cs | D, T |
| 00858800 / 00858a00 | 005ebad0 / 005ebde0 | codesetworldclientfield / codegetworldclientfield | GClientFields.cs | D, T |
| 00858a60 | 005ebe60 | getclientfieldversion | GClientFields.cs | D, T |

Evidence: the oracle runs t6mp's own system in unicorn (init, 821 steps over 10 scenarios: bit packing across words, case-insensitive sort,
obsolete removal, versions, the 160-field limit, finalization twice, registration after finalization, every Com_Error text, int and
float set/get over 1..32 bits and edge values including NaN / inf and the 2^bits clamp) and the C# port replays them byte for byte.

### Differences found between t6mp and the reference

- t6mp BG_RegisterClientFieldInternal has no "Error registered client field" print for a bit count outside 1..32: it returns NULL silently.
- The setters take (system, field, data, value); the reference's `BG_SetClientFieldFloatVal` rounds with a different sequence (t6mp: `n/(max-min)*(v-min) + 0.5f`
  in SSE single precision, clamped to `(int)(float)(2^bits - 1)`, a non-positive result 0).
- `BG_GetClientFieldsHash` / `HighestVersionUsed` with their "before finalized" prints are not in t6mp (the client reads the fields directly).
- The builtins do not NULL-test the field they look up (codesetworldclientfield, the player-state pair, codegetclientfield): an unregistered
  field is a crash in retail; the port traps loudly at the builtin's address.
- GetFloatVal returns on the x87 stack (53-bit precision); the port computes in double and rounds to float like the caller's `fstp dword`.

### Interfaces for the transport (G2) and the client

- Server: `T6ServerGame.BG_InitClientFields()` / `BG_FinalizeClientFieldRegistration()` are called from G_InitGame at their retail positions
  (GMain.cs hunks below); `RegisterClientFields()` is part of `RegisterHud()`. The values are in `level.matchState` (worldFields[8]), the
  entities' lerp state (`clientFields`) and the gclient_t player state (`clientFields`, `clientFields2`, `entityStateClientFields`): G2's
  snapshot builder carries those words as part of the match state / entity state / player state it already sends; nothing else is needed.
- Client: the same `BgClientFields` class is the cgame bgs's system (`IsLevelBgs = false`: allplayers is set 3). It reads values through
  `IClientFieldWords` over the received snapshot's words. The cgame never runs the client script callbacks yet (csc is not run): the pending-callback
  machinery (BG_AddClientfieldCallbackEvent 006b9c60, BG_ExecuteClientFieldCallbacks, BG_ProcessClientFieldSet) is not ported and is
  a documented gap.

### Gaps

- BG_PerformClientFieldSort: two fields of a set whose names compare equal ignoring case would order by MSVC's qsort partitioning; the port traps
  (007954f0) instead of guessing.
- Client side: the carriers (snapshot words) and the callback processing for csc (see above).
- The x87 precision of the retail process after the D3D device exists (24-bit unless FPU_PRESERVE) would change GetClientFieldFloatVal;
  same open item as the other lanes.

### Shared-file hunks (S4)

- `Server/GMain.cs` (G2): the two `PortOmitted` lines of BG_InitClientFields (006a7cc0) and BG_FinalizeClientFieldRegistration (00432060) became
  `BG_InitClientFields();` / `BG_FinalizeClientFieldRegistration();`.
- `Server/GHud.cs` (lane): `RegisterClientFields();` in `RegisterHud()`.

## C2: client 2D hud elem pass and game-message commands

Verified by `T6ContentTests hud-draw <install>` (3073 unicorn oracle cases + 25 pass checks; `Tools/hudclient_oracle.py` runs t6mp's own
functions on hand-built structures, `HudDrawOracle.g.cs` is its `--emit-cs` output) and `hud-client` (30 checks). lui-canvas loading,
lui-bindings, ui-assets, lui-core and gsc-builtins stay green. Files: `LuiCod/GHudDraw{ScrPlace,Viewport,Info,Text,List,Engine}.cs`,
`LuiCod/GHudMessages.cs`.

### Ported functions

| t6mp | function | file | ev |
|---|---|---|---|
| 004557d0 / 004f39b0 | ScrPlace_ApplyX / ApplyY | GHudDrawScrPlace.cs | O (bit exact) |
| 0065e7d0, 007fb5e0 | ScrPlace_SetupFloatViewport, CalcSafeAreaOffsets (shoutcaster test 0065cd80) | GHudDrawViewport.cs | O |
| 007a47b0, 007a4840, 007a4a30 | GetHudElemOrg, SetHudElemPos, OffsetHudElemY | GHudDrawInfo.cs | O |
| 007a4550 / 007a4680, 007a4390 / 007a4460, 007a50c0 | HudElemMaterialWidth / Height, timer / tenths strings, HudElemColorToVec4 | GHudDrawInfo.cs | O |
| 00553da0, 00471c40 | BG_LerpHudColors / BG_LerpHudFontScale (client copy) | GHudDrawInfo.cs | D |
| 007a4c60, 007a4ae0, 007a42f0, 004066b0 | GetHudElemInfo, ConsolidateHudElemText, SafeTranslateHudElemString, CG_TranslateHudElemMessage (now `CG_TranslateMessage` with the type name) | GHudDrawInfo.cs | D |
| 00533c20 | UI_GetFontHandle (font choice) | GHudDrawInfo.cs | O |
| 00710870, 007460d0, 00745720, 00740450, 0073ffe0, 00710080, 005e9e50, 007452e0 | R_AddCmdDrawTextWithEffects front end, DrawText2D (plain text: colour codes, kerning, newline, shadow 4 / 8, glow 0x10 / 0x20, fixed advance), RB_DrawChar / StretchPicRotate / StretchPic, UI_DrawStretchPic, RB_LookupColor; emitted as `Lui.R_AddCmdDrawUIQuads` quads | GHudDrawText.cs | O (720 cases, quads + material + colour) |
| 007a6fc0, 007a6f90 | GetSortedHudElems (ps.hud current then archival, qsort 00a730f0 via `BgParse.qsort`) | GHudDrawList.cs | D, T |
| 006ff2f0 | CG_Draw2dHudElems (local flags: pm_type < 10 / eFlags2 0x10000000, kill cam / pm_type 5) | GHudDrawList.cs | D, T |
| 007a7030 | CG_Draw2dHudElemList gates: ui3dWindow, flag 2 / 1 / 4 (499a70 SetUIActive byte) / 0x2000 / 0x40 / 0x400, eFlags2, demo filter 0042fa50 | GHudDrawList.cs | D, T |
| 007a6ce0 | DrawSingleHudElem2d (colour lerp, alpha 0, GetHudElemInfo, label then text / material by type) | GHudDrawList.cs | D, T |
| 007a5150 | DrawHudElemString (pen, x87 scale chain, glow colour / paused dimming, fx birth clamp; the UI_DrawTextWithEffects argument list) | GHudDrawList.cs | O (120 cases, args bit exact) |
| 007a5760 | DrawHudElemMaterial (CS 0x82a + materialIndex, size, bottom alignment, rect 0 0 1 1) | GHudDrawList.cs | D, T |
| 007d09dd, 007d0b33, 007d0afa, 007d0a61, 007d0b6e, 007d0bb2, 007d0df6 | `)` `<` `;` `O` `+` `j` `?` server commands up to their buffer entry (localizer with "announcement message" / "bold game message" / "game message" / "chat message" / "team chat message") | GHudMessages.cs | D, T |

### Findings (t6mp differs from the reference, or from the first reading)

- ScrPlace_SetupFloatViewport takes an unused float before the split flag; the safe area offsets test shoutcasting (0065cd80), not the team.
- `ui3dWindow` is compared as a signed byte: only -1 elements reach the painter (`cmp byte [e+0x79], 0xff; jg skip`).
- DrawHudElemString rounds `k / hudSplitscreenScale` to float before the `/ ui3dY` (fstp to a float slot), then 53-bit x87 up to the next store.
- Glow pass position: `(offsetX + penX) + glow shift`, not `glow shift + offsetX + penX` (one ulp; found by the oracle).
- Retail runs the pass from CG_DrawActive (0079b910): background (foreground 0) at 0079b9c4 / 0079ba23, foreground (1) at 007ee549, before LUI.

### Gaps (loud traps; none silently skipped)

- Weapon-dependent gates (`ILuiCodHudGates`, G5): BG_GetOverlayReticle (00646700) and CG_IsTvguided (006b8460) trap by default; the pass cannot run a
  frame before the weapon agent supplies them (tests use a fake).
- DrawHudElemClock 007a5540 (types 13 / 14), DrawHudElemPerks 007a6b50 (16), DrawOffscreenViewableWaypoint 007a5e70 (15), UI3D windows, the
  shoutcaster profile setting 0x57, the r_dualPlayActive material arm, GetHudelemDirective 007a41c0 (key bindings).
- Text effects: pulse / redact / decode / typewriter / pop-in / jitter / cursor, ^H ^I ^B icons, ^C cycle, ^F flash, ^8 / ^9 team colours need the cgame (RenderHost.TeamColor).
  The sound hook 0050ef90 of DrawHudElemString (typewriter sound) is omitted (sound lane).
- Console history/channel filtering and the native circular allocation remain outside the bounded managed game-message bridge. The chat ring 007cfc60 and CG_MenuShowNotify 005548c0 (legacy menu notify 00601110) still trap; the ordinary game-message render path is implemented.
- Obituary / kill feed comes from entity events (CG_Obituary): needs the snapshot entity list (G2 / G3).
- Pixel space: the pass assumes real pixels == LUI root pixels (the quads go through `Lui.R_AddCmdDrawUIQuads`); view placement is
  `Engine.hudDraw.scrPlaceView[0]` (the host sets it with `ScrPlace_SetupFloatViewport` for the real viewport).

### Structure notes

- BG_LerpHudColors / BG_LerpHudFontScale exist twice (server `Server/GHudElem.cs`, client `LuiCodBgHudElem`): move one copy into a shared plugin file.
- No text command exists in `ILuiRenderSink`; text is converted to quads in the front end (no engine change needed).

### C2 shared-file hunks

- `T6ContentTests/Program.cs`: the `hud-draw` dispatcher line. `LuiCod/LuiCodHost.cs`: `DrawHudElems(bool foreground)` (the pass entry, caller owns the
  CG_DrawActive order). `LuiCod/GHudServerCommands.cs`: the seven new `CG_DeployServerCommand` cases. `T6ContentTests/HudClientCommand.cs`: 6 message-command checks.

## Update: gamestate sequence and the view environment

- `LuiCodCgameHudState.ReceiveGamestate(configstrings, serverCommandSequence)`: CL_ParseGamestate reads clc.serverCommandSequence (cl_parse.cpp, the
  long after the header) and CG_Init stores it as cgs.serverCommandSequence; later commands are numbered from it (`serverCommands_[n - base - 1]`).
  G2 must pass the number of reliable commands queued for the client BEFORE the commands the gamestate flush still sends
  (`reliableSequence - reliableCommands.Count`). `LoopbackSnapshotTransport.Gamestate` has the member (`ServerCommandSequence`, default 0) and
  `CgameSnapshotFeed.Pump` forwards it; `ISnapshotTransport.SendGamestate` needs the parameter (G2).
- `HudViewEnvironment` is NOT the first-person view state (T6CgView): ScrPlace_SetupFloatViewport 0065e7d0 reads the display (vidConfig size and
  pixel aspect), the safeArea_horizontal / _vertical dvars, r_dualPlayEnable, the shoutcast test 0065cd80 and the primary controller's profile
  (isInitialized 004239f0, PROFILE_SAFE_AREA 0x24/0x25). `LuiCodHost.BuildHudViewEnvironment` now reads exactly those from the host's existing
  ports, so the only missing input of the pass is the weapon agent's `ILuiCodHudGates` (BG_GetOverlayReticle 00646700 / CG_IsTvguided 006b8460).

### Seams for the live loop (G2 wires them)

- `Engine.hudDraw.Gates` (public settable, `ILuiCodHudGates`: `OverlayReticleActive(cg)` = 00646700, `IsTvguided(cg)` = 006b8460): assign the weapon
  agent's `T6HudWeaponGates`. Until then the default `UntranscribedHudGates` traps and the host skips the pass with one report.
- `LuiCodHost.HudViewEnvironment` (`ILuiCodHudViewEnvironment.Get()` -> `LuiCodHudDraw.ViewEnvironment`: display size, pixel aspect, safe-area
  fractions, dual play, shoutcaster, profile safe area): optional; null/unset means the host's own `HostViewEnvironment`. A game-module provider
  (e.g. from T6CgView) replaces it by assigning the property. The scene viewport comes from `ILuiCodCgameSource.GetSceneViewport`.
- Order: `CG_DrawHudElems_desc` runs in the CA_ACTIVE frame after `CG_UpdateVisibilityBits` and before LUI layout/render (CG_DrawActive 0079b910 /
  007ee549); both passes (background then foreground) run at the scene's position.

## R1: recording / telemetry builtins (server)

Files: `Server/GRecording.cs` (`RegisterRecording()`, called by `RegisterHud()`), rig suite `Server/GRecordingTests.cs`
(`BlackOps2CSharpTests hud <install> recording`). All 21 handlers read in full from t6mp (evidence D = disassembly read, T = rig).

How retail holds the match recorder: one DDL, `ddl_mp/match_record.ddl`, pointer at 0182d85c (buffer 01814838 / 01814850), loaded by
MatchRecord_Init 00802a80, whose callers are 004fb190 (SV_SpawnServer 004a13e0 at 004a13f9, behind Com_SessionMode_IsOnlineGame 0043e970) and 00687650.
Every recorder entry point tests that pointer or 0043e970 itself, so an offline / system-link game runs all of them as no-ops after the script
parameters were read. The port: `MatchRecorderEntry(callee, what)` returns offline and is a loud trap (callee address) in an online game.
sv_running = `com_sv_running` (02562bc8) is the second half of the record* gate (00478710).

| t6mp | function | behaviour | ev |
|---|---|---|---|
| 00826950 / 008269e0 | recordgameevent / recordkillmodifier (methods) | entity checks ("not an entity", "entity %i is not a player", Scr_ObjectError 006303e0); online && sv_running: Scr_GetString(0) -> 00504420 / 006fe4f0 (trap) | D, T |
| 00826830 / 008268c0 / 00826c50 | recordkillstreakevent / recordkillstreakendevent / recordmultikill | same with Scr_GetInt(0) -> 0056d990 / 00430bd0 / 00547fa0 | D, T |
| 00826b00 | recordloadoutperksandkillstreaks | seven parameters read BEFORE the gate (four names, three ints); gate online && sv_running && sess.sessionState == 0 -> 00528cb0 (trap). The four 0062c7f0 weapon-name lookups are pure and only feed that call | D, T |
| 008217c0 | bbclasschoice | entity; Scr_GetInt(0); with outparamcount > 1: Scr_GetString(1), (2). The blackbox record built by 468ff0 / 574050 / 48b4d0 (pure item-table lookups) is dead: the bb printing is compiled out | D, T |
| 00846050 / 008460e0 | gamehistorystartmatch / gamehistoryfinishmatch | entity ("setdstat: entity must be a player entity" via Scr_Error), scr_disableSetDStat clear && online PUBLIC game -> 00455b20 / 00455db0 (trap) | D, T |
| 008580a0 | recordleaguepreloser | entity ("RecordLeaguePreLoser: ..." Scr_Error); Com_GameMode_IsMode(6) && sess.connected == 2 (&& 00607480 false) -> league team table arm (trap 00607480) | D, T |
| 008582d0 | setnemesisxuid | Scr_GetString(0) first, entity; the stats-DDL write 004b6060 returns unless the client_t stats buffer is loaded (online): online trap 004b6060 | D, T |
| 0084c9e0 | adddemobookmark | 0069dc50 && 0063d100: needs an online game; offline reads no parameter; online trap 0069dc50 | D, T |
| 00847e30 | getdemofileid | Scr_AddString(va("%lld", 03225378)); `T6ServerGame.DemoFileId` (demo recording not ported: 0) | D, T |
| 00848ca0 | gamerepthresholdexceeded | Scr_GetInt(0); 004aabc0: flags[i] = 1 for i <= 14 | D, T |
| 008581f0 | incrementcounter | Scr_GetString(0), Scr_GetInt(1); counter table gated by 02f0a3d4 (gamerep config 00419950 not loaded): PortOmitted 005d44e0 | D, T |
| 008540c0 / 00855830 | recordmatchbegin (jmp 005495b0) / matchrecorderincrementheaderstat | offline no-op; the latter reads Scr_GetInt(1), Scr_GetString(0) behind online && sv_running -> 00410040 | D, T |
| 008556f0 | recordgameresult | Scr_GetConstString(0) (a missing parameter is the script error) -> 00653180 (recorder) | D, T |
| 00854070 / 00853ff0 | recordplayermatchend / recordplayerstats | Scr_GetEntity(0) + "... param 0 is not an player." parameter errors; recordplayerstats: string (1), int (2); recorder 004ed570 / 004d38c0 | D, T |
| 00853e00 | skillupdate | Scr_GetInt(1) first; Com_GameMode_IsMode(0) && online public game (00627090) -> skill rating update 004c9330 / 006cc630 (trap 00627090) | D, T |

HANDOFF (R1): nothing in this group is unmodelled for an offline / system-link host. To lift the online traps the port needs (a) MatchRecord_Init in
G2's SV_SpawnServer for online games (004a13f9) and the match_record DDL (`ddl_mp/match_record.ddl`, buffer 01814838) with the recorder writers
(005495b0, 00410040, 004d38c0, 004ed570, 00653180, 00504420, 006fe4f0, 0056d990, 00430bd0, 00547fa0, 00528cb0); (b) the Demonware stats buffer of
the client_t (see "Stats"); (c) league team data for recordleaguepreloser; (d) the gamerep config load (00419950) for incrementcounter's table.

## R3: loadout (class / CAC) player methods (server)

Files: `Server/GLoadout.cs` (state + shared helpers + `RegisterLoadout()`), `Server/GLoadoutMethods.cs` (the methods), `Server/GLoadoutTests.cs`
(rig suite `loadout`). Hunk outside the lane: `LuiCodFunctions.Cac.cs` `BG_UnlockablesGetLoadoutItem` (004176f0) made `internal` (the client's
CAC code and the server share it).

Where a loadout comes from (t6mp, measured): `BG_GetClassLoadoutRoot` 00468ff0: a preset class 10..14 reads the gametype settings root (0069d220, the
team picked when the teamCount setting 4 > 1 and presetClassesPerTeam setting 5 is set, else team 0); every other class reads the CLIENT'S stats
buffer (`svs.clients[n] + 0x40298`) with the gamer profile's CAC DDL state (005da030, state 024dc7cc) in a system-link / local game (session mode 1
or game mode 2), and the online LiveStats roots (00475700, a loud trap) otherwise. The retail client SENDS that buffer to the server in 0x4c8-byte
"statresponse" chunks (SV_.. 00708550); the port models the server copy as `ClientCacInputs.StatBuffer` (zero-filled to the profile exe buffer size, as the
zeroed client_t), filled by `ReceiveClientStats(slot, buffer)`.

| t6mp | function | file | ev |
|---|---|---|---|
| 00854660 / 00854480 | getloadoutitem (+ the bonus card rules for primarygrenade `bonuscard_two_tacticals` and primarygrenadecount `bonuscard_danger_close`) | GLoadout.cs | D, T |
| 00854680 | getloadoutitemref (column 4 of the item, "weapon_null_mp") | GLoadout.cs | D, T |
| 00854a70 | getloadoutperks (specialty slots 1..6, greed slots 4..6 under `tu12_validate_bonus_cards_on_server`, '|' split) | GLoadoutMethods.cs | D, T |
| 00854590 / 00607480 / 005c0450 | isbonuscardactive (bots 0; "AddBonusCardStat: Invalid bonuscard./loadoutClass.") | GLoadoutMethods.cs | D, T |
| 00854200 / 004430a0 / 00481880 | isitemlocked (rank / prestige test outside offline modes) | GLoadoutMethods.cs | D, T |
| 008216a0 / 00821750 | calcplayeroptions (resolves the root, answers 0) / setplayerrenderoptions (ps.renderOptions) | GLoadoutMethods.cs | D, T |
| 00821870 | nextplayerrenderoption (camo / meleecamo / reticle / emblem / tag stepping, owner stamp) | GLoadoutMethods.cs | D, argument paths T |
| 00468ff0 / 0069d220 / 005da030 | class loadout root | GLoadout.cs | D, T |
| 00854390 / 00854400 / 006298f0 | item locked for the client (restricted items, map pack flags 0x55d4, xPGroupMask 0x55d0) / bonus card usable | GLoadout.cs | D |
| 00621de0 (offline arm) | bonusCardActive table (client + 0x4c7b8): zeroed unless the session is an online game | GLoadout.cs | D, T |

Not registered here (other lanes own them): getloadoutweapon 008546c0, calcweaponoptions / updateweaponoptions (weapon agent).

### Gaps (loud traps)
- nextplayerrenderoption: the weapon options validity / apply system (00584350 -> 006b25a0, 0067a790 -> 0046a510 on 01151150) is the weapon agent's; the
  builtin parses and steps, then traps there.
- The online roots (00475700) and the online bonus card derivation (00621e2c) are Demonware's.
- `ClientCacInputs.XpGroupMask` / `MapPackFlags` (client + 0x55d0 / 0x55d4) are written by SV_UserinfoChanged 0061e660 (userinfo keys `xPGroupMask`,
  `availableMapPackFlags`, the latter under `tu11_AddMapPackFlagsUserInfo` and the feature level 0056b8a0(12)); that function is not ported: they stay 0.
- 0083ee50 (the unlocked-item bit table at client + 0x4c698, used by 004430a0 only with its last parameter set) is not ported: no builtin passes it.

HANDOFF (R3): G2's live loop must call `ReceiveClientStats(slot, GamerProfile.exeSettings)` for the host's own client at connect (retail: the client's
statresponse), and `ClientCac(slot).XpGroupMask/MapPackFlags` from the userinfo handler. Without it the loadout methods answer from a zero stat buffer
(item index 0 for every slot).

## R2: session, host, identity and level flow (server)

Files: `Server/GSession.cs`, `Server/GSessionTests.cs` (`BlackOps2CSharpTests hud <install> session`); `RegisterSession()` is called by `RegisterHud()`;
`GCH.LeagueTeamId` (GHud.cs). Offline / system-link listen-server path, gated exactly as t6mp (sSessionModeState bit 2 = online, sGameModeState bit n,
the `dedicated` dvar 02562bc0); Live globals are lane-owned state (`SessionLive`, `PartyXuid`, `ClientGuid`) at their .bss zero.

| t6mp | function | evidence |
|---|---|---|
| 00853c20 / 00853bf0 | ban / kick: Cbuf_AddText(primary, "banClient %i
" / "tempBanClient %i
") | D, T |
| 00853590 | exitlevel([persist]): gate on level.finished (errors "map_restart already called" / "exitlevel already called"), finished = 3, savepersist, 00597ca0 (shutdown request: reason EXE_MATCHENDED offline / with a Live session, else "hostquit"; dedicated arm 0062e130 and the online member loop 00673f60 trap), connected clients -> 1 (005ca660), G_LogPrintf("ExitLevel: executed") | D, T |
| 00853430 | map_restart([persist]): same gate, finished = 1, Cbuf "fast_restart
" | D, T |
| 00855870 / 008583a0 | endlobby / starthostmigration: Cbuf "xpartydisbandafterround
" / "hostmigration_start
" | D, T |
| 00858370 | sethostmigrationstatus: level.hostMigrationActive / hostMigrationStart = level.time | D, T |
| 008581d0 | changeadvertisedstatus (005cb390): advertisement flag + dirty (Live advertisement state) | D, T |
| 00841350 | getlocalprofileint: GamerProfile_GetInt by name for the primary controller (0054cb60) | D, T |
| 00842320 | precacheleaderboards: bRegisterLeaderboards, load-time gate, the space-joined list (0247a6e0; > 0x400 bytes traps) | D, T |
| 00855d30 | giveachievement (method): name / player checks, server command "# <name>" | D, T |
| 00828680 / 008286e0 / 008287d0 / 0082a0e0 / 00858090 | getguid (004b5250), getxuid ("%llx" of 029287b0[clientIndex]; usage error), ishost (0046a710 Session_IsHost), getleagueteamid (league bit 6, "%lld" of client + 0x5578), getpregameclass (undefined) | D, T |

HANDOFF (R2 session):
- The host must set `game.SessionServices` (`new LuiCodServerSessionServices(engine)` over the client engine: console buffer, primary controller, gamer profile); without it
  ban / kick / map_restart / endlobby / starthostmigration / getlocalprofileint trap at 005bdf70 / 0054cb60.
- G2 consumers: `game.ShutdownRequested` / `ShutdownReason` is the kill request t6mp's frame check reads (004d98f0: SV_Shutdown(reason), EXE_SERVERKILLED when empty);
  the console commands `fast_restart`, `banClient`, `tempBanClient`, `xpartydisbandafterround`, `hostmigration_start` must be implemented by the host's command system (server restart
  machinery is G2's); SV_DirectConnect should store the GUID in `game.ClientGuid[n]` (client + 0x40280) and the party's SV_SetXUIDConfigStrings fill `game.PartyXuid[n]` (029287b0).
- Open: the Live session globals (`SessionLive`: 012a7000 / 012b058c / 012b04a0, lobby slots 012b2308 / 012b230c / 012bb894 / 012bb7a8, advertisement 304f790) are never set offline; the
  online arms of exitlevel trap. Retail's leaderboard list is an unbounded strcat into 0x400 bytes; the port traps instead of overflowing.

### Standalone minimap correction (2026-10-03)

The default play session now publishes the simulated local player's foot origin to its plugin-owned HUD source. Previously `GameStateCgameSource` left `predictedPlayerState.origin` at zero, so the compass placed the arrow at world zero relative to the camera. The source applies publications only while the local slot has a pawn, clears reused snapshot origins otherwise, and resets publication on both engine and client map travel. The listen-server snapshot source remains the owner when active.

The standalone session does not execute the map's GSC `main`. Its compass adapter supports the verified shared `maps/mp/_compass.gsc` source CRC `b7eee60c` (asset buffer SHA256 `4f25a5fe1d580f4bcbac53d3f903f02cb4af6b7856a87291378733f38beae457`). The adapter reads a direct `main` call `setupminimap("material")` through the script's import and string-fixup tables, reads the two authored `minimap_corner` entities and worldspawn northyaw, and transcribes the script's north/west projection and symmetric aspect expansion. The script reads optional aspect dvar hash `33cf364a` (absent -> 0); only positive values expand bounds. Unsupported script versions/calls or invalid geometry report unavailable and clear previous compass metadata.

Retail Raid asset evidence: `maps/mp/mp_raid.gsc` call at `0x406` passes `compass_map_mp_raid`; `maps/mp/_compass.gsc` setup body is `0x1d8..0x40d`, `setminimap` call at `0x404`. Raid's authored corners are `(5168,5352,0)` and `(-992,472,-48)`; no authored northyaw means zero. The resulting CS_MINIMAP is `"compass_map_mp_raid" 5168.000000 5352.000000 -992.000000 472.000000` and map sizes are `(4880,6160)` along the retail north basis. The engine contains no map-specific logic.

Focused `hud-client` coverage checks simulated origin/no-pawn/travel reset, cardinal yaw centring, actual material/image binding, authored full-map corners, swapped entity order, north yaw 0/45/90/180/270, both aspect expansion branches, and rejection of missing metadata, degenerate and nonfinite/overflow geometry. Live rendering and user gameplay acceptance are deferred until the user explicitly requests testing. This is a bounded standalone compass adapter, not a complete GSC map bootstrap or a port of enemy/objective compass passes.

Validation: standalone full-plugin/T6ContentTests Release compilation passed with zero warnings/errors; the full BlackOps2CSharp managed game compiled with zero errors (168 pre-existing warnings). `T6ContentTests hud-client <retail install> mp_raid` passed 77 checks, including an emitted compass draw bound to the real decoded map image. This headless fixture now loads actual level fastfiles instead of treating default material registrations as level evidence. No engine launcher, game session, input automation, screenshot, or interactive visual test ran.

### Listen-server raster evidence (2026-10-03, live7)

After the HUD expression repairs, a normal Raid listen session displays the authored
minimap, score/time/ammo HUD and lit MK48 gun/hands together. The exported authored
512-square bitmap is `build/t6-fresh-compass-authored/compass_map_mp_raid.png`;
the matching captures are `build/t6-gameplay-live7-baseline.png`,
`t6-gameplay-live7-yaw90.png`, `t6-gameplay-live7-forward.png` and
`t6-gameplay-live7-strafe.png`. The log is `build/t6-gameplay-live7-stderr.log`.
Baseline camera (4526.1,3169.2,92.125), yaw -179.60002 maps to source UV
(0.44729508,0.10420455). A stationary 90-degree turn preserves that crop centre
and rotates its authored features. A forward move (-99.1044,-0.0708) produces
measured raster translation (0,+6) pixels, correlation 0.98839; source predicts
(-0.037,+5.946). A sideways move (-0.0566,+76.9082) produces (-5,0) pixels,
correlation 0.95956; source predicts (-4.614,-0.0288). The sampled rotation,
axis signs and scale are supported by real pixels, not solely headless tests.
Independent landmark registration and broader map/gameplay acceptance remain
open. This run spawned without an observed class-menu interaction; pre-spawn
class-menu acceptance therefore remains open. The grenade script advanced past
link/tag queries and faulted at the still-unported rolling grenade branch.

## Raid absolute registration: recovered aspect initialization

The stationary/yaw/movement captures established the raster transform but did
not establish that the authored artwork registered with actual world landmarks.
A separate loaded-world survey found that aspect zero projected the large
fountain sculpture to pixel (381.6,243.4), outside the artwork's courtyard centre
near (355.5,243.5); the basketball goal projected outside its court as well.

Retail `maps/mp/_load.gsc`, source CRC `5ed07ac1`, main at object offset `0xf88`,
contains the missing initialization at `0x10ec..0x110c`: when
`getdvar(#33cf364a)` is empty, call
`setdvar("scr_RequiredMapAspectratio", "1")`. The name hashes to `33cf364a`.
Raid's loaded main calls `_load::main` at `0x3f2` before `setupminimap` at `0x406`.
The standalone metadata adapter previously read an absent dvar as zero.
`ResolveAspect` now reproduces the script's initialization in the client's owned
dvar system; explicit nonempty zero and nonzero overrides retain their meaning.
The standalone and listen-server fallback use the same initializer.

With the authentic default, Raid bounds expand about their existing centre to
upper-left (5168,5992), lower-right (-992,-168.000122), with an approximately
6160 by 6160 world extent. The last coordinate retains the script's float
association: `4880 * (1 / (4880 / 6160) - 1) * 0.5` produces 640.000122,
and `472 - 640.000122` has float bits `c3280008`. The fixture checks the exact
formatted configstring and those bits rather than rounding to ideal -168.
The independent fountain placement, basketball goal and pool water edges then
register with their respective regions in the original 512 by 512 map artwork.
The HUD client fixture checks missing/empty defaults, zero/nonzero overrides,
fresh dvar ownership, final bounds and those independently loaded landmarks.

Research artifacts are `build/t6-fresh-compass-authored/compass_map_mp_raid.png`
(lossless authored image), `build/t6-fresh-landmark-survey.log` (actual placements
and vertices), and the loaded script objects under
`build/t6-fresh-landmark-survey/`. No UV flip or arbitrary offset was introduced.
Fresh runtime screenshots with the corrected default remain required; the
earlier live7 screenshots used the incorrect aspect-zero bounds. The exact
reason the live server's script initialization did not correct the earlier
standalone state remains a separate lifecycle observation, not a proven claim.

Root validation: Release x64 solution compiled with zero errors and 168 existing
warnings; the focused plugin test build had zero errors/warnings. HUD-client
passed 77,497 checks with zero failures, including exact float rounding and
independently loaded landmark registration. Evidence:
`build/t6-fresh-map-aspect-build.log`, `build/t6-fresh-map-aspect-tests-build.log`,
`build/t6-fresh-map-aspect-hud-client.log`.

Fresh live9 now confirms the corrected crop at camera (-402.5,3045.9), yaw zero:
UV (0.478262987,0.904301948), authored pixel (244.87065,463.00260). The arrow
registers with the southern terminal passage. Independent source-image sampling
matches rendered features with correlation 0.9755; the old aspect-zero mapping
matches poorly (0.4795, best small alignment 0.5328). The corrected difference
of less than one screen pixel at approximate texel/window sampling is not a
justification for another world offset. The subsequent movement capture retains
correct region/scale. Evidence: `build/t6-gameplay-live9-minimap.png`,
`build/t6-gameplay-live9-complete.png`, `build/t6-gameplay-live9-stderr.log`.
This closes sampled Raid absolute alignment alongside the loaded landmark checks.

Fresh live8 visibly displays Choose Class before a class response
(`build/t6-gameplay-live8-classmenu.png`), with reliable `N 6` and no `mr` yet.
Live9 records `N 6`, then `mr 16 6 custom1`, followed by an authoritative MP7
spawn. The live host does not fabricate a class response. `T6_MENU_TRACE=1`
optionally logs actual reliable server/client commands for this diagnosis;
the default remains quiet. The no-bot live9 probe completed sprint, airborne
dive, landing, exit, restored stand, ADS/fire, reload, melee and frag throw
without a new tick failure. Live8's connected enemy bot instead exposed the
remaining server entity walkability handler, which is being ported separately.
Natural combat/death/respawn and authored missile/FX presentation remain gates.
