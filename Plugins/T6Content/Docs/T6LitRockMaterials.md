# Lit rock tile-blend material slice

The previous extractor could not choose a colour image for the three `COLOR_MAP`
textures of the no-specular rock shader, and published an untextured material.
The provider now emits MJ01 v2 `defaultLit` materials with all six textures and
six material constants for the exact verified shader pair. Identification uses
the full SHA256 of both DXBC programs, not a material or technique-set name.
Changed shader programs retain the existing extraction policy; changed bindings
or render states of a recognized program fail explicitly.

Retail evidence: the installed `mp_raid` zone and its resident MP zones,
technique 5 pass 0, `mlv_sw4_3d_cod7_tile_blend_26zq1w22`:

- VS `pimp_shader_sw4_3d_cod7_tile_blend_e11f113c.hlsl`:
  `CABB5FF9B9F208485A493010E69487B02882AA4781560F8CE4387A2060ED037E`
- PS `pimp_shader_sw4_3d_cod7_tile_blend_378c01b7.hlsl`:
  `1ED784F3782572ECFAB4122045BF56098BC46E8239D3C21717EF7891AEB2589B`
- Render state `loadBits0 = 0x18128812`, `loadBits1 = 13`: opaque,
  alpha-test disabled, back-face culling, depth write enabled.

The shader material kernel preserves the pixel program's squared green mask
blend weight; two independently tiled colour/normal textures; macro normal;
normal XY decode literals `0x40808102` and `0xc0010204`; material height
scales; squared red-mask AO plus adjustment; vertex tint before gamma-2 decode.
The six texture hashes in GPU texture-slot order are `ED0A4F83`, `13A78442`,
`B6F4DFA4`, `CAB2F6A7`, `D568578A`, `9D8A8DA9`. The pass arguments and
their sampler indices determine the bindings; the writer converts each texture's
retail sampler state through the existing sampler decoder.

Reproduce evidence with `T6ContentTests material-shaders <install> mp_raid
<dump-dir> rock`, then `fxc /dumpbin /Lx` on the generated VS/PS files.
The command saves named metadata, raw pass arguments, constants, textures,
states and full program hashes with digest-based filenames.

Validation: the full changed plugin sources compiled without warnings/errors in
a focused standalone C# assembly. `T6ContentTests tile-blend <install>` checked
five no-specular mlv rock materials in the actual raid database: six textures,
six constants, emitted shader/material policy, bindings and wrap addressing,
and rejection of an altered blend state. The distinct specular cliffside shader
was excluded. This is extraction/serialization evidence, not rendered parity.

## Explicit remaining gates

`DefaultLit` supplies approximate generic lighting. Retail's model-lighting 3D
lookup, per-instance lighting correction and baked lighting are not transcribed
by this material slice (G-B5d). The retail vertex fog and the fog lerp of the lit
colour are (G-B2c: `BaseColor = weight * albedo`, `EmissiveColor = fogColor -
weight * fogColor`), and exposure is the view's E1 encoding
(`Docs/T6SceneRadianceContract.md` section 3 step 4). SDK tangent-frame handling can also
differ from retail's tangent transform. There is no production renderer or live
visual acceptance yet.

The plugin publishes the rock meshes' retail vertex colours as SJ01 version 2
`vertexColors` (one [R, G, B, A] 0..255 per vertex, decoded from the
`GfxPackedVertex` colour at +16: R8G8B8A8_UNORM memory bytes R, G, B, A, so
packed `0xAABBGGRR`; T6ExtractionSpec.md section 1, `GfxColor` in
`E:\GitHub\BlackOps2\Engine\Include\ghidra_types.h`).
The client input layout was independently checked in `E:\GudStuff\t6mp.exe`
(SHA256 `7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752`):
the source table at `0x00d2afe0`, PACKED=1 and PACKED_WORLD=4, colour source 1,
contains `(stream=0, offset=16, DXGI format=28)`. The semantic table at
`0x00d2b288` contains COLOR0. The declaration constructor reads these fields
at `0x00733957`, `0x007339da` and `0x007339e2`. Reproduce with
`python Tools/verify_vertex_colour_layout.py E:\GudStuff\t6mp.exe` from the
plugin directory. The address in T6ExtractionSpec.md is the server reference;
these are separately verified client addresses.

All-white meshes stay
SJ01 version 1 with no colour field. `T6ContentTests vertex-colors <install>
[map]` checks every drawable LOD 0 of the XModels drawing with the five
fingerprinted materials byte-for-byte against the zone's raw colour bytes and
packed words, and checks the SJ01 version/entries; `provider` covers the
synthetic v2 serialization contract. Flattened engine prop colour forwarding
is owned separately. `mc` rock programs, specular rocks, fountain and
distant-mountain materials, layered world screens/windows and water require
their own shader evidence and separate implementation tasks.

## Vertex colour validation (2026-10-03)

The full plugin and test sources compiled with zero warnings and errors.
`tile-blend` passed the five fingerprinted materials and specular exclusion;
`vertex-colors` compared 5,215 vertices from four retail Raid rock meshes to
the loaded zone bytes. Those rock vertices are all white, so tinted SJ01 v2
serialization is covered by the synthetic provider case. `provider` completed
with 180 passes, zero failures and one existing extractor item pending. Its
material-rule mirror now accepts `defaultLit` as the native converter does.
The client declaration-table check above also passed. These are asset and
serialization checks; gameplay and rendered tint remain unverified.
