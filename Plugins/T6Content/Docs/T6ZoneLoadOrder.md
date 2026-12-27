# T6 (Black Ops II PC) zone load order and cross-zone resolution — retail evidence

Paths relative to the recovered retail project `E:\GitHub\BlackOps2`.

## DB_LoadXAssets (t6mp 0049f300, Game/Client/Executable/modules/db_file_load_pc/db_file_load_client.cpp:1721-1915)
- Localized companion `<abbr><name>` (e.g. `en_mp_raid`) appended when allocFlags is exactly 2, 8, 0x80, 0x1000, 0x8000,
  0x40000 or 0x2000000; companion flags 2->4, 8->0x10, 0x80->0x200, 0x1000->0x2000, 0x8000->0x10000,
  0x40000->0x80000, 0x2000000->0x4000000.
- `_patch` companion only for `s_zonePatchWhitelist` (common_mp, frontend, zm maps): common_mp (0x80) gets
  common_patch_mp (0x100). MP maps have no `<map>_patch`.
- Batch sorted by DB_CompareLoadXZoneInfos (null names first; flags < 0x400000 ascending; larger descending).
- Path: `flags & 0x4092214 == 0` -> `zone\all\<name>.ff`, else `zone\<language>\<name>.ff`; missing zones are skipped.
- After a zone loads, each name in its XAssetList.depends is loaded with the same flags if not loaded yet.
- DB_LoadXFile registers the zone's IPAKs (IPak_AddPackfilesForZone) after its assets load; DB_Thread then runs
  DB_ProcessZoneIPaks (adjacency build) and DB_LoadDelayedImages.

## Startup and map load (client)
1. `code_pre_gfx_mp` (1) — Com_InitCodeXAssets.
2. `patch_mp` (2), `en_patch_mp` (4), `code_post_gfx_mp` (8), `en_code_post_gfx_mp` (0x10) — DB_LoadGraphicsAssetsForPC.
3. Front end: `patch_ui_mp`, `ui_mp`, `en_ui_mp` (freed again at map load; the world never depends on them). See
   "Front end" below: at client boot it loads here, before `common_mp`.
4. `common_mp` (0x80), `common_patch_mp` (0x100), `en_common_mp` (0x200) — Com_LoadCommonFastFile.
5. Every owned DLC `<pak>_load_mp` (0x80), in knownContentPackData order: dlc0, dlczm0, dlc1, dlc2, dlc3, dlc4,
   dlc5, dlc0dd, seasonpass, textures (only those present on disk load) — DB_LoadLoadFastfilesForNewContent.
   These hold only ipak_read pairs (IPAK registration), no world assets.
6. Map: Com_LoadLevelFastFiles (Engine/Modules/common.obj_71475234/source.cpp:809-941), for a map that is not an
   addon map (Com_IsAddonMap, com_files.obj:9: g_addonMapDefs prefixes `so_`, `zo_`) outside zombies mode
   (sSessionModeState & 0x10): the batch {null, 0, 0xa000000}, {`mp_<map>`, 0x8000, 0x80018000},
   {`faction_<Com_FactionLookup(map, 1)>_mp`, 0x8000, 0}, {`faction_<Com_FactionLookup(map, 2)>_mp`, 0x8000, 0}
   (a null lookup or a Com_sprintf into the 64-byte buffer returning < 1 adds no zone). DB_LoadXAssets appends each
   0x8000 zone's `en_` companion (0x10000) and sorts stably by flags, so the load order is map, faction 1,
   faction 2, en_map, en_faction 1, en_faction 2.
   Com_FactionLookup (CIL31:1774-1833): table `mp/mapsTable.csv` (StringTable_GetAsset_FastFile, the live asset;
   defined by patch_mp). If the gametype settings' teamCount (s_ddlStateCache[4]; MatchRecorder records it as
   "teamCount", CIL69:821-830) is unavailable or < 3: StringTable_Lookup(table, col 0 = map, col = team), or the
   `default` row's when empty; else "multiteam" for team 1 and null for team 2. A non-empty column 16 of the map's
   row is appended as `_<suffix>`. StringTable_LookupRowNumForValue (com_stringtable.obj:719) searches the cellIndex
   (sorted by cell hash) from StringTable_FirstHashIndex's lower bound of Com_HashString(value) (h = h*33 +
   tolower(c) from 5381), I_strnicmp on the comparison column. T6Content: XAssetDatabase.LoadMpLevel(map,
   teamCount = 2).

## Front end (t6mp client; CLM = Game/Client/Executable/modules/cl_main_pc/cl_map_client.cpp, CUI = .../cl_ui_pc/cl_ui_client.cpp)
- DB_InitFrontendXAssets (t6mp 0051f880, server 0052eb50, REG:650-679): one DB_LoadXAssets of
  {`patch_ui_mp`, 0x8000000, 0}, {`ui_mp`, 0x2000000, 0}; the companion rule adds `en_ui_mp` (0x4000000). 0x8000000
  has no companion, so `en_patch_ui_mp` (1 asset on disk) is never loaded. Only the dedicated arm (param false) then
  loads {`common_mp`, 0x80}; every t6mp caller passes true.
- Its client caller, t6mp 00649f20 (CUI:452-485), first runs DB_LoadXAssets({null, 0, 0x1c400}): freeFlags normalise
  to 0x3ffc00, which frees the level zones (0x8000 map and faction, 0x10000 en_) and nothing resident.
- Client boot (Com_Init, CINIT = Game/Client/Executable/client_com_init.cpp): code_pre_gfx_mp; CL_InitRenderer
  (CINIT:1308) -> R_InitGfxDevice -> DB_LoadGraphicsAssetsForPC (patch_mp, code_post_gfx_mp, en_); R_Init snapshots the
  FontIcon assets (rgp.fontIconHandle); then, with sv_mapname empty, 00649f20 (CINIT:1669-1673). `common_mp` is not
  loaded at boot: Com_LoadCommonFastFile (t6mp 0088d0b0 = server 0066c4a0) is called by Com_LoadLevelFastFiles and by
  the restart path 005efaf0 (CLM:844-853, before 00649f20). The DLC `<pack>_load_mp` zones cannot load before it:
  DB_LoadLoadFastfilesForNewContent (called every Com_Frame, and by Com_LoadLevelFastFiles' wait loop) returns until a
  0x80 zone is loaded and while a 0x8000 zone is loaded or loading. So at boot the order is startup zones, then the
  front end; with the first level, `common_mp` and the packs load where the front end was.
- Com_UnloadFrontEnd (t6mp 0066cfd0, CLM:193-231): DB_ReleaseXAssets, DB_LoadXAssets({null, 0, 0x1e000000})
  (normalised 0x1f800000: frees patch_ui_mp, ui_mp, en_ui_mp), then non-database teardown (WebM, LUI_CoD_Free-
  ExtraFrontendMemory, R_UI3D_Shutdown). A level load always runs it first: 007f4e50 -> CL_AllocatePerLocalClientMemory
  (00651a50) -> AllocatePerLocalClientMemory (007ecc40) calls it on both paths (007ecc84, the free half 004f91b5).
- Level load (007f4e50, CLM:756-780): Com_UnloadFrontEnd, CL_Map_SetupLoadScreen's DB_ReleaseXAssets, then the
  client Com_LoadLevelFastFiles (005b4790, CLM:661-741): Com_LoadCommonFastFile (for any map but ui_mp/ui_zm), the
  pack wait loop (0052bfc0 pending -> 00665a70), then the level batch.
- Returning to the menu (Com_Shutdown / Com_StartHunkUsers -> 005efaf0): Com_LoadCommonFastFile (a no-op: common_mp
  stays), 00649f20 (frees the level, loads the front end above the resident zones).
- T6Content: `XAssetDatabase.LoadMpStartupZones`, `LoadMpFrontEnd` (00649f20's zone statements),
  `InitFrontendXAssets(bool)`, `UnloadFrontEnd`, `LoadCommonFastFile`, `LoadLoadFastfilesForNewContent`;
  `LoadMpLevel` runs UnloadFrontEnd, DB_ReleaseXAssets, Com_LoadCommonFastFile and the pack step before its batch (all
  no-ops after `LoadMpResidentZones`, which is the same zone set loaded up front for the content provider);
  `LoadLevelFastFiles` is Com_LoadLevelFastFiles alone, for a level whose client transition (LUI, on the main thread)
  already ran Com_UnloadFrontEnd and DB_ReleaseXAssets: the capture's loading thread runs it while the LUI keeps
  reading the registry (db_hashCritSect, databaseCompletedEvent2; T6FrontEndScope.md "Loading screen").
  Content_IsIndexedContentPackEnabled is modelled as every pack enabled (an absent pack's zone is skipped).
  Checked by `T6ContentTests ui-assets`.

## Cross-zone resolution (DB_LinkXAssetEntry, Engine/Modules/CIL_library__CIL_module_6a6a5bf2/source_part41.cpp:286-938)
- `,name` references: comma stripped, looked up in the global (type, name) hash across all loaded zones; found ->
  the existing entry's header; missing -> DB_CreateDefaultEntry clones the type's default asset under that name
  (error if the type has no default).
- A real definition for an existing default stub is memcpy'd over the stub in place (pointers stay valid).
- A real definition for an existing real asset: higher DB_GetZonePriority wins; equal priority -> the later zone wins
  (DB_PostLoadXZone swaps contents in place, DB_SwapXAsset); lower priority -> inactive override chain. Types whose
  default name is "" and are not whitelisted raise "Attempting to override asset".
- Priorities (db_registry source.cpp:453-552): dev 68, patch_mp 65, patch_ui 62, ui 61, map_patch 58,
  map/faction 57, level-shared 56, common_patch 55, common_mp and dlcN_load 54, code_post_gfx 52, code_pre_gfx 51;
  localized: en_patch 7, en_ui 6, en_addon 5, en_map 4, en_level-shared 3, en_common 2, en_code_post_gfx 1.
- Default assets (g_defaultAssetName, server 0x00bd4ac0, Engine/Data/ghidra_data_definitions.cpp:131191-131250):
  physpreset/physconstraints/techset/impactfx `default`, destructibledef `defaultdestructible`, xanim/xmodel `void`,
  material `$default`, image `$white`, lightdef `light_dynamic`, font `fonts/720/consolefont`, fonticon
  `fonticon/defaultFontIcon.csv`, menufile `ui/default.menu`, menu `default_menu`, localize `CGAME_UNKNOWN`,
  weapon `defaultweapon_mp`, attachment `defaultattachment`, weaponcamo `defaultcamo`, fx `misc/missing_fx`,
  stringtable `mp/defaultStringTable.csv`, leaderboard `DEFAULT_LB`, scriptparsetree `common_scripts/default`,
  vehicle `defaultvehicle_mp`, tracer `defaulttracer`; every other type (sound, clipmap, comworld, gameworld,
  gfxworld, map_ents, rawfile, keyvaluepairs, ...) has none. DB_FindXAssetDefaultHeaderInternal (REG:120) returns the
  header at the END of the default entry's override chain. `$default3d` is an ordinary material (mp_dig defines
  `wpc/$default3d` itself).
- Entry pool g_assetEntryPool[38400] (index 0 is null), db_hashTable[0x9600] (DB_HashForName_Inline: tolower, `\`
  hashed as `/`; names compared with I_strnicmp, ASCII folding only), g_copyInfo[0xc00], g_zoneNames[65] (slot 0 =
  default stubs), g_zones[64], s_keyValuePairs[65] (per zone slot, the registry KeyValuePairs_GetNextValue walks).

## Unloading (DB_LoadXAssets' free phase, CLI:1753-1822)
- freeFlags normalised (DB_NormalizeFreeFlags, CLI:1697); every loaded zone whose flags intersect is passed to
  DB_UnloadXZoneInternal(zone, createDefault = 1) (CIL41:2065): IPak_RemovePackfilesForZone first; each entry of the
  zone with an override chain gets the next chain entry's contents back in the same header; otherwise, when its type
  has a default, it becomes a default stub in place (zone 0, default contents, the old name pointer); otherwise it is
  unlinked and freed. The zone's entries are also dropped from every override chain.
- Then DB_FreeUnusedResources(g_gump_flush) (CIL40:1890; g_gump_flush is 1 only in DB_FlushGump(s), db_gump.obj:28/78):
  every entry of a loaded zone runs its Mark_* walk (db_load.obj part06/07), DB_GetXAsset marking every asset it
  points at in use; every default stub left unmarked is freed, every marked stub has its name moved to script-string
  storage. Only then (s_dbUnloadMemoryFlagOrder) DB_UnloadXAssetsMemory frees the zone memory. Before a level load
  CL_Map_SetupLoadScreen calls DB_ReleaseXAssets (REG:1155, clears every in-use flag).
- IPak_RemovePackfilesForZone releases only the packs named by the zone's own `ipak_read` values: the `mp`/`so`/
  `<abbr>base` packs a `base` value added are never released (their reference count only grows).

## Language
First line of `localization_mp.txt` (Win_InitLocalization) names the language folder; file prefix is
g_languages[].pszNameAbbr (`en_` for English). Localized zones: `zone\<language>\<abbr><name>.ff`.

## Checked by loading (T6Content `database` command, retail PC install)
- `level_dependencies.csv` (a rawfile of code_post_gfx_mp) lists only `so_rts_mp_*`/`so_tut_mp_drone` levels, so
  Com_GetLevelSharedFastFile returns no level-shared zone for an MP map.
- No resident zone and no MP map zone has a non-empty XAssetList.depends.
- Resident references: patch_mp's 169 `,` references resolve to code_post_gfx_mp/common_mp/common_patch_mp except 49
  that name assets of map zones (vehicle, fx, water images) and become default stubs until such a map loads;
  common_patch_mp's 3740 resolve to common_mp/code_post_gfx_mp/patch_mp except 15 camo materials/images (stubs).
- Every `,` reference of all 31 MP map zones resolves to a resident zone (common_mp, code_post_gfx_mp, patch_mp,
  common_patch_mp): no MP level creates a default stub. Map definitions that patch_mp also defines stay inactive
  (patch_mp priority 65 > map 57; 18-23 per map).
- MP map zones' `ipak_read` values are `<map>,base,lowmip,code_post_gfx_mp,common_mp` (18 maps), plus `dlc0`
  (1), `dlc2`, `dlc3` or `dlc4` (4 each); the four DLC1 maps name no dlc pack and use the one dlc1_load_mp registered.

- Faction zones for a 2-team gametype (`database` command): mp_bridge/express/la/paintball/raid/skate/studio/takeoff
  fbi+pmc; mp_carrier/dockside/drone/magma/mirage/pod seals+pla; mp_concert/hijacked/nuketown_2020/village seals+pmc;
  mp_dig/hydro/meltdown/overflow/socotra/vertigo isa+cd; mp_nightclub/slums isa+pmc; mp_turbine seals+cd;
  mp_downhill/frostbite seals_snow+pmc_snow; mp_castaway isa_sand+cd_sand; mp_uplink seals_wet+pla_wet. With 3 teams:
  multiteam (plus the row's suffix, e.g. multiteam_snow). All exist on disk with their en_ companions.
- The faction zones share 7 definitions with every MP map zone (technique sets effect_8f63534j (30 maps),
  effect_w77q49e8, mc_sw4_3d_thermal_w9wzw265, mc_sw4_3d_viewmodel_transparent_z9z0z75f, trivial_9z33feqw; images
  sw_radiant_default, thermal_gradient2). patch_mp (priority 65) defines all 7 as well, so the patch_mp definition
  stays live on all 31 maps; the map's and the faction zones' copies sit inactive in the override chain. The only
  definitions that switch are those the two faction zones share (character materials, images and a technique set,
  e.g. mc_lit_sm_r0c0n0s0_ze50j7jz): faction 2 loads last at equal priority and wins.

## Open (not decompiled)
Content_IsIndexedContentPackEnabled's exact rule (modelled as every pack enabled); a missing mp/mapsTable.csv in
Com_FactionLookup (the default-stub path is not modelled there; every retail MP install has it in patch_mp); t6mp's
own g_poolSize values (only the dedicated server's are recovered).
