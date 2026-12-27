# Ferrite managed content-provider contract (as T6Content must implement it)

Static reading of the engine (nothing here was run). Paths are relative to the engine root.

## Transport
- `managed/Ferrite.ManagedHost/GamePluginEntry.cs`: JSON with `JsonSerializerDefaults.Web` (camelCase, byte[] = base64).
  Ops 1 Start, 2 Enumerate, 3 Resolve, 4 Capture `{request, kind, limits}`. Request/reply documents <= 256 MiB
  (a record payload is base64 inside the reply: keep payloads well under ~190 MiB; TJ01 rgba is base64 twice).
- **Any exception other than ArgumentException/JsonException permanently faults the plugin** (GamePluginEntry.cs:166-170).
  Catch everything and return status 4 (Failed), ownership 2, zero sizes.
- Native bridge `FerriteEngine/src/application_core/app/managed_external_content_provider_plugin.cpp`: capture records are
  forwarded only when `result.status == 9` (Produced) (:317); kinds 1/2 need exactly one record (:319). WJ01/MJ01/TJ01/SJ01
  are converted to WNP1/MAT0/TEX0/MDL0, and the record's representation text becomes the native one
  (`neutral_output_representation`, :328-339); other FourCC payloads pass through unchanged.
- Engine validation `FerriteEngine/src/engine_runtime/engine_runtime_provider.cpp`: record role must equal the expected role,
  storage <= 4, payload non-empty and within limits (:1477-1501); unless role 3, every record must echo the request's
  identity, representation, pathId, assetId, FourCC and subtype exactly; NotFound must be exactly (2,1,0) with zero sizes;
  Resolve results have required* = 0; Present/Produced capture needs >= 1 record and result.storage == record.storage
  (:1702-1778). Candidates: pathId == request's, assetId != 0, FourCC/subtype == request's, flags 0, <= 16384.
- AssetId = FNV-1a64 of the identity bytes (standard FNV-1a 64: offset 14695981039346656037, prime 1099511628211; asset identity contract V2, zero normalized to 1) — echo `request.AssetId`.

## Numbers (`flat_external_content_provider_factory.hpp:94-121`)
Domain 1 WorldCandidate, 2 Content. Status 0 Fresh(invalid), 1 Present, 2 NotFound, 3 MissingRepresentation, 4 Failed,
5 InputCapacityExceeded, 6 OutputCapacityExceeded, 7 ResourceCapacityExceeded, 8 UnsupportedBudgeting, 9 Produced,
10 Ambiguous. Ownership 0 Unresolved, 1 NoOwner, 2 Authoritative. Storage 0 Unknown, 1 Loose, 2 Archive, 3 Embedded,
4 Generated. Record role 1 SourceEvidence (raw bytes, FourCC 0), 2 NativeProduct (WJ01/MJ01/TJ01), 3 AuthoredDependency
(kind 3 only). FourCC LE: WJ01 0x31304A57, MJ01 0x31304A4D, TJ01 0x31304A54, SJ01 0x31304A53, WNP1 0x31504E57,
MAT0 0x3054414D, TEX0 0x30584554, MDL0 0x304C444D, ANM0 0x304D4E41. Subtype = `native_asset_subtype` =
NativeAssetProductKind + 1 (engine_runtime_provider.cpp): world 0, Material 1, Texture2D 2, TextureCube 3, Model 5,
Animation 6; a request made without a product kind carries 0 — always echo `request.RepresentationSubtype`.

## Runtime flow (preload path)
1. Enumerate Domain 1, FourCC WNP1, subtype 0, identity "" -> map candidates; a map is selected only when an enumerated
   identity equals the typed map name exactly.
2. Source evidence: Domain 1, FourCC 0, representation "" -> role 1 record with the raw source bytes, status 9.
3. World: FourCC WNP1 -> role 2 WJ01 record, status 9.
4. Authored capture: kind 3, identity "", Domain 1 -> must be Produced: return (9, 2, 4, 0, 0) with no records.
5. Every world dependency (canonical lowercase path; the WNP1 table lists every Material, then every Model, each
   sorted by path) is a required root (NotFound is fatal; captured_raw_world_source.cpp). Material -> MAT0 subtype 1
   role 2; Model -> MDL0 subtype 5 role 2, answered with an SJ01 record (see below). After an MDL0 decodes, the runtime
   asks ANM0 subtype 6 for the same identity: a static mesh answers NotFound (2,1,0), the only non-Produced answer it
   tolerates (MissingRepresentation or any failure aborts the world load). Each Model material slot -> MAT0 (a
   discovered dependency: NotFound tolerated, placeholder installed); each MAT0 texture -> TEX0 subtype 2 (NotFound
   tolerated), except a material shader's `textureCube` parameter -> TEX0 subtype 3 TextureCube, whose TEX0 must be
   a cube (a 2D answer is Malformed). Resolve precedes each Capture; only Present/Produced is captured.
Legacy world.cpp path also asks `maps/<n>.fasset`, `<n>.fasset`, `maps/<n>`, `<n>` (answer NotFound for non-map
spellings), materials as `<name>.vmt` and textures as `materials/<name>`: put texture paths under `materials/` and accept
an optional `.vmt` suffix on material lookups; record identity must still echo the request.
Budgets: 64 MiB per asset, 512 MiB worlds; limits: decoded = retained = output, records = 1. Capture closure
(`RuntimeLocalPlayCaptureLimits`, local_play_request_resolver.hpp): at most 4096 dependency assets (Models + Materials +
Textures together) and 16384 dependency edges.

## WJ01 (`FerriteEngine/src/asset_content/ferrite_neutral_asset_converter.cpp` convert_world)
`version` 1, or 2 exactly when `staticMeshInstances` is non-empty (a version 1 document with instances is rejected;
`WorldImportDocument.Version` is derived the same way); `logicalName` canonical lowercase (must equal the map name on the preload path); optional
`inputByteCount`/`inputChecksum` (must equal the source evidence size and its FNV-1a32 on the preload path);
`vertices` [x,y,z,nx,ny,nz,u,v] finite (UVs normalized); `indices` global < vertex count; `surfaces`
{firstIndex, indexCount >0 %3==0, material} (>= 1 required); `collisionTriangles` {points [[x,y,z]x3], material,
contents} — **a degenerate triangle (normal length <= 1e-8) rejects the whole document**; `renderCollision`;
`entities`: objects of string values, `classname` required; worldspawn keys merge; `level_name` names the world.
Units: Z-up inches (Source-compatible); IW positions pass through unchanged. Winding passes through (D3D12,
FrontCounterClockwise = 0, back-face culled unless NoCull) — keep IW index order.
Contents: the engine's object types (Source-numbered PhysicsContents bits, `Ferrite.Managed.CollisionObjectTypes`):
player-blocking when & MASK_PLAYERSOLID; 0x20 water / 0x10 slime become sensors (overlap volumes); an absent or zero
`contents` means Solid only for a surface without `gameContents`.

WJ01 **version 3** adds provider collision metadata (engine: WNP1 COL6; `version` is 1, 2 or 3 and a lower version
rejects every key below; `WorldImportDocument.Version` derives 3 from them):
- `physicalSurfaces`: up to 62 unique names (1..255 bytes) of SurfaceType1..N (UE Project Settings > Physical
  Surface; SurfaceType_Default, 0, is implicit). Hits report a surface's physical material name and its surface
  type (1-based position here, 0 = Default).
- per collision triangle, hull and hull face: `physicalSurface` (0 = Default: the surface's material's physical
  material, else 1..N), `surfaceFlags` (the provider's raw per-face flags, reported by hits; the engine only reads
  the Source NoDraw bit 0x80 under an IgnoreNoDrawOpaque mask); per triangle and hull: `gameContents`, the provider's
  own 32-bit contents word, filtered by queries (`CollisionObjectQueryParams.Contents`) and reported, never
  interpreted. A surface with `gameContents` and `contents` 0 is query-only (no engine simulation sees it).
- `collisionHulls`: `{points [[x,y,z] >= 4], material, contents, gameContents?, surfaceFlags?, physicalSurface?,
  faces [>= 4 {points (convex polygon, counter-clockwise about its outward normal), material? (the hull's when
  absent), surfaceFlags?, physicalSurface?}]}`. A degenerate face (Newell length <= 1e-8) rejects the document.
  Hulls become world convex hull collision: a query starting inside one is start-penetrating (all solid while it
  stays inside) and a point inside one has its contents (`World.GetPointContents`); a hit reports the face it
  entered through.
T6 publishes version 3 (T6ExtractionSpec.md section 4): contents = T6SurfaceTypes.EngineObjectTypes(retail contents),
gameContents = retail contents, surfaceFlags = retail sflags, physicalSurface = retail surface type, brushes as
hulls.

WJ01 **version 6** (`lightmap`, the Source-style lightmap with a base64 atlas) is retired: the engine refuses the member.
WJ01 **version 24** adds `bakedLightmap`: `{width, height, sunVisibility, atlasA, atlasB, vertices, surfaces}`, a
lightmap in the engine's LIT1 terms. `atlasA` is a binary-container section (uint16 x 4, one item per texel, within
8192x8192): RGB is the mean irradiance E0 (pi convention) and A is the baked sun visibility when `sunVisibility` is
true, otherwise exactly 1. `atlasB` is uint8 x 4 per texel: RGB is the luma direction `d * 0.5 + 0.5` in world axes
(`|d| <= 1`). `vertices` (float32 x 3) is parallel to world `vertices`, `[u, v, weight]` in normalized atlas space;
`surfaces` lists `{surface, uvMin, uvMax}` per lightmapped written surface in ascending order. The engine carries it as
the optional eighth WNP1 section (WNP1 version 3) and refuses a malformed one. T6 converts the retail lightmap
non-directionally: it decodes `GfxLightmapArray.secondary` into base radiance B and directional radiance D, writes
`E0 = pi * (B + D / 2)` with duplicated edge gutters into atlas A (alpha 1), a constant direction of zero into atlas B,
and remaps each `GfxPackedWorldVertex.lmapCoord`; surfaces with retail lightmap index 31 carry weight zero. The retail
direction layer and the baked primary-light visibility are not used (a later lighting product will carry them).

WJ01 **version 7** adds `providerQueryData` (engine: WNP1 COL9; required and non-empty at version 7, rejected
below): `[{key, formatVersion, data}]`, opaque blobs a game plugin reads back at run time through
`World.GetProviderQueryData(key)` (owner ABI v10). The engine carries them with the world through cook and package
and never interprets them. `key` is namespaced and unique: 3..128 bytes of `a-z 0-9 . _ -`, containing a `.`, with
no leading, trailing or doubled `.` (e.g. `t6.clipmap`); `formatVersion` is the blob's own u32 format version, which
its reader uses to decode older layouts; `data` is base64. At most 64 entries and 256 MiB in total. COL8 and older
worlds decode with none. T6 publishes `t6.clipmap` (T6ClipMapQueryData.md): the retail clipMap_t the T6 player
movement queries walk.
Spawns: any `info_player_*` or `*_spawn` classname counts (spawn_query.cpp:76-89); `info_player_start` is an OPlayerStart.
Each spawn's `origin` is an OPlayerStart location: the centre of the start's editor capsule (radius 40, half height
92), which is also where the spawned pawn's capsule centre goes. A source format whose spawn origins are foot
positions emits `origin + (0,0,92)` (`Ferrite.Managed.PlayerStart.FromFloorPoint`), independent of any project's pawn
size; dropping spawns onto the floor for the project's own capsule is GameMode behaviour (World.SweepSingle in
ChoosePlayerStart), not provider behaviour.
Also understood: `light_environment`, `point_light`, `spot_light`, worldspawn `skyname`. A plain entity of a model-bearing prop
class (`static_mesh_object`, `skeletal_mesh_object`, `physics_mesh_object`, `detail_mesh_object`, plus the older `static_prop`, `prop_static`, `prop_detail`, `physics_prop`, `dynamic_prop`, `prop_dynamic*`, `prop_physics*`)
carrying a `model` key rejects the whole document, in version 1 as well as 2: only `staticMeshInstances` author the
actor-to-Model binding. Place static meshes as instances. `materials` array is ignored by the runtime converter.

A sky is not a world key: it is a static mesh instance whose mesh's material is an IsSky material shader (MJ01
version 2 below), which the engine draws in its sky pass after the opaque world, at the far plane without depth write
(docs/neutral_world_sky.md). Place the mesh so it encloses the playable space (it is bounds-culled like any mesh).

`staticMeshInstances` (version 2, docs/neutral_static_mesh_instancing.md): `{mesh, origin [x,y,z], axes [forward,
left, up], scale, collision, targetname?}`. `world = origin + scale * (forward*x + left*y + up*z)`. Each axis finite and
unit length within 1e-3, pairwise orthogonal within 1e-3, right-handed (`dot(cross(forward, left), up) > 0`); `scale`
uniform in [0.001, 1024] (rejected, not clamped); mirrored/sheared/non-uniform placements must be baked by the provider.
`collision` defaults false (`solid 0`, no collision instance); true is `solid 6` with the mesh's collision. `mesh` is a
static-mesh identity (below) and must not also be a material identity of the world. Each instance becomes a
`static_mesh_object` Level actor after the plain entities; the WNP1 gains one Model dependency per distinct mesh and one
actor binding per instance. Mesh materials are not world dependencies (they are discovered from the MDL0). Limits:
1,000,000 actor bindings, 10,000,000 dependencies.

## SJ01 (convert_static_mesh) -> MDL0
Answer a Model request (Domain 2, `MDL0`, subtype 5) Produced with one role-2 record echoing the request (identity,
representation `MDL0`, pathId, assetId, subtype) whose FourCC is SJ01 and payload the JSON; the bridge converts it and
republishes it as MDL0. A world-declared Model that answers NotFound is fatal. Document: `version` 1; `path` = the
requested identity, canonical, **no `.` in its last path segment** (the runtime matches a prop's `model` key to its
dependency after stripping an extension); `vertices` [x,y,z,nx,ny,nz,u,v] mesh-local, finite; `indices` u32 < vertex
count; `sections` 1..4096 `{firstIndex, indexCount >0 %3==0, materialSlot}`; `materialSlots` 1..4096 material
identities (MJ01/MAT0); optional `collisionTriangles` [[x,y,z]x3] (a degenerate one rejects the document),
`renderCollision` (default false), `surfaceProp` (default `default`). Each section becomes one MDL0 mesh holding its
compacted referenced vertices (72-byte VertexRecord each, 4 bytes per index); one LOD, no skin/animation; MDL0 caps
4096 materials/meshes, 4M vertices and 16M indices per mesh, 4M collision triangles. Zero-area render triangles still
draw.

## KJ01 (convert_skeletal_mesh) -> MDL0 and AJ01 (convert_animation_set) -> ANM0
A skeletal Model is two documents of the **same identity** (`path`, canonical, no `.` in the last segment): the
runtime asks MDL0 (subtype 5) and then ANM0 (subtype 6) of it, both Produced with one role-2 record whose FourCC
is KJ01 (0x31304A4B) / AJ01 (0x31304A41) and payload the JSON; the bridge converts them to MDL0 v5 / ANM0 v4. Both
share one skeleton of at most 256 bones (the MDL0 skin palette); every converter diagnostic names its document.
- **KJ01** (`version` 1, UE USkeletalMesh): `boneCount` 1..256; `materialSlots` 1..4096 identities;
  optional `surfaceProp`, `lodHysteresis` [0, 1); `lods` 1..16 `{screenSize (finite, > 0, strictly descending;
  LOD 0 normally 1.0), vertices [x,y,z,nx,ny,nz,u,v] (model-space reference pose), skin (one entry per vertex:
  1..8 `[bone, weight, ...]` pairs, bones < boneCount and distinct within a vertex, weights finite and >= 0, at
  least one > 0), indices (< vertex count), sections 1..4096 {firstIndex, indexCount > 0 %3 == 0, materialSlot}}`.
  Each LOD becomes one body group / submodel whose meshes are the sections (compacted, tangents derived from the
  UV gradient); the four strongest influences are kept in weight order and renormalized (MDL0 v5 carries four).
- **AJ01** (`version` 1, UE USkeleton + UAnimSequence): `bones` 1..256 `{name (unique), parent (-1 or an earlier
  index), translation [x,y,z], rotation [x,y,z,w] (parent-relative reference pose; inverse binds are derived by
  the engine from the composed chain)}`; `clips` 1..32767 `{name (unique), framesPerSecond > 0, frameCount
  1..1000000, looping, additive?, tracks [{bone (< bone count, once per clip), samples (base64 little-endian
  float32 tx,ty,tz,qx,qy,qz,qw per frame: 28 * frameCount bytes; rotations are normalized on import)}],
  notifies [{name, time (fraction of the clip in [0, 1], ascending)}]}`; a clip's tracks are the bones it drives
  (its bone mask); undriven bones keep the reference pose. Optional `hitboxes` `[{bone, group (an integer the
  content owns, reported by hits and never interpreted), name, mins, maxs (mins <= maxs, bone space)}]` (one hit
  box set) and `sockets` `[{name (unique), bone, translation, rotation}]` (attachments). Clips become one studio
  sequence each with the notifies as events; the sequence/clip looping flag is `kStudioSequenceLoopingFlag`.
- Materials of a Model are discovered from the MDL0 (MAT0 of each slot), as for SJ01.

## MJ01 / TJ01
MJ01: `version` 1 or 2, `path` (identity), `texture` (optional, base only), `translucent`, `alphaCutoff` (0..1), `noCull`.
Shader fixed (LightmappedGeneric), usage WorldSurface.
MJ01 version 2 adds `shader`, a material shader (docs/material_shaders.md, the UE Material counterpart): `domain`
`surface`, `shadingModel` `unlit`, `blendMode` (`opaque`, `masked`, `translucent`, `additive`, `modulate`,
`alphaComposite`), `twoSided`, `isSky`, `opacityMaskClipValue`, `hlsl` (the provider's own HLSL against the engine's
material template), `vertexEntry` (optional), `pixelEntry`, and `parameters` {`name` (HLSL identifier), `type`
`scalar` | `vector` | `texture2d` | `textureCube`, `value` (number or 4 numbers) or `texture` (an identity) and
`sampler` {`filter`, `addressU/V/W`, `maxAnisotropy`}}. It converts to MAT0 version 10 (WorldSurface, shader
`MaterialShader`); each texture parameter becomes a texture reference requested as TEX0 subtype 2 or 3 by its kind.
`texture`, `translucent`, `alphaCutoff` and `noCull` are rejected together with `shader`.
TJ01: `version` 1, `width`, `height` (w*h <= 268,435,456), `rgba` base64 exactly w*h*4 bytes; RGBA8, one mip.
TJ01 version 2 requires `dimension`: `2d` (as version 1) or `cube`: square `width` == `height`, no `rgba`, and `faces`,
six base64 RGBA8 faces of w*h*4 bytes each in TEX0/D3D face order +X, -X, +Y, -Y, +Z, -Z (one mip). Answer a TEX0
subtype 3 (TextureCube) request with it; a cube identity requested as subtype 2 is MissingRepresentation.

## Not expressible today (would need a generic WJ01/SJ01/MJ01 extension)
Brush submodels as movable collision attached to actors (world convex hulls are worldspawn only), per-bone / hit-box
collision of skeletal models (HitResult.BoneName is reserved and empty), mirrored, sheared or non-uniformly scaled
static-mesh placements (bake instead), static-mesh LODs and baked per-instance
lighting (instances draw unlit), per-vertex colour, normal maps/layers, lit material shaders,
water rendering, brush submodels, reflection
cubemaps, decals, PVS.

