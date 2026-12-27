# `t6.clipmap` provider query data

Producer: `Source/T6Content/Content/T6ClipMapBlob.cs` (T6WorldCollision.Add). Reader:
`projects/BlackOps2CSharp/Source/BlackOps2CSharp/T6ClipMap.cs`. Carried as WJ01 v7 `providerQueryData`
(FerriteProviderContract.md) and read at run time with `World.GetProviderQueryData("t6.clipmap")`.

Purpose: T6 player movement (PM_GroundTrace / PM_StepSlideMove over phys GJK) walks the retail world clipMap_t.
It uses CM_BoxLeafnums_r over the BSP, then per leaf the leaf-brush-node tree, then the collision aabb trees and
partitions. The GJK candidate order, and so the result, depends on those structures, their order and their
exact values. The engine's collision query geometry does not preserve them, so this blob carries them unchanged.

## Format version 1

All values are little-endian, and there is no padding between arrays. Each array is a u32 element count followed
by its elements. Indices refer to this blob's own arrays. Retail pointers are rewritten as indices, and nothing
else changes.

| # | Array | Element (bytes) | Content |
|---|-------|-----------------|---------|
| 0 | magic | u32 | `0x4D433654` ('T6CM'), no count |
| 1 | planes | 20 | raw `cplane_s`: normal f32x3, dist f32, type u8, signbits u8, pad u8x2 |
| 2 | nodes | 8 | `cNode_t`: plane index u32 (into planes), children i16x2 (retail values: >= 0 node, < 0 is -1-leaf) |
| 3 | leafs | 44 | raw `cLeaf_s`: firstCollAabbIndex u16, collAabbCount u16, brushContents i32, terrainContents i32, mins f32x3, maxs f32x3, leafBrushNode i32, cluster i16, pad u16 |
| 4 | leafBrushNodes | 20 | axis u8, pad u8, leafBrushCount i16, contents i32, then 12 data bytes: if leafBrushCount > 0, the first index into leafBrushes u32 and 8 zero bytes; otherwise raw `cLeafBrushNodeChildren_t` (dist f32, range f32, childOffset u16x2) |
| 5 | leafBrushes | 2 | brush index u16. The flattened per-node brush lists, in node order |
| 6 | materials | 8 | `ClipMaterial` surfaceFlags i32, contentFlags i32 (name omitted) |
| 7 | brushes | 96 | mins f32x3, contents i32, maxs f32x3, numsides u32, firstSide u32 (into sides), axial_cflags i32x6, axial_sflags i32x6, numverts u32, firstVert u32 (into brushVerts), material surface flags i32 (T6WorldCollision.MaterialFromBrush) |
| 8 | sides | 12 | `cbrushside_t`: plane index u32, cflags i32, sflags i32. Per-brush runs in retail side order |
| 9 | brushVerts | 12 | f32x3. Per-brush runs in retail vertex order |
| 10 | aabbTrees | 32 | raw `CollisionAabbTree`: origin f32x3, materialIndex u16, childCount u16, halfSize f32x3, u i32 (firstChildIndex / partitionIndex) |
| 11 | partitions | 16 | raw `CollisionPartition`: triCount u8, pad u8x3, firstTri i32, nuinds i32, fuind i32 |
| 12 | verts | 12 | clipMap verts f32x3 |
| 13 | triIndices | 6 | u16x3 per triangle (count is the triangle count) |
| 14 | uinds | 2 | ClipInfo uinds u16 |

The last leaf-brush node is CM's temp box model. It lists brush index `numBrushes`, the box brush that
CM_InitBoxHull appends at run time. That brush is not in the blob, and no world leaf reaches the node.

A reader must reject bad magic, truncation and trailing bytes. It must also reject any out-of-range index among
the BSP, the brushes and sides, the aabb trees, the partitions, and the leaf-brush nodes the world's leafs reach.

Tooling: `T6ContentTests world <install> [map ...] --dump-clipmap=<dir>` writes `<map>.t6cm`. With
`T6_CLIPMAP_DIR=<dir>`, `Tests/GjkTests` parses every dump with the game's reader. A later format version
bumps `formatVersion`. The reader keeps decoding every older version it has shipped.

Multi-player note: retail shares one GJK cache and query cache across clients, because the server keys them by the
stack `pmove_t` address. The game keeps them per player, which gives the same result for one player.
