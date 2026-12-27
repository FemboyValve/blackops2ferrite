# T6 (Black Ops II PC) extraction spec — retail evidence

Retail-evidenced semantics the T6Content plugin relies on when it turns loaded zone memory
(`Source/T6Content/Loader`, layouts in `Layout.g.cs`) into neutral Ferrite content. Addresses are
CoDMPServer_s_PC.exe unless marked t6mp. Sources: the recovered retail project `E:\GitHub\BlackOps2`
(CILnn = `Engine/Modules/CIL_library__CIL_module_6a6a5bf2/source_partnn.cpp`, GT =
`Engine/Include/ghidra_types.h`), constants read from the retail exe, and the client reconstruction
under `Game/Client/Executable/modules`. Items marked UNVERIFIED must not be relied on.

## 1. World vertices (HIGH)

Input layout `s_streamSourceInfo` (exe 0x00ab6030), VERTDECL_PACKED_WORLD, stream 0, stride 36:
POSITION @0 R32G32B32A32_FLOAT (xyz + binormalSign as w), COLOR @16 R8G8B8A8_UNORM, TEXCOORD_0 @20
R16G16_FLOAT, NORMAL @24, TANGENT @28 (R10G10B10A2 fetch, CPU-signed, see below), TEXCOORD_1 (lightmap)
@32 R16G16_UNORM. VERTDECL_PACKED (XModel GfxPackedVertex) is the same without lightmap, stride 32.

CPU reader R_MarkFragments_BrushSurface 0x008c0030 (CIL107:1372):
```
idx  = g_worldDraw->indices[tris.baseIndex + 3*t + k]          // u16
vtx  = vd0.data + tris.vertexDataOffset0 + idx*36              // BYTE offset
xyz  = float[3] @ +0
lmap = u32 @ +0x20 : s = (p & 0xFFFF)/65535, t = (p >> 16)/65535
```
PackedUnitVec (DecN4; g_XMMaskDec4 0xad4360, g_XMXorDec4 0xad4370, g_XMAddDec4 0xad4390, DecN4Mul 0xb5e360;
also R_SkinXSurfaceRigid 0x008ef790):
```
sext10(v) = ((v ^ 0x200) - 512)
n = (sext10(p & 0x3FF), sext10((p >> 10) & 0x3FF), sext10((p >> 20) & 0x3FF)) / 511
```
PackedTexCoords = IEEE half2, s = low 16 bits, t = high 16 bits (Vec2PackTexCoords inlined at 0x008cbd60).
color bytes = R,G,B,A (A confirmed; RGB order MEDIUM from DXGI format). binormalSign ±1 (cross convention UNVERIFIED).

srfTriangles_t (R_DrawTriangles 0x008e8450, R_DrawTrianglesLit 0x008e8140): vd0 is bound at byte offset
`vertexDataOffset0`, stride 36; `DrawIndexed(triCount*3, baseIndex, 0)`; indices (u16, GfxWorldDraw.indices
from baseIndex) are relative to the vertex at byte offset vertexDataOffset0. `firstVertex` has no PC reader
(UNVERIFIED — do not use). vd1 holds layered-material extra streams (ignore for base layer).

## 2. Drawable world surfaces (HIGH ranges)

`dpvs.surfaces` has `GfxWorld.surfaceCount` entries (world + brush submodels). World surfaces are
`surfaces[0 .. models[0].surfaceCount)` (R_SortWorldSurfaces 0x008bc740). Draw ranges
(R_AddAllBspDrawSurfacesCamera 0x008d9ae0) index surfaces[] directly: lit opaque [litSurfsBegin,litSurfsEnd),
lit translucent [litTransSurfsBegin,litTransSurfsEnd), emissive opaque, emissive translucent. Skip
`GfxSurface.flags & 8` (NO_DRAW). Flags: 1 CASTS_SUN_SHADOW, 4 IS_SKY, 8 NO_DRAW, 0x10 CASTS_SHADOW,
0x20 QUANTIZED (no PC reader), 0x40 NO_COLOR. Brush submodel n (entity "model" "*n") draws
`surfaces[models[n].startSurfIndex .. +models[n].surfaceCount)` at the entity origin/angles.

## 3. Static models (HIGH)

Draw every `dpvs.smodelDrawInsts[i]`, i < smodelCount (stride 152). Placement
(R_DrawStaticModelDrawSurfPlacement 0x008ee610, CIL105:1331): `world = origin + scale*(v.x*axis[0] + v.y*axis[1] + v.z*axis[2])`.
The function writes `axis[i] * scale` as row i of the row-vector world matrix and `origin - eyeOffset` as row 3,
so axis[0], axis[1], axis[2] are the model's +X, +Y, +Z in world space (forward, left, up). It draws any matrix
(no orthonormality requirement); on the 31 retail MP maps all 121,393 placements are rigid (unit, pairwise
orthogonal axes within 1e-3), right-handed and scaled within [0.001, 1024] (T6Content `world` command).
LOD0 (R_SkinStaticModelsCameraForLod 0x008b8920): `li = model.lodInfo[0]`; for i < li.numsurfs:
`surf = model.surfs[li.surfIndex+i]`, `mat = model.materialHandles[li.surfIndex+i]`; skip `mat.cameraRegion == 10`.
XSurface: verts0 = GfxPackedVertex[vertCount] (stride 32, decode as §1), triIndices = u16[triCount*3] local to
verts0; flags 1 QUANTIZED (verts0 absent: unsupported). Ignore bones/vertLists for static models.
Static models do not collide with player movement (only point traces).

## 4. Collision (HIGH unless marked)

Player movement uses GJK (PM_playerTrace 0x846d50 -> gjk_player_trace 0x853d20) against: brushes as convex
hulls of `cbrush_t.verts[0..numverts)`; partitions as convex hulls of
`clipMap.verts[info.uinds[fuind .. fuind+nuinds)]`. Walkable: normal.z >= 0.7.
Triangle soup: `triIndices` u16 triples absolute into `clipMap.verts`; partition covers tris
[firstTri, firstTri+triCount) (triCount u8). aabbTrees: childCount==0 -> leaf with `u` = partition index,
else children aabbTrees[u .. u+childCount); `info.materials[tree.materialIndex]` (ClipMaterial) gives
contentFlags/surfaceFlags. Leaves (cLeaf_s): brushes via info.leafbrushNodes[leafBrushNode] when
mask & brushContents; terrain aabbTrees[firstCollAabbIndex .. +collAabbCount) when mask & terrainContents.
Brushes: 6 axial planes implicit from mins/maxs (axial_cflags[i][j], i=0 mins/1 maxs); sides[0..numsides) are
the non-axial planes (MEDIUM); hit cflags = brush.contents. World = cm.nodes BSP; submodel n = cmodels[n].leaf.
Player-solid world contents: `contents & 0x10011` (SOLID 0x1 | GLASS 0x10 | PLAYERCLIP 0x10000).
Other contents: 0x20 water, 0x800 sky, 0x20000 monsterclip, 0x8000000 detail, 0x10000000 structural.
Surface flags: 0x4 sky, 0x8 ladder, 0x2 slick, 0x80 noDraw, 0x2000 noSteps, 0x4000 nonSolid.

Collision classes and surface types (HIGH, retail table): t6mp `infoParms` 0x00d64520 (66 rows of `infoParm_t` {name,
clearSolid, surfaceFlags, contents, toolFlags} and a null row; identical in CoDMPServer at 0x00bc5770), transcribed in
`T6SurfaceTypes.InfoParms`. Surface type = `(sflags >> 20) & 0x3f`; `Com_SurfaceTypeToName` (t6mp 0x0064e8f0) names
types 1..31 `infoParms[type - 1]` (bark, brick, carpet, cloth, concrete, dirt, flesh, foliage, glass, grass, gravel, ice,
metal, mud, paper, plaster, rock, sand, snow, water, wood, asphalt, ceramic, plastic, rubber, cushion, fruit,
paintedmetal, player, tallgrass, riotshield) and every other value "default". Contents classes from the same table:
0x2 foliage, 0x10 glass, 0x20 water, 0x40 canShootClip, 0x80 clipmissile, 0x200 vehicleclip, 0x400 itemclip,
0x800 sky, 0x1000 ai_nosight, 0x2000 clipshot, 0x10000 playerclip, 0x20000 monsterclip, 0x1000000 mantle,
0x8000000 detail, 0x10000000 structural, 0x80000000 noDrop.

Surface flags a trace reports (HIGH):
- Bullet / point traces (CM_TraceThroughBrush, server 0x006570a0): the lead side's `sflags`: the six axial planes are
  tested first (i = 0 mins / 1 maxs, axis j: `axial_sflags[i][j]`), then `sides[k].sflags`; ties keep the earlier
  plane; `cflags` = brush contents. A start inside the brush reports `axial_sflags[1][2]` / `axial_cflags[1][2]`.
- Player traces (GJK, fill results in phys_gjk_collision_detection): brush contents and `get_material_from_brush`
  (t6mp 0x0051fdf0, server 0x007445b0): the top face `axial_sflags[1][2]` unless it equals caulk (`s_caulk_sflags`,
  the surfaceFlags of the first ClipMaterial named exactly "caulk", else 0x7ffffffe); then the non-caulk side with the
  largest `(n.y + n.x) * 0 + n.z` above -10.0 (t6mp constant 0x00c1bc54); then the first non-caulk
  `axial_sflags[i][j]`; else caulk.
- Terrain partitions: the aabb tree root's ClipMaterial `surfaceFlags` / `contentFlags`.

Publication (WJ01 version 3, FerriteProviderContract.md): every collision class is gathered (the leaf / brush-node gates
take any non-empty contents). Brushes are convex hulls of their verts; each hull face takes the flags
CM_TraceThroughBrush reports for a trace hitting it straight on (along its inward normal through its centroid): the
lead plane among the axial planes (retail order, i then j) and sides[], ties keeping the earlier plane. For a face on a
brush plane that is its plane; on mp_raid a minority of faces lie on no brush plane (the plane set and the vertex hull
differ, e.g. chamfers sides[] omits) and take the bounding plane a bullet would enter through. The hull itself carries
get_material_from_brush and the brush contents. Brushes without volume are published as their faces'
triangles. Terrain triangles carry their tree material. Each surface: `contents` = engine object types
(SOLID -> Solid, GLASS -> Window, WATER -> Water, PLAYERCLIP -> PlayerClip, MONSTERCLIP -> MonsterClip; every other
class none), `gameContents` = the retail contents, `surfaceFlags` = the retail sflags, `physicalSurface` = the surface
type when 1..31 (else 0, Default), and the world's `physicalSurfaces` are the 31 names above, so SurfaceType<k> is retail
type k. Retail masks therefore select retail surfaces unchanged (`CollisionObjectQueryParams(None, mask)`), e.g.
GScr_PlaceSpawnPoint's 0x2818011 in WalkingGameMode.

## 5. Materials (HIGH unless marked)

MaterialTextureDef.semantic: 0 2D, 1 FUNCTION, 2 COLOR_MAP (diffuse), 5 NORMAL_MAP, 8 SPECULAR_MAP,
10 OCCLUSION_MAP, 12..27 COLOR0..15. nameHash = R_HashString 0x008a1130
(`h = h*33 ^ ((signed char)c | 0x20)`): colorMap 0xA0AB1041, normalMap 0x59D30D0F. Key on semantic first.
State bits: `stateBitsTable[stateBitsEntry[techType] + pass]`; for a static port use the first non-null of
techType 5, then 4, then 6..14, then 3. loadBits[0]: blend enabled iff `& 0x700`; alpha test `& 0x1800`
(0x800 none, 0 GT_0, 0x1000 GE_128); cull `& 0xC000` (0/0x4000 none, 0x8000 back, 0xC000 front; clockwise is
front). loadBits[1]: bit 1 depth write. Classification (MEDIUM): translucent = blend enabled or no depth write;
alpha-tested = not translucent and alpha test != none; for world surfaces prefer the dpvs lit/litTrans ranges.

## 6. Images and IPAK (HIGH unless marked)

Load_Texture (t6mp 0x0074e9a0) branches on loadDef.resourceSize:
- != 0: pixels in the fastfile; loadDef.format is a DXGI_FORMAT, data @12, face-major then mip 0 first; full
  chain unless loadDef.flags & 2.
- == 0: streamed; Image_LoadFromIPak (t6mp 0x00777850, ipak_client.cpp:540) reads streamedParts[0]; falls back
  to loose images/<name>.iwi.

GfxStreamedPartInfo (24 bytes @ GfxImage+36): levelCountAndSize @0 (uncompressed size = >>4), hash @4,
w/h @8, offset @12 (file-absolute), @16 size:28|ipakIndex:4, @20 flags.
IPAK: 0x800-byte header: u32 magic 'KAPI' (0x4950414B), u32 version (high half 0x0005), u32 size, u32
sectionCount, IPakSection[] @0x10 {type, offset, size, itemCount}; type 1 INDEX, 2 DATA (last wins).
INDEX = itemCount x {u64 key; u32 offset; u32 size} sorted by key. Match only images with GfxImage.streaming
(@27) != 0: key.hi = GfxImage.hash (@76), key.lo = streamedParts[0].hash (@40); data at
DATA.offset + entry.offset, size = entry.size & 0x0FFFFFFF. Packs scanned in slot order; "textures" has
priority 1, others 0 (higher priority overrides).
Packs to open (IPak_AddPackfilesForZone t6mp 0x006fdad0): each `ipak_read` value of the zone's KeyValuePairs
-> zone/all/<v>.ipak, else zone/<language>/; if <v> starts with "base" also mp and so (MP) or zm (ZM) from
zone/all plus <langAbbr><v> (e.g. en_base) from zone/<language>/. Pack slots are global (s_loadedPackfiles[16],
refcounted): every loaded zone registers its packs in load order, and IPak_RemovePackfilesForZone (server 0x00826130)
releases the zone's own `ipak_read` packs when it unloads (Docs/T6ZoneLoadOrder.md).
DATA chunks (IPak_ReadImageData t6mp 0x00785320): walk from offset while < size; 128-byte header
{u32 countAndOffset (low 24 = output offset, byte3 = command count); u32 commands[31]}; command low 24 =
compressed size, byte3 = type: 0 raw copy, 1 LZO1X, other = skip (padding). Next chunk at
align128(cursor + 0x80 + sum(sizes)). Output is a complete IWI v27 file.
IWI v27 header 0x40: "IWi", version 0x1B, u8 format, u8 flags, s16 dims[3], float gamma,
u8 maxGlossForMip[16], int fileSizeForPicmip[8]; data at 0x40. Formats: 1 R8G8B8A8, 5 A8, 0x0B BC1,
0x0C BC2, 0x0D BC3, 0x0E BC5, 0x13 R16G16B16A16F. Flags: 2 no mips, 4 cube, 8 3D, 0x10 streaming.
IWI data order: smallest mip first, largest last; faces consecutive within a mip (reverse of fastfile).

## 7. Map entities (HIGH format, LOW classname list)

`clipMap_t.mapEnts -> MapEnts.entityString` (G_SpawnEntitiesFromString 0x005f4910): repeated
`{ "key" "value" ... }`, first block worldspawn. Vectors "%f %f %f"; angles "pitch yaw roll" degrees.
Spawn prefixes (G_IsSpawnPoint 0x00679d00): mp_dm_spawn, mp_tdm_spawn*, mp_ctf_spawn*, mp_dom_spawn*,
mp_sab_spawn*, mp_sd_spawn*, mp_twar_spawn*, mp_wager_spawn*, mp_uspawn_point.
Spawn origins are foot positions: ClientSpawn (0x00577260) copies them into ps.origin with bounds playerMins
(-15,-15,0) .. playerMaxs (15,15,70) (0x00ab6c50/0x00ab6c5c); GScr_PlaceSpawnPoint (0x005e14b0) then drops the spawn
onto the floor (capsule trace up 128, down 262144). A Ferrite PlayerStart is an OPlayerStart whose location is the
centre of its editor capsule standing on the floor point, so the provider emits every spawn origin as
`PlayerStart.FromFloorPoint(origin)` (origin + PlayerStart.CapsuleHalfHeight; T6WorldEntities.PlayerStartOrigin).
The floor drop is gametype script behaviour and runs in BlackOps2CSharp's WalkingGameMode.ChoosePlayerStart (a
1:1 GScr_PlaceSpawnPoint over the engine's World.SweepSingle).

## 8. Sky (HIGH; shader semantics from the zone's own bytecode)

GfxWorld.skyBoxModel (char* @36) names an XModel. R_LoadWorld (server 0x008ba400) precaches it into
`g_skyboxModel`; R_AddSkyboxModel (0x008cdb10) places it every frame at the eye, scale 1, rotated about +Z by
r_skyRotation (default 0; no MP map script sets it); R_AddSceneEntSurfs_SceneModels (0x008838f0) draws it as a scene
model. On all 31 retail MP maps it is one LOD-0 surface (316 verts, 448 tris) forming a closed dome that encloses its
origin (signed solid angle 4 pi), with one material of cameraRegion 3 (EMISSIVE_OPAQUE) and technique set
`mc_skycubemaphdr_1f117w7u`; technique 3 (TECHNIQUE_EMISSIVE, also 2) is one pass of
`pimp_shader_skycubemaphdr_2306aa25.hlsl` (vs_4_0/ps_4_0, disassembled with D3DDisassemble from the zone):
```
VS  r = worldMatrix(3x3) * v                        // dp3 rows: translation dropped
    clip = viewProjection * float4(r, 0)            // w = 0: the dome draws at infinity (depth test LE, write on)
    lookup = (dot(v.xy, R.yz), dot(v.xy, R.xy), R.w < 0 ? -v.z : v.z)   // R = skyBoxRotationSize (0xD8E38A65)
PS  t = colorMap.Sample(lookup)                     // TextureCube, the COLOR_MAP image (mapType 5)
    c = skyColorParms.x > 0 ? t.rgb / (t.a + 1e-6) : t.rgb * t.rgb     // skyColorParms = 0x1471F5E1
    c = lerp(c, sample(lookup.xyw) decoded, skyTransition)             // r_skyTransition, default 0
    c = colorMatrix * c * skyColorParms.y * skyColorMultiplier        // identity / 1 at the dvar defaults
    c = fog(c, weight skyColorParms.w); out = sqrt(c * hdrControl0.x) // scene fog, exposure, gamma-2 target
```
colorMatrix is R_SetSkyColorMatrix (0x00890750): colorTempMatrix(r_skyColorTemp) with r_skyColorTemp defaulting to the
reference temperature, i.e. the identity after its 1/1024 quantization. skyColorMultiplier is
R_SetSkyDynamicIntensity (0x00891e70): lerp(r_sky_intensity_factor0, factor1) = 1 at the defaults. hdrControl0.x is
R_SetHDRControlConstants' postFxInfo->exposureRemap. Every MP sky has skyColorParms.x = 1 (RGBD decode); the cube
images are BC3 (DXGI 77), 512 or 1024 square, all IPak-streamed; IWI cube faces are D3D11 array slices in D3D order
(Image_LoadDxtc 0x008e44f0 subresource face * levels + level).

T6WorldSky publishes exactly that, with no sky-specific engine support: the XModel as an SJ01 static mesh placed by a
WJ01 `staticMeshInstances` entry (centred on the world bounds, uniformly scaled to enclose them, scale <= 1024, like a UE
BP_Sky_Sphere; the w = 0 transform makes the image independent of the placement), and its material as an MJ01 version 2
`shader` material (Surface, Unlit, Opaque, IsSky; docs/material_shaders.md) whose HLSL is the retail vertex and pixel
program transcribed one statement per instruction (T6SkyShader.cs, generated by Tools/transcribe_sm4.py from the
zone's own bytecode; Extract refuses a program whose DXBC checksum differs -- VS d5f2886e83fae46f566c8aff744f7916,
PS 9427b0ccc3f3fbb0ea6d2af25b67acfd, identical on all 31 MP maps, `T6ContentTests sky`). Its parameters are the
material's skyBoxRotationSize and skyColorParms, the code constants at their retail defaults (skyTransition 0,
skyColorMultiplier 1, identity colour matrix), hdrControl0 = (remap, 0, 1/remap, 1/remap) with remap =
2^-(exposure + 2) from the map's GfxWorld.sunParse.initWorldSun.exposure (3 on mp_raid), and the cube image as a
`textureCube` (TJ01 version 2 cube, level 0 of each face) with the pass's sampler state. The engine's view-projection
and world matrix replace cb0[36..39] and cb3. The retail output is gamma 2 (o0 = sqrt(radiance * remap)); the
material writes o0 squared as linear emissive colour into Ferrite's HDR scene target. Ferrite draws IsSky materials in
its sky pass at the far plane without depth write, which is what the retail w = 0 dome with depth test LE produces.

## 9. Primary lights (HIGH; G-B6a, WJ01 v11 `lights`)

Source: `comWorld.primaryLights[0 .. GfxWorld.primaryLightCount)` (ComPrimaryLight, 0xc4 bytes, ghidra_types.h:33414;
GfxWorld.primaryLightCount @264, sunPrimaryLightIndex @260). R_InitPrimaryLights (t6zm 008a8b80) copies each into
the frame's GfxLight (ghidra_types.h:40427) field by field (exponent as a zero-extended int; a type-2 spot narrows to
3 SPOT_SQUARE when roundness == 0, or 4 SPOT_ROUND when round, symmetric (aAbB.x == .z, .y == .w) and cookie-less),
then overwrites slot sunPrimaryLightIndex with GfxWorld.sunLight. Slot 0 is the "no light" slot.
T6WorldLights publishes every slot except 0 and the sun as one WJ01 version 11 light (docs/managed_world_lights.md):

| WJ01 | retail |
| --- | --- |
| `stableId` | the primary light index (refdef.primaryLights slot; G-B6b drives it by this id) |
| `kind` | type 2..4 `spot`, 5 `point` (other types: PORT-OMITTED, logged) |
| `position` | origin |
| `direction` (spot) | -dir (dir points at the light: SP_light t6mp 005690d0 takes the entity angles from -dir) |
| `color`, `intensity` 1, `units` unitless | diffuseColor.rgb: code constant 1 (R_SetLightProperties 008f28a0) |
| `attenuationRadius` | radius |
| `outerConeAngle` / `innerConeAngle` (spot) | acos(cosHalfFovOuter) / acos(cosHalfFovInner), degrees |
| `castShadows` | canUseShadowMap (R_AddPotentiallyShadowedLight 008a7da0) |
| `shadowResolution` | 512 << sm_spotQuality (R_ResizeSpotShadowmapRenderTarget_PC 008daec0; registered 0) |
| `mobility` | movable when CG_PrimaryLight (00436ff0) may move it (translationLimit > 0) or turn it (rotationLimit < 1), else stationary |

Units (read from the zone's own technique 7 SPOT and 13 OMNI pixel programs of `wpc/ap_interior_plastic_tile`, mp_raid,
fxc /dumpbin): `albedo * (lightmap + N.L * cb0[78].rgb * attenuation) (+ specular)`, then the fog lerp,
`* hdrControl0.x`, `sqrt`; cb0[78] is code constant 1 = diffuseColor. So diffuseColor is linear radiance in the
lightmap's units before hdrControl0 (T6SceneRadianceContract.md), the same `albedo * (lighting + radiance * N.L)` form as
the DefaultLit template's Forward+ term: intensity 1, unitless. On every light of mp_raid and zm_transit
ComPrimaryLight.color equals diffuseColor.

Retail attenuation (both programs): `smoothstep(saturate(a) * saturate(b)) * saturate(dAttenuation / d^2)` with the
fade-in / fade-out windows of falloff (code constants 5.zw / 6.zw; 143 of the 144 lights published on mp_raid and
zm_transit have falloff = (0, radius, 0, 0), a window of smoothstep(1 - d / radius); mp_raid light 3 has
(100, 450, 275, 100): fade-in 100..275 times fade-out 100..450), times for a spot the aAbB / roundness superellipse window over the spot
projection (code constants 7..9, 11, 12) and the cookie (t12, code constants 3 / 14), times the baked primary light
visibility (lightmap secondary layer alpha). The engine's falloff is (1 - d/r)^2 and a smoothstep between the cone
cosines: PORT-DIVERGENCE, an engine request (Status/G-B6a.md). `T6ContentTests world-lights` prints retail / engine
attenuation per light at r/4 and r/2.

PORT-OMITTED (no WJ01 field): exponent (0 on every published light), the falloff / dAttenuation curve, the spot window
(aAbB, roundness), the cookie (defName attenuation image, cookieControl0..2), cullDist (R_ChooseShadowedLights 008a7f00
drops the shadow beyond it), shadowmapVolume (R_CheckShadowMapVolume), priority, the per-surface primary light
(GfxSurface.primaryLightIndex: retail lights a surface with exactly one primary light), and the shadow of an omni light
with canUseShadowMap (retail renders it as a spot shadow view through R_AddSpotShadowsForLight 008d9140 with the
type-5 shadow cone of code constant 3; the engine's point shadow is a cube): published unshadowed, logged per light.

Counts: mp_raid 6 slots (sun 1), 4 published spot lights, all shadowed, 0 omitted. zm_transit (Town / TranZit share
the base ComWorld) 142 slots (sun 1), 140 published (96 spot, 44 omni), 76 spots shadowed, 26 omni shadows
omitted. All well below the keyed-light limit (256) and Forward+'s 1024.

## 10. World sun (HIGH; G-B14e, WJ01 v22 `directionalLight`)

Source: `GfxWorld.sunParse.initWorldSun` (SunLightParseParams @64; GfxWorldSun: control @0, angles @4 (pitch, yaw, roll in
degrees), ambientColor @16, sunCd @32 (rgb, intensity), sunCs @48, skyColor @64, exposure @80). `T6WorldSky.ReadSun` reads it
once per world; the sky takes its `exposure` from the same read (section 8).

Retail chain: R_LoadWorld (server 008ba400) -> R_CopyParseParamsToDvars (008ba1a0: `r_lightTweakSunLight` = sunCd.w,
`r_lightTweakSunColor` = sunCd.rgb, `r_lightTweakSunDirection` = angles) -> R_UpdateLightsFromDvars (008ba080) ->
R_CopyParseParamsFromDvars (008b9fb0: the world's sunParse with sunCd and angles taken back from those dvars) ->
R_InterpretSunLightParseParamsIntoLights (008a8a20, `gfx_d3d_r_bsp_load_obj.cpp:252-301`), which writes `GfxWorld.sunLight`
(type 1):

| WJ01 `directionalLight` | retail |
| --- | --- |
| `direction` | GfxLight.dir = (cos p cos y, cos p sin y, -sin p), p / y = angles.x / .y * 0.01745329238 (mulss, then fsincos stored as float; -sin by xorps). It points from the scene toward the sun (GfxLight.dir points at the light, as for the spot lights of section 9); the lit programs' `sunPosition` (code constant 0x29). |
| `radiance` | GfxLight.diffuseColor.rgb = sunCd.rgb * sunCd.w (three mulss): the lit programs' `sunDiffuse` (code constant 0x2a, `gfx_d3d_rb_light.cpp`), linear radiance in the lightmap's units, the same `sunDiffuse * visibility * N.L` term the engine's baked-direct path applies. |
| `ambient` 0 | GfxWorldSun.ambientColor is no lit-program term (the lightmap carries the ambient). |
| `castShadows` true, `csm` true | retail draws the sun's cascaded shadow map (sm_enable / sm_sunEnable are runtime dvars, no world data). |

`T6WorldSky.InterpretSun` is the one formula: the world record and the dynamic models' sunlight (`T6LightGrid.ReadSunlight`,
the per-primitive sun direction / radiance) use it, so they agree bit for bit. cos / sin are computed in double and rounded
to float (retail: x87 fsincos rounded to float; a one-ulp difference is possible in rare double-rounding cases).

The dvar round trip is the identity for in-domain values. Dvar_SetVariant (007005f0) keeps the dvar's previous value when the
new one is outside the registered domain (Dvar_ValueInDomain 006ffb60, per component, reject when min > v or v > max):
angles [-360, 360] (each of pitch, yaw, roll), sunCd.rgb [0, 1] (LINEAR_COLOR_RGB, registration 00701d30), sunCd.w [0, 32].
The previous value depends on what ran before the map load, so such a world is PORT-OMITTED: `T6WorldSun.Unsupported` names
the value, the extractor logs `T6Content: '<map>' PORT-OMITTED world sun: ...; no directionalLight is published` and the
document keeps its lower version. A world with a published record is lit by it alone: the engine adds no
`light_environment` / fallback sun (docs/world_directional_light.md; load log `world '<name>' sun: directional light record ...`).

Checks: `T6ContentTests provider` (shape: the v22 record, the converter mirror's G-E19 rules, the managed
`WorldImportDirectionalLight` read-back, an unsupported sun writes nothing), `T6ContentTests world-lights` (per map: the record
equals InterpretSun of the raw initWorldSun bytes; prints the angles, sunCd, exposure, direction and radiance),
`T6ContentTests world-sun` (the same derived values plus whether a record is published).

## Open items

Sky: the scene fog constants are published as zero (no fog, as for every T6 surface), exposure is the map's static
sun exposure (no exposure volumes or adaptation), Ferrite's tonemap still applies its own exposure and display
transform; fastfile-resident cube images (none in MP; layout unevidenced).

srfTriangles_t.firstVertex meaning; binormal convention; low 4 bits of levelCountAndSize; image name hash
algorithm; shader-side alpha test; full GSC spawn classname list.
