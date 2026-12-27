# T6Content — Black Ops II managed content provider

`T6.Content.T6ContentPlugin` (the assembly's only `Ferrite.Managed.IFerriteGamePluginV1`) publishes retail
Black Ops II (T6) PC multiplayer maps to Ferrite from the zone files. It loads nothing else from the retail
install. The wire rules it follows are in [Docs/FerriteProviderContract.md](Docs/FerriteProviderContract.md), and
the retail extraction semantics are in [Docs/T6ExtractionSpec.md](Docs/T6ExtractionSpec.md).

## Setup

The project mounts `main/` as its `GAME` root. The plugin redirects that root to a retail install, which must be a
directory that contains `zone/all`. The first redirect that is set wins:

1. the `T6_GAME_DIR` environment variable;
2. the first line of `main/GameDirectory.txt`;
3. the first line of `GameDirectory.txt` beside `main/`.

A relative path in a `GameDirectory.txt` is resolved relative to that file. With no redirect, a `GAME` root that is
itself an install is used directly. If the redirect is wrong, the plugin still starts, but it publishes nothing.
It does not fault, because the managed host would disable it for the rest of the session.

The zone language follows retail multiplayer (`Win_GetLocalizationFile` / `Win_InitLocalization`). The plugin
reads the text before the first newline of `localization_mp.txt`, falling back to `localization.txt`. If neither
file exists, or the first line is empty, the language is `english`.

The published maps are `zone/all/mp_*.ff`, excluding `*_load.ff`. ZM maps are not published yet. When they are,
the zombies localization rule is `localization_zm.txt`.

## Zones: the retail XAsset database

Zones are loaded the way t6mp loads them, into one `XAssetDatabase` (`Source/T6Content/Loader`,
[Docs/T6ZoneLoadOrder.md](Docs/T6ZoneLoadOrder.md) has the retail evidence):

- **One address space.** Every zone is walked into one 32-bit address space, so a pointer one zone holds to an asset
  another zone registered is an ordinary pointer, as in retail. Zone allocations are stacked in load order; the
  asset pools and default-stub names live in a separate arena that is never moved.
- **One registry.** DB_LinkXAssetEntry, DB_CreateDefaultEntry, DB_PostLoadXZone and DB_GetZonePriority are
  transcribed: a `,` reference resolves to the registered asset of that name, or to a default stub (a copy of the
  type's default asset, e.g. `$white` for images), or raises the retail error for types without a default; a second
  definition is swapped in (higher or equal priority) or kept inactive in the override chain (lower priority).
- **Resident zones.** On the first capture that needs zone content the multiplayer resident set is loaded once:
  `code_pre_gfx_mp`; `patch_mp`, `code_post_gfx_mp` and their `en_` companions; `common_mp`, `common_patch_mp`,
  `en_common_mp`; every `<pack>_load_mp` present on disk, in knownContentPackData order.
- **Levels.** A map is loaded as a level on top of them. The level is `mp_x`, then the faction zones
  Com_LoadLevelFastFiles adds for a 2-team gametype, then the `en_` companions of all of them. For `mp_raid` that
  is `mp_raid`, `faction_fbi_mp`, `faction_pmc_mp`, `en_mp_raid`, `en_faction_fbi_mp` and `en_faction_pmc_mp`.
  Com_FactionLookup picks each team's faction from `mp/mapsTable.csv`, which `patch_mp` defines: the map row's
  column for that team, falling back to the `default` row, plus the row's column-16 suffix (`_snow`, `_wet`,
  `_sand`). With 3 or more teams, team 1 gets `multiteam` and team 2 gets none.
  `XAssetDatabase.LoadMpLevel(map, teamCount)` takes the team count, which defaults to 2, the default MP game.

  The faction zones load after the map at the same priority, 57. Every definition they share with a map (the
  technique sets `effect_8f63534j`, `effect_w77q49e8`, `mc_sw4_3d_thermal_w9wzw265`,
  `mc_sw4_3d_viewmodel_transparent_z9z0z75f` and `trivial_9z33feqw`, and the images `sw_radiant_default` and
  `thermal_gradient2`) is also defined by `patch_mp`, at priority 65. So on all 31 MP maps the `patch_mp`
  definition stays live, and the faction zones switch no definition the world uses. What does switch is between
  the two faction zones: team 2's zone loads last, so its character materials, images and technique sets win.
  Loading another map frees the previous
  level exactly as DB_LoadXAssets does: DB_UnloadXZoneInternal (overrides restored, the level's assets turned into
  default stubs), DB_FreeUnusedResources (stubs no loaded asset references are freed), then the level's memory,
  which returns the zone stack to the end of the resident zones.
- **Front end.** `LoadMpStartupZones` then `LoadMpFrontEnd` is a retail client's boot: the startup zones, then
  t6mp 00649f20 (level zones freed) and DB_InitFrontendXAssets (0051f880): `patch_ui_mp` (0x8000000), `ui_mp`
  (0x2000000) and `en_ui_mp` (0x4000000). `en_patch_ui_mp` has no companion rule and is never loaded. `common_mp`
  and the `<pack>_load_mp` zones first load with a level. `UnloadFrontEnd` is Com_UnloadFrontEnd (0066cfd0):
  DB_ReleaseXAssets and a free of 0x1e000000. `LoadMpLevel` always runs it, then Com_LoadCommonFastFile and the
  content-pack step (no-ops when the resident zones are already loaded), then its batch. `LoadMpFrontEnd` again
  frees the level and loads the front end above the resident zones. The evidence is in
  [Docs/T6ZoneLoadOrder.md](Docs/T6ZoneLoadOrder.md) ("Front end").
- **Packs.** Every zone registers its IPAK packs as it loads (IPak_AddPackfilesForZone) and releases them as it
  unloads (IPak_RemovePackfilesForZone), so images resolve through the same pack slots as retail; the DLC maps find
  their images through the packs the resident `dlcN_load_mp` zones registered.

## UI assets (`T6.Content.Ui`)

`T6UiAssets(database, images)` reads the UI assets of a live database the way the t6mp client does. Every lookup
is DB_FindXAssetHeader on the live registry (`XAssetDatabase.FindXAssetHeader`), so overrides apply, the in-use
flag is set, and a missing name becomes the type's default stub, as in retail. Text crosses the API as the retail
bytes. The `string` forms are Latin-1 views of those bytes. Addresses are t6mp unless a comment says server.

| API | Retail |
|---|---|
| `FindRawFile`, `LuiFindLuaRawFileAsset`, `RawFiles`, `T6RawFile.Bytes` | DB_FindXAssetHeader(0x29); LUI_FindLuaRawFileAsset 00579380 (lowercased name) |
| `RegisterFont`, `FontPathFromName`, `T6Font` | R_RegisterFont 00733290; R_GetFontPathFromName ("fonts/720/%s") |
| `T6Font.GetCharacterGlyph`, `GetKerningAmount` | R_GetCharacterGlyph: 32..127 direct, binary search from index 96, else `glyphs[14]`; R_GetKerningAmount as retail searches |
| `InitFontIconHandles`, `GetFontAliasEntry`, `GetFontIconEntryByHash`, `GetFontIconEntryInfo` | R_Init's rgp.fontIconHandle snapshot; alias hash, first entry of the hash with `fontIconSize >= size`, `$default` at scale 1 |
| `SeGetStringFastFile`, `StringEdGetString`, `LocalizeEntries` | SE_GetString_FastFile; SEH_StringEd_GetString 00677bd0 (null when missing) |
| `GetStringTable`, `T6StringTable` | StringTable_GetAsset_FastFile 00519f20 (its 16-entry cache), GetColumnValueForRow 0069dbd0, LookupRowNumForValue (1 and 3 keys, 006d1330), TableLookup 0052ed80/004ebd80/00633220, TableFindRows 00454620, TableLookupColumnNumForValue 0064d1e0 |
| `RegisterMaterial`, `MaterialAt`, `T6UiMaterial.Technique(2)` | Material_Register_FastFile; technique 2 (TECHNIQUE_UNLIT) as R_SetupPass / R_SetPass*StableArguments read it: state bits per pass, material samplers resolved like R_SetPixelSamplerFromMaterial, material constants, `gameFlags & 0x1000` premultiplied |
| `DecodeImage` | the database's `T6ImageSource` (fastfile, IPAK or loose pixels) |

Measured with `ui-assets` on the retail install:

- The nine `fonts/720` fonts come from `en_code_post_gfx_mp`. `consoleFont` has 255 glyphs and the others 246. None
  has kerning pairs, but every one has a non-null `kerningPairs` pointer. All draw with
  `fonts/720/gamefonts_pc` (technique `sw4_2d_alphafont`, sampler hash 0xD2EEEEB8, atlas `gamefonts_pc_720`
  512x1024).
- `fonticon/buttons.csv` (`patch_mp`) has 53 entries and 115 aliases. Of the 70 distinct `^B` tokens in the
  localized strings, 69 are aliases, for example `BUTTON_SELECTCHOICE` -> `XenonButtonA`. `Remote_LStick` falls back
  to `$default`.
- There are 13,726 live LocalizeEntry assets.
- `mp/mapstable.csv` has 34 rows and 17 columns. `mp_raid` is row 11, whose column 3 is `MPUI_RAID` ("Raid",
  "RAID", "HOLLYWOOD HILLS, U.S.A.").
- The key 2D materials draw technique 2 with loadBits 19288165/E00E0002. `$default` is the exception, with
  18124812/E00E0002.
- There are 479 Lua chunk definitions (`patch_mp` 326, `patch_ui_mp` 153). After overrides, 467 are live
  (4,659,310 B).

`T6MaterialExtractor` publishes a material that has no world technique but has technique 2 with technique 2's
pass-0 state bits and the image that pass samples, instead of dropping it. That image is the material-sampler
argument, not the world `colorMap` rule. The pass gets no image when it samples none, samples several distinct
images, or its technique set is a default stub.

## What is published (PathId `GAME`)

| Request | Resolve | Capture |
|---|---|---|
| Domain 1, `mp_x` (or legacy `maps/mp_x`), FourCC 0 | (1,2,2) | (9,2,2), role 1: the raw `.ff` bytes |
| Domain 1, `mp_x`, `WNP1`, subtype 0 | (1,2,4) | (9,2,4), role 2: a WJ01 document |
| kind 3, identity `""`, Domain 1 | — | (9,2,4), no records |
| Domain 2, `models/t6content/xmodels/<name>`, `MDL0`, subtype 5/0 | (1,2,4) | (9,2,4), role 2: SJ01 |
| Domain 2, `models/t6content/xmodels/<name>`, `ANM0`, any subtype | (2,1,0) | (2,1,0) |
| Domain 2, `materials/t6content/materials/<name>[.vmt]`, `MAT0`, subtype 0/1 | (1,2,4) | (9,2,4), role 2: MJ01 |
| Domain 2, `materials/t6content/images/<name>`, `TEX0`, subtype 0/2 | (1,2,4) | (9,2,4), role 2: TJ01, or (2,1,0) |
| Domain 2, `materials/t6content/tools/collision[.vmt]`, `MAT0` | (1,2,4) | (9,2,4): an untextured MJ01 |
| an owned identity with any other FourCC/subtype | (3,2,·) | (3,2,·) |
| anything else, including `*.fasset` spellings | (2,1,0) | (2,1,0) |

Every record echoes the request's identity, representation, PathId, AssetId and subtype. It also echoes the
FourCC, with one exception: a neutral document record carries WJ01, SJ01, MJ01 or TJ01, and the native bridge
converts it to the requested WNP1, MDL0, MAT0 or TEX0 before the engine compares.

- **Identities.** A T6 asset name is lowercased and every character outside `[a-z0-9_~$-]` becomes `%xx`. For
  example, `Mc/Mtl_Wall.Brick` becomes `mc%2fmtl_wall%2ebrick`. The resulting paths:
  - are injective and canonical;
  - have no extension, so the legacy material manager's `.vmt` and `materials/` spellings round-trip;
  - never end in `_vmt`.

  The MJ01 `path` is the request's identity. The legacy material manager accepts a provider MAT0 only when its
  `source_material` equals the `.vmt` spelling it asked for.

  A static mesh is `models/t6content/xmodels/<name>` for its XModel. Because the encoding escapes `.`, the last
  segment never has one, as the engine requires of a Model identity. The SJ01 `path` is the request's identity.
- **Static meshes, materials and images** are published once the map's level has been loaded, which happens on the
  first world capture of that map. The engine always captures the world before its dependencies. A map publishes
  every static mesh its world places, every material its zone lists (its definitions and its `,` references,
  resolved through the database) and every material its world and its static meshes draw with.
- **World (WJ01).** The document contains:
  - vertices as `[x,y,z,nx,ny,nz,u,v]`, in IW units and IW index order;
  - one surface per extracted draw run;
  - player-solid collision triangles, T6 contents `& 0x10011`, emitted as Source-solid contents `1` with the
    collision material;
  - the extracted entities, with `level_name` added to worldspawn;
  - `staticMeshInstances`, one per static model placement (`dpvs.smodelDrawInsts`), which makes the document
    version 2 (version 1 when there are none);
  - `logicalName` set to the map name, and `inputByteCount`/`inputChecksum` set to the size and FNV-1a 32 of the
    source evidence.

  Triangles the converter would reject as degenerate are dropped. Entities without a classname are dropped, and
  so are model-bearing prop entities (`static_mesh_object`, `physics_mesh_object`, and the older `prop_static`, `prop_physics*`, ...), which the converter rejects. None are
  extracted today.
- **Static models.** Each XModel's LOD 0 is published once, as an SJ01 static mesh. Its vertices are in model
  space and decoded as the world's. It has one section per drawn XSurface, whose material slot is that surface's
  material. Surfaces with a cameraRegion 10 material, or without a GfxPackedVertex array, are skipped, as retail
  does. An XModel whose LOD 0 draws nothing is not placed. Each placement becomes an instance:
  - `origin` is the placement origin;
  - `axes` are `axis[0]`, `axis[1]` and `axis[2]` as forward, left and up;
  - `scale` is the placement scale;
  - `collision` is false. Static models do not collide with player movement, and the world's collision comes from
    the clipMap.

  R_DrawStaticModelDrawSurfPlacement uses the scaled axis rows as the rows of the row-vector world matrix. So
  `axis[n]` is the model's `+X`/`+Y`/`+Z` in world space, which is what the instance axes mean. The instance form
  takes only rigid, right-handed placements with a uniform scale in [0.001, 1024]. The plugin checks each placement
  with the converter's own float arithmetic. A mirrored, non-rigid or out-of-range placement is baked into the
  world geometry instead, and the `world` command counts these by reason. On all 31 MP maps every placement
  (1297 to 6577 per map) is instanceable, so none is baked.
- **Models.** A Model request for a published static mesh is answered with its SJ01, which the bridge converts to
  MDL0. The runtime then asks for an animation of the same identity (`ANM0`, subtype 6). A static mesh answers
  NotFound, the only answer the runtime tolerates there. The mesh's materials are then requested as ordinary MAT0
  content.
- **Textures.**
  - The image is the database's live GfxImage of that name: the defining zone's (the map, `common_mp`, `patch_mp`,
    ...), or a default stub (a copy of `$white`, which is what retail draws; none of the 31 MP maps needs one).
  - An image with no pixels in the fastfile, the IPAKs or the loose images answers NotFound, as do cube and 3D
    images. The engine then installs its placeholder.

## Limits and failures

- **Capacity.**
  - `MaxRecords` 0 gives 7.
  - A source larger than `MaxInputBytes` gives 5.
  - An output larger than `MaxEncodedBytes` gives 6, and larger than `MaxRetainedBytes` gives 7. The output is the
    raw source, or a lower bound of the converted native product: WNP1 is at least 60 B per vertex plus 4 B per
    index, MDL0 at least 64 B per compacted section vertex plus 4 B per index, and TEX0 at least w·h·4.
  - Source evidence larger than `MaxTemporaryBytes` gives 7.
  - Capacity answers carry no records.
- **Failures.** No exception other than `ArgumentNullException` leaves Enumerate, Resolve or Capture. Every other
  failure answers (4,2,0) and is written to stderr (`T6Content: capture of ...`).
- **Transport.** A reply document is capped at 256 MiB (`GamePluginEntry.cs`), and the payload travels
  base64-encoded, so a payload may be at most 200,540,160 bytes. The WJ01 writer stops at that bound. With static
  models instanced, the MP worlds are 7.2 to 30.5 MiB of WJ01. For example, `mp_raid` is 21.4 MiB: 161,567 world
  vertices and 4,668 instances of 330 meshes. Baked, it was 2.94 M vertices, about 306 MB.
- **Dependency closure.** The runtime caps a world's Models, Materials and Textures together at 4096 assets and
  16,384 edges (`RuntimeLocalPlayCaptureLimits`). `mp_raid` needs 1488 assets (330 models, 752 materials, 406
  textures) and 1662 edges. The largest of the 31 MP maps is `mp_overflow`, with 2227 assets and 2643 edges.
- **Memory.** The resident zones map about 221 MiB (loaded in about 1.3 s) and stay until `Stop`; one level maps
  another 126-172 MiB with its faction zones (loaded in 1.1-2.6 s by the `database` command; `mp_raid` 159 MiB).
  With `mp_raid` loaded the managed heap is about 400 MiB. The current level's WJ01 payload and static meshes are
  kept with it. Per-map provenance, material policies and the identity index are small and are kept until `Stop`.

## Verification

```
FerriteCLI build projects/BlackOps2CSharp/BlackOps2CSharp.femproj --config Release
Plugins/T6Content/Binaries/Programs/T6ContentTests/T6ContentTests.exe provider "<install>" [map]
T6ContentTests.exe database "<install>" [map ...|all] [--verbose] [--teams <n>] [--find <type>:<name>]
T6ContentTests.exe world "<install>" [map ...]
T6ContentTests.exe images "<install>" [map ...] [--all]
T6ContentTests.exe zones "<install>/zone/all"
T6ContentTests.exe ui-assets "<install>" [--level <map>] [--verbose]
```

`ui-assets` boots the client zone set (the startup zones, then the front end) and checks the `T6.Content.Ui` APIs
over it: fonts and glyph lookup, font icons, localized strings, string-table lookups, the technique-2 state and
decoded images of the key 2D materials, and the Lua RawFiles. It then unloads the front end and checks that it is
gone, loads a level, returns to the front end, and loads the level again and a second map.

`database` loads the resident zones and then each map as a level, and checks that every `,` reference of every
loaded zone points at the registered entry, and that every level load releases the previous level (zone set, zone
memory, packs). It also checks that the level is exactly the map, the Com_FactionLookup zones for `--teams`
(default 2) and their `en_` companions, and lists every definition the level's zones share with the zone whose
definition is live. `world` and `images` extract every map (all MP maps by default) through one database. `world` also
checks the static meshes and instances against the SJ01/WJ01 rules, serializes the WJ01 to report its size, and
counts the placements it instanced, baked (by reason) or skipped. `zones` walks each zone file on its own (a
database holding only that zone) as a loader check.

The `provider` command drives the plugin through the same JSON transport and reply keys as the managed host and
the native bridge. It checks every answer against the engine's acceptance rules (canonical results, the record
collector and the candidate collector) and every document against a C# mirror of the WJ01/SJ01/MJ01/TJ01
converter. It covers:

- redirect precedence;
- the engine's preload flow: enumerate, source evidence, world, kind 3, then every Model (SJ01 converted to MDL0,
  then its ANM0 request, which must be NotFound), every world and static-mesh material, its `.vmt` spelling and its
  texture;
- the dependency closure against the runtime's 4096-asset and 16,384-edge limits;
- negative and capacity cases.

A capture that fails only because an extraction layer is still a `NotImplementedException` stub is reported
PENDING. If there is no world product, the material/texture chain runs over every material indexed from the zone.
