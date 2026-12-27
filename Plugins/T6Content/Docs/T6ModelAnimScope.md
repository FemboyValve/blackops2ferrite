# T6 models and animation — scope, formats, extraction and the layers above it

Research and first implementation of 2026-10-02 (lane G6a: player / weapon models and animation, content side first).
`BO2:` = the recovered reference tree `E:\GitHub\BlackOps2` (source reading only: nothing in it was run or built);
`GT` = `BO2:Engine/Include/ghidra_types.h`; `ES` = `BO2:Engine/src`. Every number below was measured on this machine
(retail install `zone\all`, the plugin's loader, the reference tree) unless it is marked *hypothesis*. Companion docs:
`T6GameplayScope.md` (G6 presentation lane, S5 skeletal-mesh SDK feature), `T6ExtractionSpec.md` (world / static-model
extraction), `FerriteProviderContract.md` (provider wire rules), `E:\the legacy game\docs\model_lod_plan.md` (native MDL0 LOD
hierarchy), `E:\the legacy game\docs\animation_graph_asset_contract.md` (AGR0).

## 1. Layers and who owns what

```
 retail zone memory (XModel, XSurface, XAnimParts, WeaponVariantDef, rawfiles)
   |  T6.Content.T6SkeletalExtractor / T6AnimExtractor           PLUGIN  (T6-specific, headless-testable)
   v
 T6SkeletalModel / T6AnimClip   (format-neutral managed model; T6 axes and units, which Ferrite consumes unchanged)
   |  T6ContentPlugin.SkeletalDocuments  (KJ01 / AJ01 writers)    PLUGIN
   v
 provider contract (identities models/t6content/skeletal/...)     PLUGIN <-> ENGINE  (FerriteProviderContract.md)
   |  engine bridge: KJ01 -> MDL0, AJ01 -> ANM0                   ENGINE  (generic neutral documents, no T6 names)
   v
 native Model (MDL0 v4: skinned LOD hierarchy) + ANM0 v4 (skeleton, clips, hit boxes, sockets, notifies)   ENGINE
   |  skeletal-mesh SDK for C#  (UE: USkeletalMeshComponent / UAnimInstance, section 7)                     ENGINE (to be built)
   v
 T6 animation layer (xanim tree, playeranim.script state machine, weapon anim slots, DObj composition)       GAME (BlackOps2CSharp)
```

Rules that keep the layers independent (the user's, 2026-10-02): the engine and its SDK contain no T6 name, constant or
format — bone names, animation names, sockets and rig conventions are data or game code; the plugin owns every retail
format; the game owns every retail behaviour (which animation plays when). Anything that is not transcribed 1:1 is a loud
trap or a ledger entry (section 6), never a silent approximation.

## 2. T6 formats (facts)

### 2.1 XModel (`GT:60367`, 0xF8 bytes; `PL/Loader/Layout.g.cs` `L.XModel`)
- `numBones`, `numRootBones` (u8), `boneNames` (u16 script-string handles; `LoadedZone.ScriptString`), `parentList`
  (`numBones - numRootBones` bytes: bone `b >= numRoot` has parent `b - parentList[b - numRoot]`, always earlier),
  `quats` (4 x int16 per non-root bone, `short * 0x38000100` = about 1/32767, xyzw, parent-relative), `trans` (3 floats per
  non-root bone, parent-relative; **the zone loader streams 16 bytes per bone but every runtime consumer, and the data, use a
  12-byte stride**: verified, 950 of 955 models compose from quats/trans to `baseMat` at stride 12 and 762 at 16),
  `partClassification` (u8 per bone: the hit location), `baseMat` (`DObjAnimMat` per bone: model-space bind pose),
  `boneInfo` (`XBoneInfo` per bone), `surfs` / `materialHandles` (parallel, all LODs), `lodInfo[4]`, `numLods`, radius, mins,
  maxs, `collmaps` / `physPreset` / `physConstraints` (ragdoll), `lightingOrigin*`.
- `DObjAnimMat` (32 bytes): quat xyzw floats, trans (3), `transWeight` (= `2/|q|^2`, the quaternion-to-matrix scale). A point
  maps `p' = x*axis0 + y*axis1 + z*axis2 + origin` with the usual right-handed quaternion matrix; the same convention as
  Ferrite's `AnimationMatrix3x4`, so rotations pass through unchanged (verified: posed meshes keep human proportions,
  section 5).
- Bind pose: `baseMat` is authoritative and is what the skin vertices are in. For every model except the first-person arms
  the parent-relative `quats`/`trans` compose to it; the arms' `trans` array is all zero (their bind pose exists only in
  `baseMat`, and every animation drives every bone), so the published bind pose is always derived from `baseMat`.
- Root bones (`numRootBones`, always 1 in MP) have no parent; an animation or the DObj owner places them
  (`DObjCalcAnim` writes identity when no animation drives a root).

### 2.2 XSurface and skinning (`GT:61428`, 0x50 bytes)
- Flags: bit 0 `QUANTIZED` (no `verts0`, skipped), bit 7 weighted (`R_SkinXModelCmd`: `(flags & 0x80) == 0` -> rigid).
  `verts0` is `vertCount` x `GfxPackedVertex` (32 bytes: xyz, binormalSign, color, half2 uv, 10:10:10 normal and tangent);
  `triIndices` are `triCount * 3` u16 local to the surface. A material whose `cameraRegion` is 10 (none) is not drawn.
- **Weighted** (`R_SkinXSurfaceWeight`, `ES/CIL_library/source_part110.cpp:420`): vertices are ordered by influence count,
  `vertInfo.vertCount[e]` vertices have `e + 1` bones; `vertsBlend` (u16) holds `2e + 1` values per such vertex:
  `[bone0, bone1, weight1, bone2, weight2, ...]`. Bone values are **byte offsets into a 64-byte `DObjSkelMat` array**
  (`bone = offset >> 6`); weight = `u16 / 65536` (`sse_weightScale`); `weight0 = 1 - sum(weight_i)`.
- **Rigid** (`R_SkinXSurfaceRigid`): `vertList[i]` covers the next `vertCount` vertices, all on bone `boneOffset >> 6`.
- Skinning: `skin_b = Pose_b * inverse(baseMat_b)`; `v' = sum(w_b * skin_b * v)`; normals use the 3x3 part. `tensionData`
  (per-vertex corrective deformation behind `r_tension_enable`) is not published (ledger L-4).
- Measured over all 955 decoded XModels (resident zones + mp_raid + its faction zones): 2,160,688 vertices over all LODs,
  influence counts 1/2/3/4 = 1,987,180 / 99,637 / 53,812 / 20,059; max 102 bones.

### 2.3 LODs
`lodInfo[i]` (28 bytes: `dist`, `numsurfs`, `surfIndex`, `partBits[5]`); LOD `i` draws `surfs[surfIndex ..+numsurfs]`; the LOD
chosen is the first with `adjustedDist < dist` (`XModelGetLodForDist`, `ES/AnimModel/xmodel_utils.cpp:10`), so `dist` is the
largest distance at which the LOD draws and LOD `i+1` begins there; none matching = culled. The adjusted distance is
`viewDist * scale * ramp[lodRampType].scale + ramp.bias` (`R_GetAdjustedLodDistExtracam`). Player bodies have 4 LODs
(14,972 / 5,549 / 2,269 / 1,099 vertices; dist 300 / 600 / 900 / 10,975), weapon world models 3 (often the same geometry
three times), view models and arms 1.

### 2.4 Hit boxes and ragdoll
`XBoneInfo` (44 bytes per bone): local-space `bounds[2]`, `offset` (sphere centre), `radiusSquared`, `collmap`.
`partClassification[bone]` is the `HITLOC_*` of the bone (`GT:19722`: NONE, HELMET, HEAD, NECK, TORSO_UPR/MID/LWR,
R/L_ARM_UPR/LWR, R/L_HAND, R/L_LEG_UPR/LWR, R/L_FOOT, GUN, SHIELD). `DObjTraceline` (`ES/AnimModel/dobj.cpp:845`) tests the
sphere, then the slab against the bone-space bounds, keeping the highest-priority classification; the server entry points are
`G_LocationalTrace` (006a06a0). The body's published boxes (non-zero volume): 20 of 102 bones (retail leaves the others with a zero box). `collmaps` + `physConstraints`
drive the ragdoll (`Ragdoll_CreateRagdollForDObj` 0074ed40): not published (L-6).

### 2.5 DObj: models, tags, attachments
A `DObj` (0x80 bytes) is up to 32 models and 160 bones, `DObjModel_s` (36 bytes: model, `boneName` tag, parent model,
ignoreCollision, trans, rot). A model with `boneName != 0` roots on that tag of an earlier model; `boneName == 0` for a
non-first model is **melded** (bones with matching names are copied each frame, `CalcSkelDuplicateBones`). Tags are bones
(`tag_origin`, `tag_weapon`, `j_gun`, `tag_flash`, ...); queries are `DObjGetBoneIndex` / `CG_DObjGetWorldTagMatrix` (00438370).
- **Third-person player**: one XModel per body type (`c_usa_mp_fbi_assault_fb`, `_lmg_`, `_shotgun_`, `_smg_`, `_sniper_`;
  `c_mul_mp_pmc_*` for the other faction; the head is part of the body model: no MpBody / MpHead / Character assets exist in
  the MP zones, `--types`). Server `G_DObjUpdate` (00600f60): the entity model plus up to 0x13 `attachModelNames` /
  `attachTagNames`; client `CG_PreProcess_GetDObj` (0043aaa0).
- **First person** (`ChangeViewmodelDobj` 004b8dd0): up to 10 models: `[0]` the arms (`c_*_viewhands`, 72 bones, 1 LOD),
  `[1]` the gun (`t6_wpn_*_view`, e.g. 9 bones) at `tag_weapon` (`tag_knife_attach` for melee), weapon attachments from `j_gun`,
  a second gun at `tag_weapon1` (dual wield), goggles at `tag_gasmask`. One XAnimParts drives both skeletons (it lists the arm
  and the gun bones; 252,162 arm-bone entries met while decoding gun clips).
- **World weapon**: `t6_wpn_*_world` (5 bones, 3 LODs) on `tag_weapon` of the carrier; `BG_AddWorldModelWeaponAttachments`.
- **Weapon data** (`WeaponVariantDef`, `XAssetType.Weapon`, 175 in mp_raid's set): `weapDef->gunXModel[]` / `handXModel`,
  `szXAnims[88]` (the `weapAnimFiles_t` slots), `hideTags`, `attachViewModel[]` / `attachViewModelTag[]` /
  `attachViewModelOffsets|Rotations` (and the world-model equivalents), `notetrackSoundMapKeys|Values` (notetrack -> sound).

### 2.6 XAnimParts (`GT:59855`, 104 bytes) and its evaluation
Decoded from `RecoveredXAnim137CalcParts` (`ES/CIL_library/source_part137.cpp`, the reconstruction of 0x71d300 / 0x71f6b0 /
0x7202e0). `numframes` is the index of the last frame (`numframes + 1` samples, duration `numframes / framerate`); `names[]`
(`boneCount[9]` entries, script strings) are the animated bones, resolved to model bones by name (`XAnimGetAnimMap`);
`boneCount[0..8]` count the categories in the fixed order the streams are consumed:

| cat | content | streams |
|---|---|---|
| 0 | identity rotation, no data | none |
| 1 / 2 | keyed rotation, 2 shorts (yaw: z, w) / 4 shorts (xyzw), `* 0x38000100` | `dataShort` size; key table; `randomDataShort` samples |
| 3 / 4 | constant rotation (2 / 4 shorts) | `dataShort` |
| 5 / 6 | keyed translation, byte / ushort samples x3 | bone index byte; `dataShort` size; key table; samples; `dataInt` as float: mins.xyz, size.xyz |
| 7 | constant translation | bone index byte; `dataInt` xyz |
| 8 | zero translation (marks the bone driven) | bone index byte |

Key tables are bytes when `numframes < 256`, else ushorts; a table of 64 or more keys carries a coarse table in `dataShort`
and the full table in `XAnimParts.indices`. Interpolation between keys is linear. Translation = `sample * size + mins`.
The local result (`CalcSkelNonRootBones`, `ES/CIL_library/source_part15.cpp:2270`): rotation is the animation's absolute local
rotation (normalised; identity when none or degenerate); translation is the model's `trans` array value **plus** the
animation's (a root has none). A bone the animation does not list keeps the model's value (a root: identity); an animation
drives only the bones it lists, which is the bone mask the rest of the tree blends around.
- Notetracks: `XAnimNotifyInfo` (name handle, `time` = fraction of the clip, sorted); synthetic `end` at 1.0; `jumpcut` snaps
  the frame; `rmbnt#*` / `sndnt#*` prefixes route to rumble / sound (`weapon.notetrackSoundMap`).
- Root motion: `bDelta` (2D) / `bDelta3D` with `XAnimDeltaPart` (translation frames, quat2 / quat frames); `bLeftHandGripIK`
  sets `DObj.flags |= 0x10`. Not published (L-5).
- Additive and partial: there is no flag in `XAnimParts`; additive is a property of the anim-tree node (`XANIM_ADDITIVE = 16`,
  `.atr` `ANIMPROP_ADDITIVE`) and `XAnimApplyAdditives` scales toward identity and multiplies in; a partial animation is just one
  that lists few bones (the ADS up/down viewmodel animations drive 1 bone, `tag_ads`).

### 2.7 Which animation plays (game layer data)
- **First person**: `ps->weapAnim` -> `weapAnimFiles_t` slot (`WeaponRunXModelAnims`, `ES/CIL_library/source_part136.cpp:386`:
  attack 4, lastshot 6, rechamber 8, raise 0x17, first raise 0x18, drop 0x19, sprint 0x20-0x25, ADS 0x55/0x56, idle 1 / empty
  idle 2, ...) -> `WeaponVariantDef.szXAnims[slot]` -> XAnimParts; `StartWeaponAnim` (`source_part125.cpp:453`);
  `CG_CreateWeaponViewModelXAnim` (`source_part17.cpp:2507`) builds the viewmodel tree (root blend + the slots; an empty slot
  falls back to slot 1; `_LEFT` slots from the dual-wield set).
- **Third person**: the anim tree (`animtrees/multiplayer.atr`, `Scr_LoadAnimTreeInternal` `source_part117.cpp:2031`) names the
  XAnimParts a script can use (`#using_animtree`, `%name`); the state machine is the rawfile `mp/playeranim.script` (117,743
  bytes of text: `DEFINES`, `ANIMATIONS` { `state` / movement type / `DEFAULT` or condition lists / `both|legs|torso` anim },
  `EVENTS`), conditions `ANIM_COND_*` (25 kinds: stance, weapon class, move status, direction, ...) evaluated in
  `bg_animconditions.cpp`; `BG_AnimScriptAnimation` (`bg_animation.cpp:411`) picks the first matching item,
  `BG_PlayAnim` (1579) writes `ps->legsAnim` / `torsoAnim`; `BG_RunLerpFrameRate` / `BG_SetNewAnimation` set the tree goal
  weights. `mp/playeranimtypes.txt` (270 bytes) lists the `playerAnimType`s (the weapon's "Player Anim Type").
- In mp_raid's resident set: 4,319 XAnimParts (3,204 `viewmodel_*`, 694 `pb_*` third-person body, 284 `pt_*`, 47
  `german_*` dog, 21 `p_*`, 20 `mp_*` mantle ...), rawfiles `mp/playeranim.script`, `mp/playeranim_v1.script`,
  `mp/playeranimtypes.txt`, `animtrees/multiplayer.atr` (9,203 bytes; **binary, not text: its container is not decoded yet**,
  L-7). The `.asd` AI state defs are not present in MP.

## 3. What the engine already supports (facts, `E:\the legacy game`, 2026-10-02)
- **MDL0 v4** (`FerriteAssetContent/ferrite_model_asset.hpp`): skinned meshes (3 influences per vertex: bone index u8 + weight),
  an authoritative LOD hierarchy (`body_groups` = LOD0 + `lower_lods`, each level with a normalised screen diameter, authored /
  generated origin, `lod_hysteresis`), body groups, flexes, collision, ragdoll; validators reject unsorted LODs, out-of-range
  bones, bounds that do not enclose vertices. Commit e435bd5f; plan `docs/model_lod_plan.md` (phases 2-3 landed: codecs, glTF
  authored LODs, offline generation; runtime selection phases 4-5 are not).
- **ANM0 v4** (`ferrite_animation_asset.hpp`): bones (parent < index, rest pose + inverse bind), clips of dense per-frame
  tracks (`additive` flag per track), plus the studio-metadata block: hit box sets, attachments (sockets), sequences with
  events, pose parameters, IK. **AGR0**: state-machine animation graph bound to one Model (`animation_graph_asset_contract.md`).
- **Runtime**: `AnimationScene` (`private/FerriteRuntime/animation/animation_scene.hpp`): entities with a model, sequence,
  `externally_animated`, `set_entity_bone_overrides` (bone-to-model matrices), `entity_world_bone_matrices`,
  `attachment_world_transform`, bone-merge to a parent, parent entities, graph assignment; GPU skinning in the RHI world pass.
  Its entry points come from the entity lump / Level assets (the Source heritage) and the native game modes.
- **Managed SDK** (`managed/Ferrite.Managed.Abstractions`): `World.CreateMesh` (static, untextured-vertex meshes),
  `AddPrimitive`, materials, collision traces (`HitResult.BoneName` is reserved and empty). **There is no skeletal mesh, no
  animation instance, no bone / socket access and no actor attachment in C#** (`T6GameplayScope.md` §2 "animation: none in
  C#"; S5).
- **Provider path**: WJ01 / MJ01 / TJ01 / SJ01 neutral documents -> WNP1 / MAT0 / TEX0 / MDL0; the runtime asks ANM0 of every
  decoded Model (NotFound only tolerated for static meshes). A Model is requested by identity at world load (declared by a WJ01
  instance); nothing declares skeletal Models to the closure yet (see the SDK request, section 7).

## 4. Extraction design (implemented in this pass)

### 4.1 Plugin code (all T6-specific, headless-testable through `T6ContentTests models` / `provider`)
| file | role |
|---|---|
| `Content/T6SkeletalModel.cs` | `T6SkeletalExtractor`: XModel -> bones, bind pose, per-LOD skinned vertices/sections, hit data; types `T6Bone`, `T6SkinVertex`, `T6SkeletalLod`, `T6SkeletalModel` |
| `Content/T6AnimExtractor.cs` | `T6AnimExtractor`: XAnimParts -> dense per-frame bone-local tracks for one model's skeleton, notifies; `T6AnimClip` |
| `T6ContentPlugin.Skeletal.cs` | identities, animation sets, material publication, LOD screen sizes, Capture routing |
| `T6ContentPlugin.SkeletalDocuments.cs` | KJ01 / AJ01 writers |
| `T6ContentTests/ModelCommand.cs` | `models`: decode + invariants + posed-skin sanity + weapon sweep + rawfile dump |
| `T6ContentTests/ProviderSkeletal.cs` | `provider` skeletal section: wire shapes, C# mirror of the converter rules, document export |

### 4.2 Identities (`FerriteProviderContract.md` rules; the last segment has no `.`)
`models/t6content/skeletal/<xmodel>[/<set>]`, the XModel name encoded as every T6 name (`EncodeName`). The MDL0 of every set of
one model is the same mesh; the **set** selects the ANM0's clips (ANM0 is bound to one Model identity, so banks are per set):

| set | clips |
|---|---|
| none | the skeleton, hit boxes and a 1-frame `reference` clip |
| `w~<variant>` | the animations named by the `WeaponVariantDef.szXAnims` slots (arms and gun of that weapon; an94: 26 arm clips / 24 gun clips) |
| `p~<prefix>` | every animation with that name prefix (`p~pb_` is the body family: 694 clips, about 74 MB dense: use narrower prefixes) |
| `a~<anim>` | one animation |

Only animations that drive at least one bone of the model are published. Sizes are ANM0 dense samples (28 bytes per bone per
frame); retail stores keyed data, so the dense form is larger (an94 arms: 1.2 MB native for 26 clips).

### 4.3 Documents (Ferrite neutral documents, the SJ01 pattern: JSON, versioned, validated by the engine converter)
- **KJ01** (`skeletal mesh`, UE `USkeletalMesh`): `boneCount`, `materialSlots`, `lods[]` {`screenSize`, `vertices` [x,y,z,nx,ny,nz,u,v],
  `skin` per vertex [bone, weight, ...] (1-8 pairs), `indices`, `sections` {firstIndex, indexCount, materialSlot}}. Converted to MDL0 v4
  with one body group per LOD, sections as meshes, authored LODs.
- **AJ01** (`skeleton + animation set`, UE `USkeleton` + `UAnimSequence`): `bones` (parent-relative bind pose; inverse bind
  derived by the engine from the chain), `clips[]` {`name`, `framesPerSecond`, `frameCount`, `looping`, `tracks` {bone, base64
  float32 x7 per frame}, `notifies` {name, time fraction}}, `hitboxes`, `sockets`. Converted to ANM0 v4 with studio metadata
  (sequences carry the notifies as events; hit boxes as one set; sockets as attachments).
- Materials of a Model become servable `MAT0`/`TEX0` identities when its MDL0 is captured (a discovered dependency).

### 4.4 Conversion rules (each a ledger entry in section 6 where lossy)
- Positions, normals, rotations and translations pass through unchanged (T6 and Ferrite are +X forward, +Y left, +Z up; units are
  inches in both). Tangents are not published: the engine derives them from the UV gradient as for SJ01 (L-2).
- Skin: the three strongest of at most four influences, in weight order, renormalised (MDL0 stores three; L-1).
- Bind pose from `baseMat`; clips store the full retail local value (model array + animation) for the **listed** bones only.
- LOD screen size: Ferrite's thresholds are normalised screen diameters, T6's are distances. LOD 0 is 1.0 and LOD `i+1` begins at
  the screen size of `lodInfo[i].dist`: `radius / (dist * 0.75 * tan(65 deg / 2))` (T6's default `cg_fov` 65, 4:3 vertical
  tangent, `T6View.CalcFov`), strictly descending (L-3).

## 5. Evidence (this pass)
- `T6ContentTests models <install> mp_raid --all`: **955 XModels decode** (4,937 bones, 2,160,688 vertices); weights sum to one, bones
  and indices in range for every vertex; the bind pose composed from `quats`/`trans` reproduces `baseMat` for 950 models at the
  12-byte stride, the other 5 are the first-person arms (all-zero `trans`).
- `--name c_usa_mp_fbi_assault_fb --anim pb_`: **694 / 694** third-person body animations decode (38,917 frames, the 432- and
  286-frame idles exercise the 16-bit key tables); the middle frame of each skinned with the finest LOD stays within the model: a
  crouching idle is 46.9 units tall (the model is 71.8 standing), a prone idle 105 long, runs 71-83 across: a wrong quaternion
  convention or bone map would scatter or collapse it.
- `--weapon-sweep`: 175 weapon variants, 3,744 gun-skeleton clips decode (99,499 frames), 0 failures; every slot animation that
  drives no gun bone drives the arms.
- `provider <install> mp_raid`: skeletal Resolve / Capture shapes, KJ01 / AJ01 pass the C# mirror of the converter rules, Model
  materials resolve and capture as MJ01 after the Model, ANM0 is Produced (not NotFound), unknown / malformed identities are
  NotFound / MissingRepresentation (159 passed; the two failures are the pre-existing "unsupported WJ01 version" of the world
  mirror, not skeletal).
- **Native round trip** (production converter and codecs, scratch harness over the exported documents):
  `c_usa_mp_fbi_assault_fb` KJ01 2,848 KiB -> MDL0 1,754 KiB, 4 LODs [1.0 / 0.531 / 0.266 / 0.177], 14,972 / 5,549 / 2,269 / 1,099
  vertices, 3,189 three-bone vertices in LOD0, bounds 0..71.8 tall; AJ01 skeleton + 5 `pb_b_knife_crouch_*` clips (5 notifies,
  102 bones carry 100 classified boxes, 20 of non-zero volume) -> ANM0 1,295 KiB; **the rest pose skinning matrices (model * inverse bind, derived by the
  engine from the local chain) equal the identity to 7e-5** (so the engine's inverse bind reproduces retail `baseMat` space), and
  every clip's first / middle / last frame skins to a sane extent. The same for `c_usa_mp_fbi_longsleeve_viewhands` + the 26
  an94 clips, `t6_wpn_ar_an94_view` + 24 clips, `t6_wpn_ar_an94_world` (3 LODs).
- Not yet shown: a rendered frame of a posed skeletal model (needs the SDK, section 7).

## 6. Ledger (what is not 1:1 yet)
| id | item | status |
|---|---|---|
| L-1 | 4th skin influence (20,059 vertices have four) | MDL0 stores three; the weakest is dropped and the rest renormalised. Engine request: 4-influence vertices |
| L-2 | tangent / binormal | not published (engine derives from UVs); `GfxPackedVertex.tangent` + `binormalSign` decoded convention unverified (`T6ExtractionSpec.md` §1) |
| L-3 | LOD selection | distance -> screen size at the default FOV; retail scales by `lodRampType` ramps and the view's LOD scale; the last LOD's cull distance is dropped |
| L-4 | `tensionData` | corrective deformation (`R_Tension`) not published |
| L-5 | root motion (`bDelta`, `bDelta3D`) | not published; needed for the animations the retail tree plays with `delta` (the `pb_*` locomotion set has them) |
| L-6 | ragdoll / `collmaps` / `physConstraints`, XBoneInfo sphere + `XModelCollSurf_s` | not published; hit boxes use the slab bounds only |
| L-7 | `animtrees/multiplayer.atr` | binary container not decoded; the tree (which XAnimParts a script can name, additive nodes) is the gap for the third-person layer |
| L-8 | additive / partial blends | clips carry the bone mask (tracks = listed bones); the additive property is a tree attribute, not in the clip |
| L-9 | weapon attachments' own animations / models | `WeaponAttachmentUnique` anim overrides and `attachViewModel[]` models not folded into `w~` sets yet |
| L-10 | dense sampling | clips store every frame; a 694-clip body set is about 74 MB. Candidates: per-set splitting (done), constant-track elision, engine keyed tracks |
| L-11 | ANM0 decode -> encode is not byte-identical for clips with tracks | engine observation: the first differing byte lies in the track samples (the writer renormalises quaternions, so a second pass moves the last bit); skeleton-only sets re-encode identically. Not a content defect |

## 7. Generic SDK requirements for the engine (to be built by the engine agent)
Goal: a game written in C# can put a skinned, animated model in the world, drive it, query it and attach to it, with no
game-specific knowledge in the engine. UE analogs in brackets. Everything below is data-driven: bone, clip, socket and notify
names are strings the game owns.

1. **Model by identity.** `SkeletalMesh World.LoadSkeletalMesh(string identity)` [`LoadObject<USkeletalMesh>` / soft object path]
   resolving the native Model + its ANM0 through the content resolver (provider-backed at run time, not only at world load);
   its materials and textures resolve as dependencies. A WJ01 extension (or a project-level list) to declare Models the closure
   must preload (`FerriteProviderContract.md` has none: a skeletal Model is never a prop instance).
   Properties: `Bones` (name, parent, bind pose), `Sockets`, `LodCount`, bounds, physics asset / hit boxes (`HitBoxes`).
2. **Component.** `SkeletalMeshComponent` on an Actor [`USkeletalMeshComponent`]: `SetSkeletalMesh`, visibility, owner-only /
   first-person flag (rendered only for the owning view, depth-range / FOV rules are generic render flags, not T6 names),
   `SetMaterial(slot, material)`, LOD forcing (`SetForcedLOD`) and the existing LOD-selection stats, per-instance bounds.
   Components attach to components / bones / sockets: `AttachToComponent(parent, socketOrBoneName, rules, relativeTransform)`
   [`USceneComponent::AttachToComponent`]; **bone merge** (`SetLeaderPoseComponent`, UE leader-pose) for a head / armour sharing a skeleton.
3. **Animation instance.** `AnimationInstance` [`UAnimInstance`] on the component, with (a) `PlaySequence(clipName, slot/track, rate,
   startTime, loop, blendInTime)` / `Stop(blendOut)` returning a handle, `SetTime`, `SetRate` [`UAnimInstance::Montage_Play`,
   `UAnimSingleNodeInstance::PlayAnim`]; (b) weighted blending of several simultaneous sequences with per-sequence weight
   and **bone mask** (the clip's track set, plus optional explicit mask) and additive mode [`FAnimNode_LayeredBoneBlend`,
   `FAnimNode_ApplyAdditive`]; blend weights settable per frame from C#; (c) pose evaluation on demand (`EvaluatePose`) and each
   tick; (d) **notifies**: clip events delivered as C# callbacks with name, clip, time [`UAnimNotify` / `AnimNotifyEvent`],
   including loop wrap and clip end; (e) clip queries (`GetSequences`, length, frame rate, looping) [`UAnimSequence`].
   The native `AnimationScene` + ANM0 sequences / events / AGR0 are the implementation substrate; the SDK exposes them, it does
   not replace them.
4. **Bone and socket transforms, read and write.** `GetBoneTransform(name, space)`, `GetSocketTransform(name, space)`
   [`GetSocketTransform`, `GetBoneTransform`], `GetBoneNames`, `FindBoneIndex`, spaces: component / world; and **write**:
   `SetBoneTransformOverride(name, transform, space, weight)` [`FAnimNode_ModifyBone`, `USkeletalMeshComponent::SetBoneTransformByName`]
   so the game can drive bones itself (procedural aim, first-person weapon sway, IK targets); `ClearBoneOverrides`. Transforms
   available after tick without a render (a dedicated server needs them for hit tests): `ForceUpdatePose` /
   `bEnableUpdateRateOptimizations = false` equivalent.
5. **Hit boxes / queries.** A trace against a skeletal component returns `HitResult.BoneName` (today reserved and empty) and a
   per-hit-box `group` (an integer the content provides, interpreted only by the game) with the box in bone space transformed
   by the current pose [`FHitResult::BoneName`, `UPhysicsAsset` bodies]; `World.LineTrace` / `Sweep` honour a per-component
   collision enable.
6. **Replication hooks** (later, S8): animation state as replicated properties (sequence handle, time, rate) so remote clients
   evaluate the same pose; not part of the first slice.
7. **Docs and tests** (engine side): `docs/csharp_scripting.md` gains "Skeletal meshes and animation"; `ManagedFixture` script
   exercising every call on a synthetic native Model + ANM0.

Acceptance tests (generic fixtures, no T6): (a) a 3-bone chain Model + 2 clips: `PlaySequence` at t = 0 / mid / end gives the
analytically expected bone world transforms through `GetBoneTransform` and the same skinned vertex positions in a CPU skin
reference; (b) blending 2 clips at weights 0.25 / 0.75 matches the nlerp / lerp of the two poses; a masked clip leaves unlisted
bones at the other clip; additive adds on the base; (c) a notify at 0.5 fires exactly once per pass, once per loop, at clip end,
and not while paused; (d) `AttachToComponent` to a bone keeps the child at the bone through the animation; a bone override
replaces the evaluated bone and its descendants follow; (e) `LoadSkeletalMesh` of an identity served by a provider: MDL0 + ANM0 +
materials arrive without a world preload; missing identity -> null / exception documented; (f) `HitResult.BoneName` of a ray at a
hit box in a posed pose; (g) LOD: forced LOD n renders the LOD n triangle count (draw stats) and bone count unchanged; (h) a
dedicated-mode run reads bone transforms with no renderer.

## 8. The T6 animation layer (game side; design for phase 4, not built in this pass)
Clear seams so Zombies, other maps and DLC plug in without rewrites:
- `T6AnimLibrary` (plugin, headless): owns the decoded `playeranim.script` (parser for DEFINES / ANIMATIONS / EVENTS and the 25
  condition kinds: pure data, tested against the rawfile of the install) and `playeranimtypes.txt`; the `.atr` tree once its
  container is decoded (L-7). Output: `ResolveAnimation(state: AnimConditionSet) -> (legsAnim, torsoAnim)` as a pure function
  (1:1 `BG_AnimScriptAnimation` / `BG_FirstValidItem`), unit-tested with oracle vectors taken from the reference code.
- `T6WeaponAnims` (game, owned with the weapon lane): `weapAnim -> weapAnimFiles_t slot -> szXAnims[slot]` (the table of
  `WeaponRunXModelAnims`) as one data table, `PlayADSAnim`, idle / empty-idle; notetrack -> sound map from the weapon.
- `T6DObj` (game): the model composition (`DObjModel_s` list: model, tag, parent, offsets, melded flag) over the SDK component
  attach rules; the viewmodel (arms + gun + attachments + goggles), the world weapon, the player body with attachments.
- `T6AnimTree` (game): the XAnim tree semantics the SDK's blend API must reproduce: weights per node, additive nodes, the
  per-bone weight normalisation (`XAnimNormalizeRotScaleTransArray`), time update with loop (`loopEntryTime`) and notify
  processing (`XAnimProcessServerNotify`).
- Hit locations: `partClassification` published as hit-box `group`; the game maps it to `HITLOC_*` damage multipliers
  (`G_GetWeaponHitLocationMultiplier` 0058ee80), with server-side pose via the SDK's dedicated-mode bone transforms.
- Loud traps for everything untranscribed (delta / root motion, tension, ragdoll, IK, left-hand grip IK).

### 8.1 Landed so far (plugin, headless; `T6ContentTests anim-script`)
| piece | file | status |
|---|---|---|
| `T6PlayerAnimScript` | `Content/T6PlayerAnimScript.cs` | Structural parser of `mp/playeranim.script` (retail nesting rules of `BG_AnimParseAnimScript`): 3 defines, 1 state (COMBAT) with 24 movement types and 414 items, 25 events with 634 items, 1,042 commands. Cross-checked against independent line counts of the text (598 `both`, 92 `legs`, 352 `torso`) and against the loaded XAnimParts (858 of 876 named animations load; the 18 left are zombie / zipline / dog / turret animations of other modes). Malformed input is rejected loudly |
| `T6WeaponAnimFile` | `Content/T6WeaponAnimFile.cs` | `weapAnimFiles_t`, 88 slots, generated 1:1 from the enum; replaces the literal 88 in the extractor and tests |
| `IT6AnimDriver` + `T6WeaponAnimSlots` + `T6RecordingAnimDriver` | `Content/T6AnimDriver.cs` | The port to the SDK shape of section 7 (play with weight / rate / mask / additive, bone and socket transforms, overrides, attach / meld, notifies) and the slot-to-clip rule that is evidenced without playerState (empty slot -> idle). The SDK adapter is the only code that will touch engine types |

Ledger of this layer:
| id | item | status |
|---|---|---|
| A-1 | condition semantics | **done**: `T6AnimTables.g.cs` (generated by `Tools/generate_anim_tables.py` from the t6mp image: the 25-row condition table with kinds and value tables, move types, parse modes, states, body parts, event types), `T6AnimScriptBuilder` (BG_ParseConditionBits / BG_ParseConditions / BG_ParseCommands transcribed incl. the animation usage flags), `T6AnimClientConditions` (the 25 pmove-side evaluators in retail order, BG_FirstValidItem), `T6AnimScriptSelect` (BG_AnimScriptAnimation selection, BG_AnimScriptEventGetCommand with the retail LCG). All 1,048 items of the real script resolve; selection gives pb_stand_alert / pb_crouch_alert / pb_prone_aim for idle stand / crouch / prone and pt_stand_shoot for fireweapon. Evidence is the real data plus synthetic vectors; unicorn oracles of the evaluators are not run yet |
| A-2 | `#FOR_ALL_VEHICLES` / `#ADD_VEHICLE` | **done** at the token-line level (`T6PlayerAnimScript.ExpandVehicles`: per registered vehicle, `%vehicle_name` replaced, `+` joins names); the live script only uses #ADD_VEHICLE (the loops are commented out), the expansion is tested with a synthetic script |
| A-3 | `WeaponRunXModelAnims` slot choice | needs playerState (weapAnim, weaponstate, pm_flags, perks, `irand`, intro shots, dual wield); belongs with the weapon lane and is not transcribed |
| A-4 | `.atr` tree and the XAnim tree blend | **decoded and parsed**: `T6AnimTree` (rawfile = `u32 length` + raw deflate; grammar `node [: loopsync|nonloopsync|complete|additive|client|separate] { ... }` with leaves = XAnimParts names; flag bits from `propertyNames` 00bc1cd4). multiplayer.atr: 3 roots (head / main / turning), 1,317 animations, and all 876 animation names of playeranim.script are tree animations or blend groups (4 groups: the aim grids and `pbrdriver`). Still open: the XAnim blend semantics (`XAnimSetGoalWeight` / `XAnimCalc` weighting, group lengths) that the driver needs |
| A-5 | `BG_Eval*` (entityState variants: remote players from `legsAnim` flags) | not transcribed; needs BG_PlayAnim's `legsAnim` bookkeeping and the entity animation flags |
| A-6 | `animation_s.moveSpeed` / `rotSpeed` source and the exact length rounding | the anim tree's per-animation data (A-4); lengths come from the XAnimParts (`numframes / framerate`), moveSpeed is 0 until then (it gates the climb flag) |
| A-7 | `BG_PlayAnim` / `BG_ExecuteCommand` / `BG_AnimScriptAnimation` / `BG_AnimScriptEvent` | **ported** (`T6BgPlayAnim` over `IT6AnimPlayerState`, pure, tested with synthetic vectors: toggle bit, timers, continue, force, the interrupt rules, weapon-time scaling clamped to 1.66, the retail quirk that the second body part overwrites the changed flag). Open: `BG_PlayerAnimation` (client-side tree weights), the game-side wiring of the two pmove seams (`IT6MoveEnvironment.AnimScriptAnimation / AnimScriptEvent` in T6PmoveHost.cs, empty today) |

### 8.2 Game-side wiring (BlackOps2CSharp, `T6AnimScriptHost`, `T6PlayerStateAnim`)
- `T6PlayerState` gains the animation members (`LegsAnim`, `TorsoAnim`, durations, `MoveType`, `DmgDirection`, `DmgType`,
  `ScriptedAnim`, `ScriptedAnimTime`) as a partial and implements `IT6AnimPlayerState`; `T6PlayerStateAnimBridge` loads / stores
  them from the server game memory like the movement and weapon bridges. **Who calls Load / Store is the server game lane's
  (G2 `ClientThink` around PmoveSingle): not wired.**
- `T6AnimScriptHost` is the host of BG_AnimScriptAnimation / BG_AnimScriptEvent: per-client condition state, the ps / usercmd ->
  `T6AnimPmoveInput` adapter, the weapon-def and perk lookups (`IT6WeaponDefs`, `T6MoveWeapons`), the player_* dvar defaults.
  The pmove seams that must call it are today empty and **lack the retail call-site arguments** (BG_AnimScriptAnimation `force`:
  1 for mantle / idle-after-sprint, 0 otherwise; BG_AnimScriptEvent `isContinue`, `force` and `&pml->holdrand`):
  `IT6MoveEnvironment.AnimScriptAnimation(pm, moveType)` and `AnimScriptEvent(pm, pml, eventType)` in `T6PmoveHost.cs`,
  `IT6PmoveHooks.AnimScriptEvent(pm, eventType)`. The call sites (BO2 source_part98 1875/1897, part99 1308-1398, part100 1117-1821,
  part101, bg_mantle 626, bg_jump 90, bg_dtp 601) are listed in the reference; the seams need those arguments before the wiring
  is 1:1. Left to the pmove lane (user-owned movement) to extend.
- Not available to the evaluators yet (loud traps or documented neutral values): `averagePitch` (PM_CalcPlayerPitch slope
  history; the slope condition sees level ground), the vehicle anim-set lookup (`BG_LocalEvalVehicleName` throws in a vehicle),
  `g_playerAnimTypeIndex_revivee` (-1).

## HANDOFF (lane G6a, 2026-10-02)
**Done and committed** (plugin + game, all verified by the checks below): skeletal XModel / XAnimParts extraction published as KJ01 / AJ01
(`T6SkeletalExtractor`, `T6AnimExtractor`, `T6ContentPlugin.Skeletal*.cs`); `playeranim.script` parse + vehicle expansion
(`T6PlayerAnimScript`), t6mp condition tables (`T6AnimTables.g.cs`), script resolution / evaluators / selection / BG_PlayAnim
(`T6AnimScriptData`, `T6AnimConditions`, `T6BgPlayAnim`), `.atr` decode + tree parse (`T6AnimTree`), `IT6AnimDriver` port,
`T6AnimScriptHost` + `T6PlayerStateAnim` (game).
**Uncommitted, not mine to commit**: the engine KJ01/AJ01 converter edits in FerriteEngine (the engine agent owns them now).
**In progress**: nothing half-done in the tree.
**Exact next steps**: (1) the pmove lane extends `IT6MoveEnvironment.AnimScriptAnimation/Event` and `IT6PmoveHooks.AnimScriptEvent` with the retail
`force` / `isContinue` / `&pml->holdrand` arguments and routes them to `T6AnimScriptHost`; G2 calls `T6PlayerStateAnimBridge.Load/Store`
around PmoveSingle (section 8.2). (2) A-3: `WeaponRunXModelAnims` with the weapon lane. (3) Port XAnim tree weights (`XAnimSetGoalWeight`,
`XAnimCalc`) behind `IT6AnimDriver` once the engine SDK lands. (4) A-5 `BG_Eval*`, A-6 move speed from the tree.
**How to run the checks** (install = the Steam BO2 dir): build `T6ContentTests` (`dotnet build Intermediate/ProjectFiles/T6ContentTests_.csproj -c Release -p:Platform=x64`,
or a glob copy of the project when other lanes' files are mid-edit), then
`T6ContentTests models <install> mp_raid --all` (955 XModels), `... --name c_usa_mp_fbi_assault_fb --anim pb_` (694 animations),
`... --weapon-sweep` (3,744 clips), `provider <install> mp_raid` (176 passed), `anim-script <install> mp_raid` (script / conditions / tree / BG_PlayAnim).
Set `T6_EXPORT_SKELETAL=<dir>` on `provider` to export the KJ01 / AJ01 documents for the native converter.

**HANDOFF update (2026-10-02, after coordinator sync).** Lane H's `T6PmoveHost` now routes `IT6MoveEnvironment.AnimScriptAnimation/AnimScriptEvent/PlayAnim`
(with `force` / `isContinue` / `&pml.Holdrand`) to `IT6PlayerAnimScript` (`T6PmoveHost.AnimScripts`), which `T6AnimScriptHost` implements; G2's
`GClientThink` already lists `T6PlayerStateAnimBridge` among its Load/Store bridges. The seam work in steps (1) above is therefore DONE.
Remaining: (a) construction: nobody assigns `T6PmoveHost.AnimScripts` yet (the three `new T6PmoveHost` sites: `Server/GServerPmove.cs`,
`Client/T6PredictionClient.cs`, `T6LocalPlayerSim.cs`); it needs `T6AnimScriptBuilder.Build(T6PlayerAnimScript.Parse(rawfile "mp/playeranim.script"), inputs)`
with `IT6AnimScriptInputs` fed by `playeranimtypes.txt` and the `.atr` tree durations (A-4, A-6). (b) A-3 is the weapon lane's (`T6WeaponViewAnims.cs`,
`IT6WeaponViewAnimHost`); the anim tree driver must implement that interface, shaped by the skeletal SDK handoff (875ca9c8, 46c1065d).
(c) `averagePitch` from lane H's PM_CalcPlayerPitch; XAnimSetGoalWeight / XAnimCalc port behind the driver.

**HANDOFF update 2 (2026-10-02, chain steps 1-3 done).**
* Done: `T6ZoneAnimScript.Load` (plugin: rawfile `mp/playeranim.script` + `animtrees/multiplayer.atr` + XAnimParts lengths -> `T6AnimScriptData`);
  `T6AnimScriptFactory` (game: per-database cache, `Attach(host, database, registry, defs)` sets `T6PmoveHost.AnimScripts` once `g_playerAnimTypeNames` is
  loaded) attached in `T6ServerPmove.Pmove` and the rig's prediction client (`T6PredictionClient.Host`); headless check
  `BlackOps2CSharpTests anim <install> <map> [--log]` (`T6AnimHeadless`): the local pmove sim over mp_raid collision, an `an94_mp` rifleman
  (anim type "default"), asserts idle stand/crouch/prone = `pb_stand_alert` / `pb_crouch_alert` / `pb_prone_aim`, the prone-to-stand event =
  `pb_prone2stand`, a landing = `pb_*_land`; `--log` prints the chosen legs/torso animation every frame.
* NOT attached: `T6LocalPlayerSim` creators (`WalkingCharacter`, `T6PmoveHeadless`) have no database in scope; the headless anim check attaches it itself.
* Found (lane H / pmove owner): while moving the pmove chooses NO animation, because `T6Footsteps` leaves PM_ApplyLegAnimations /
  PM_ApplyMovementAnimations / PM_Footsteps_TurnAnim / PM_ShouldFlinch untranscribed (its header says so), and `PM_GetMaxSpeed` traps for any weapon index
  other than 0 (the check maps index 0 to the rifle through `WeaponZeroAs` for the script only). `averagePitch` (PM_CalcPlayerPitch) is lane H's.
* Step 4 (tree driver) NOT started, scoped: (a) the SDK (`docs/skeletal_mesh_sdk_handoff.md`) is still uncommitted/uncompiled as a whole
  (`managed/Ferrite.Managed.Abstractions/SkeletalMesh.cs` untracked), so an adapter `T6SkeletalAnimDriver : IT6AnimDriver` over `SkeletalMeshComponent` /
  `AnimationInstance` (Play -> `PlaySequence(AnimPlayRequest)`, SetWeight -> `AnimationInstance.SetWeight`, HasFinished -> `GetSequence`, bones -> `GetBoneTransform`,
  Attach -> `AttachToComponent` / `SetLeaderPoseComponent` for meld, Notify -> `OnNotify`) must wait for that commit to keep the committed tree compiling.
  (b) `IT6WeaponViewAnimHost` needs the retail XAnim slot state, which is its own transcription (recovered source in E:\GitHub\BlackOps2\Engine\src):
  `XAnimSetGoalWeightNode` (CIL_library/source_part138.cpp:1110, 0071c880), `XAnimSetGoalWeight` / `XAnimSetTime` / `XAnimSetAnimRate` / `XAnimGetTime` /
  `XAnimGetWeight` / `XAnimHasFinished` (AnimModel/xanim.cpp), `XAnimRestart` (part138:903), `XAnimUpdateOldTime` (part138:1318) and the
  time/weight update, `PlayADSAnim` (part94:1379), `StartWeaponAnim` (part125:459, 004b5dd0 with the perk multipliers). The viewmodel tree is flat
  (slots 0..0x57 are siblings), so a flat `T6XAnimSlotState` (weight, goalWeight, goalTime, rate, currentAnimTime, oldTime, cycleCount, instantWeightChange)
  with those functions is the exact next piece; the adapter then maps its per-frame result onto `IT6AnimDriver` weights/rates/times.
