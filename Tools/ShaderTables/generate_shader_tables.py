r"""Generates Source/BlackOps2CSharp/T6ShaderTables.g.cs purely from the BlackOps2 C++ source tree:
  - Engine/Data/ghidra_data_definitions.cpp & Engine/Data/ghidra_data_image.cpp:
      * s_cbufferSizes__00ab2590       (4 uint32): constant buffer byte sizes for b0..b3
      * g_customVertexCodeConstMapping (37 x CustomCodeConstantMapping <HHHBB)
      * g_customPixelCodeConstMapping  (41 x CustomCodeConstantMapping <HHHBB)
      * s_streamSourceInfo             (20 x 11 x stream_source_info_t <BBB)
      * s_streamDestInfo               (20 x stream_dest_info_t { const char*, byte })
      * g_vertexDataStride0            (20 x uint8)
      * g_vertexDataStride1            (20 x uint8)
      * DCONSTr_polygonOffsetScale     (float32 = -1.0f)
      * __mask__NegFloat_              (uint32 = 0x80000000)
      * DCONSTcg_hudLegacySplitscreenScale (float32 = 2.0f, sm_polygonOffsetScale default)
      * s_polygonOffsetBitNames        (4 active entries: "0", "1", "2", "shadowmap")
      * s_cullTable                    (4 x uint32 D3D11_CULL_MODE)
      * s_depthTestTable               (4 x uint32 D3D11_COMPARISON_FUNC)
  - Engine/src/Renderer/gfx_d3d_r_state.cpp (R_HW_CreateRasterizerState, lines 418-489)
  - Engine/src/Renderer/gfx_d3d_r_dvars.cpp (sm_polygonOffsetBias = 0x2000, lines 1855-1866)
  - Engine/src/Core/dvar.cpp                (sm_polygonOffsetScale, lines 756-766)
  - Game/Client/src/PC/r_init_pc/r_device.cpp (dx.depthStencilFormat = 0x14, line 809)
  - Game/Client/src/PC/r_init_pc/r_rendertarget.cpp ($scene / shadowmap / framebuffer depth formats)
  - Engine/Include/ghidra_types.h           (DXGI_FORMAT, MaterialVertexDeclType, etc.)

Pure C++ source extraction (no binary inspection).
"""
import os
import pathlib
import re
import struct
import sys

DEFAULT_SOURCE_ROOT = r"I:\github\BlackOps2"


def parse_args(argv: list[str]) -> tuple[pathlib.Path, bool, bool]:
    check_only = False
    stdout_only = False
    root_arg = None
    for arg in argv[1:]:
        if arg == "--check":
            check_only = True
        elif arg == "--stdout":
            stdout_only = True
        elif root_arg is None:
            root_arg = arg
        else:
            raise SystemExit(f"Unexpected argument: {arg}")
    root = pathlib.Path(root_arg or os.environ.get("T6_SOURCE_ROOT", DEFAULT_SOURCE_ROOT))
    return root, check_only, stdout_only


def load_source_data(root: pathlib.Path):
    defs_path = root / "Engine" / "Data" / "ghidra_data_definitions.cpp"
    img_path = root / "Engine" / "Data" / "ghidra_data_image.cpp"
    r_state_path = root / "Engine" / "src" / "Renderer" / "gfx_d3d_r_state.cpp"
    r_dvars_path = root / "Engine" / "src" / "Renderer" / "gfx_d3d_r_dvars.cpp"
    dvar_path = root / "Engine" / "src" / "Core" / "dvar.cpp"
    r_device_path = root / "Game" / "Client" / "src" / "PC" / "r_init_pc" / "r_device.cpp"
    r_rt_path = root / "Game" / "Client" / "src" / "PC" / "r_init_pc" / "r_rendertarget.cpp"
    types_path = root / "Engine" / "Include" / "ghidra_types.h"

    for p in (defs_path, img_path, r_state_path, r_dvars_path, dvar_path, r_device_path, r_rt_path, types_path):
        if not p.is_file():
            raise FileNotFoundError(f"Required BlackOps2 C++ source file not found: {p}")

    defs_text = defs_path.read_text(encoding="utf-8")
    img_text = img_path.read_text(encoding="utf-8")
    brace_start = img_text.index("{") + 1
    brace_end = img_text.rindex("}")
    data_image = bytes(int(tok) for tok in re.findall(r"\d+", img_text[brace_start:brace_end]))

    copies: dict[str, tuple[int, int]] = {}
    for m in re.finditer(r"\{\s*\(void\s*\*\)&([A-Za-z0-9_$]+),\s*(\d+)u,\s*(\d+)u\s*\}", defs_text):
        copies[m.group(1)] = (int(m.group(2)), int(m.group(3)))

    fixups: dict[tuple[str, int], tuple[str, int]] = {}
    for m in re.finditer(
        r"^\s*\{\s*\(void\s*\*\)&([A-Za-z0-9_$]+),\s*(\d+)u,\s*\(const\s+void\s*\*\)&([A-Za-z0-9_$]+),\s*(-?\d+)\s*\},",
        defs_text,
        re.M,
    ):
        fixups[(m.group(1), int(m.group(2)))] = (m.group(3), int(m.group(4)))

    def read_sym(name: str, expected_size: int | None = None) -> bytes:
        if name not in copies:
            raise KeyError(f"Symbol '{name}' not found in ghidra_image_copies")
        off, sz = copies[name]
        if expected_size is not None and sz != expected_size:
            raise ValueError(f"Symbol '{name}' size {sz} != expected {expected_size}")
        return data_image[off : off + sz]

    def read_cstr_fixup(target_sym: str, field_offset: int) -> str:
        pointee, delta = fixups[(target_sym, field_offset)]
        raw = read_sym(pointee)[delta:]
        return raw.split(b"\x00", 1)[0].decode("ascii")

    # Verify source-level constants in C++ functions/headers.
    r_state_text = r_state_path.read_text(encoding="utf-8")
    if "uVar2 = scratch * -0x100;" not in r_state_text or "fVar3 = (float)scratch * DCONSTr_polygonOffsetScale;" not in r_state_text:
        raise RuntimeError("Unexpected R_HW_CreateRasterizerState polygon-offset formula in gfx_d3d_r_state.cpp")
    if "desc[4] = 0;" not in r_state_text:
        raise RuntimeError("Expected DepthBiasClamp (desc[4] = 0) in gfx_d3d_r_state.cpp")

    r_dvars_text = r_dvars_path.read_text(encoding="utf-8")
    sm_bias_pos = r_dvars_text.index('"sm_polygonOffsetBias"')
    m_bias = re.search(
        r"local_30\s*=\s*\(ghidra_bytes<4>\)(0x[0-9a-fA-F]+|\d+);",
        r_dvars_text[max(0, sm_bias_pos - 600) : sm_bias_pos],
    )
    if not m_bias:
        raise RuntimeError("Could not parse sm_polygonOffsetBias default in gfx_d3d_r_dvars.cpp")
    sm_bias_default = int(m_bias.group(1), 0)

    dvar_text = dvar_path.read_text(encoding="utf-8")
    if "value_01.value = DCONSTcg_hudLegacySplitscreenScale;" not in dvar_text or '"sm_polygonOffsetScale"' not in dvar_text:
        raise RuntimeError("Could not verify sm_polygonOffsetScale default source in Engine/src/Core/dvar.cpp")

    r_device_text = r_device_path.read_text(encoding="utf-8")
    m_ds = re.search(r"dx\.depthStencilFormat\s*=\s*(0x[0-9a-fA-F]+|\d+);", r_device_text)
    if not m_ds:
        raise RuntimeError("Could not parse dx.depthStencilFormat assignment in r_device.cpp")
    scene_ds_dxgi = int(m_ds.group(1), 0)

    types_text = types_path.read_text(encoding="utf-8", errors="replace")
    m_d32s8 = re.search(r"DXGI_FORMAT_D32_FLOAT_S8X24_UINT\s*=\s*(\d+)", types_text)
    m_d32 = re.search(r"DXGI_FORMAT_D32_FLOAT\s*=\s*(\d+)", types_text)
    m_d24s8 = re.search(r"DXGI_FORMAT_D24_UNORM_S8_UINT\s*=\s*(\d+)", types_text)
    if not (m_d32s8 and m_d32 and m_d24s8):
        raise RuntimeError("Could not parse DXGI_FORMAT depth constants in ghidra_types.h")
    assert scene_ds_dxgi == int(m_d32s8.group(1)) == 20
    shadowmap_ds_dxgi = int(m_d32.group(1))
    framebuffer_ds_dxgi = int(m_d24s8.group(1))

    r_rt_text = r_rt_path.read_text(encoding="utf-8")
    assert "R_InitShadowmapRenderTarget" in r_rt_text and "DXGI_FORMAT_D32_FLOAT" in r_rt_text
    assert "R_InitFrameBufferRenderTarget" in r_rt_text and "DXGI_FORMAT_D24_UNORM_S8_UINT" in r_rt_text

    return read_sym, read_cstr_fixup, sm_bias_default, scene_ds_dxgi, shadowmap_ds_dxgi, framebuffer_ds_dxgi


def float_literal(val: float) -> str:
    if val == 0.0:
        return "0f"
    if val == int(val):
        return f"{int(val)}f"
    return f"{val!r}f"


def build_csharp(root: pathlib.Path) -> str:
    (
        read_sym,
        read_cstr_fixup,
        sm_bias_default,
        scene_ds_dxgi,
        shadowmap_ds_dxgi,
        framebuffer_ds_dxgi,
    ) = load_source_data(root)

    cb_sizes = struct.unpack("<4I", read_sym("s_cbufferSizes__00ab2590", 16))

    vs_raw = read_sym("g_customVertexCodeConstMapping", 37 * 8)
    vs_mappings = [struct.unpack_from("<HHHBB", vs_raw, i * 8) for i in range(37)]

    ps_raw = read_sym("g_customPixelCodeConstMapping", 41 * 8)
    ps_mappings = [struct.unpack_from("<HHHBB", ps_raw, i * 8) for i in range(41)]

    src_raw = read_sym("s_streamSourceInfo", 20 * 11 * 3)
    stream_sources = [
        [struct.unpack_from("<BBB", src_raw, (decl * 11 + src) * 3) for src in range(11)]
        for decl in range(20)
    ]

    dst_raw = read_sym("s_streamDestInfo", 20 * 8)
    stream_dests = [(read_cstr_fixup("s_streamDestInfo", i * 8), dst_raw[i * 8 + 4]) for i in range(20)]

    stride0 = list(read_sym("g_vertexDataStride0", 20))
    stride1 = list(read_sym("g_vertexDataStride1", 20))

    poly_scale_const = struct.unpack("<f", read_sym("DCONSTr_polygonOffsetScale", 4))[0]
    neg_float_mask = struct.unpack("<I", read_sym("__mask__NegFloat_", 4))[0]
    sm_scale_default = struct.unpack("<f", read_sym("DCONSTcg_hudLegacySplitscreenScale", 4))[0]
    cull_table = struct.unpack("<4I", read_sym("s_cullTable", 16))
    depth_test_table = struct.unpack("<4I", read_sym("s_depthTestTable", 16))

    po_bits_raw = read_sym("s_polygonOffsetBitNames", 5 * 8)
    poly_entries = []
    for idx in range(4):
        name = read_cstr_fixup("s_polygonOffsetBitNames", idx * 8)
        bits = struct.unpack_from("<I", po_bits_raw, idx * 8 + 4)[0]
        assert bits == (idx << 4), f"Unexpected stateBits1 mask 0x{bits:x} for polygonOffset {idx}"
        # R_HW_CreateRasterizerState (Engine/src/Renderer/gfx_d3d_r_state.cpp:441-483):
        is_shadowmap = (bits & 0x30) == 0x30
        if is_shadowmap:
            u_var2 = sm_bias_default
            f_var3 = sm_scale_default
        else:
            scratch = (bits & 0x30) >> 4
            u_var2 = scratch * -0x100
            f_var3 = float(scratch) * poly_scale_const
        depth_bias = -u_var2
        f_bits = struct.unpack("<I", struct.pack("<f", f_var3))[0] ^ neg_float_mask
        slope_bias = struct.unpack("<f", struct.pack("<I", f_bits))[0]
        if slope_bias == 0.0:
            slope_bias = 0.0  # canonicalize +0.0
        poly_entries.append((idx, name, bits, depth_bias, slope_bias, 0.0, is_shadowmap))

    # Sanity checks against verified retail C++ invariants.
    assert cb_sizes == (2448, 1040, 512, 192), f"Unexpected cbuffer sizes: {cb_sizes}"
    assert all(cb < 4 and rc >= 1 and dst + rc * 16 <= cb_sizes[cb] for cb, dst, _, _, rc in vs_mappings)
    assert all(cb < 4 and rc >= 1 and dst + rc * 16 <= cb_sizes[cb] for cb, dst, _, _, rc in ps_mappings)
    assert stream_dests[0] == ("POSITION", 0) and stream_dests[19] == ("BLENDWEIGHT", 0)
    assert poly_scale_const == -1.0 and neg_float_mask == 0x80000000
    assert sm_bias_default == 8192 and sm_scale_default == 2.0
    assert poly_entries == [
        (0, "0", 0x00, 0, 0.0, 0.0, False),
        (1, "1", 0x10, 256, 1.0, 0.0, False),
        (2, "2", 0x20, 512, 2.0, 0.0, False),
        (3, "shadowmap", 0x30, -8192, -2.0, 0.0, True),
    ], f"Unexpected polygonOffset table: {poly_entries}"
    assert cull_table == (1, 1, 3, 2)
    assert depth_test_table == (8, 5, 3, 7)

    out = [
        "// <auto-generated> by Tools/ShaderTables/generate_shader_tables.py from BlackOps2 C++ source (Engine/Data/*, Engine/src/*, Game/Client/*); do not edit. </auto-generated>",
        "namespace T6.Game;",
        "",
        "/// <summary>MaterialVertexDeclType (Engine/Include/ghidra_types.h:11478-11498).</summary>",
        "internal enum T6VertexDeclType : byte",
        "{",
        "    Generic = 0,",
        "    Packed = 1,",
        "    PackedLmapVc = 2,",
        "    World = 3,",
        "    PackedWorld = 4,",
        "    PackedWorldT1N0 = 5,",
        "    PackedWorldT1N1 = 6,",
        "    PackedWorldT2N0 = 7,",
        "    PackedWorldT2N1 = 8,",
        "    PackedWorldT2N2 = 9,",
        "    PackedWorldT3N0 = 10,",
        "    PackedWorldT3N1 = 11,",
        "    PackedWorldT3N2 = 12,",
        "    PackedWorldT4N0 = 13,",
        "    PackedWorldT4N1 = 14,",
        "    PackedWorldT4N2 = 15,",
        "    PosTex = 16,",
        "    ParticleCloud = 17,",
        "    PosColor = 18,",
        "    PosFp16Tex = 19,",
        "    Count = 20,",
        "}",
        "",
        "/// <summary>CustomCodeConstantMapping (Engine/Include/ghidra_types.h:33812): cbuffer u16, dest byte offset u16, codeConst {index u16, firstRow u8, rowCount u8}.</summary>",
        "internal readonly record struct T6CustomCodeConstMapping(ushort Buffer, ushort DestOffset, ushort CodeIndex, byte FirstRow, byte RowCount);",
        "",
        "/// <summary>stream_source_info_t (Engine/Include/ghidra_types.h:104249): Stream (0xff = invalid, 0xfe = optional/omitted), Offset, DxgiFormat.</summary>",
        "internal readonly record struct T6StreamSourceInfo(byte Stream, byte Offset, byte DxgiFormat);",
        "",
        "/// <summary>stream_dest_info_t (Engine/Include/ghidra_types.h:104224): D3D semantic Usage string and UsageIndex.</summary>",
        "internal readonly record struct T6StreamDestInfo(string SemanticName, byte SemanticIndex);",
        "",
        "/// <summary>",
        "/// Retail D3D11_RASTERIZER_DESC depth-bias parameters produced by R_HW_CreateRasterizerState",
        "/// (Engine/src/Renderer/gfx_d3d_r_state.cpp:418-489) for stateBits1 &amp; 0x30 (s_polygonOffsetBitNames,",
        "/// Engine/Data/ghidra_data_definitions.cpp:53156,102550,142112-142115).",
        "/// Note: retail 3D $scene uses reversed-Z (GreaterEqual, near=1, far=0) on DXGI_FORMAT_D32_FLOAT_S8X24_UINT,",
        "/// so positive DepthBias (+256, +512) and SlopeScaledDepthBias (+1, +2) push decals toward the camera.",
        "/// </summary>",
        "internal readonly record struct T6PolygonOffsetEntry(",
        "    byte Index,",
        "    string Name,",
        "    uint StateBitsMask,",
        "    int RetailDepthBias,",
        "    float RetailSlopeScaledDepthBias,",
        "    float RetailDepthBiasClamp,",
        "    bool IsShadowmap);",
        "",
        "/// <summary>Retail renderer tables extracted from the BlackOps2 C++ source tree (Engine/Data/*, Engine/src/*, Game/Client/*).</summary>",
        "internal static class T6ShaderTables",
        "{",
        "    /// <summary>R_CreateGfxDeviceInternal (Game/Client/src/PC/r_init_pc/r_device.cpp:809) &amp; R_InitFullscreenRenderTargetImage (r_rendertarget.cpp:333-361,726): dx.depthStencilFormat = 0x14 (DXGI_FORMAT_D32_FLOAT_S8X24_UINT = 20, Engine/Include/ghidra_types.h:8879) used by 3D $scene (gfxRenderTargets[4]).</summary>",
        f"    internal const int SceneDepthStencilDxgiFormat = {scene_ds_dxgi};",
        "",
        "    /// <summary>R_InitShadowmapRenderTarget (Game/Client/src/PC/r_init_pc/r_rendertarget.cpp:389-390,744-761): DXGI_FORMAT_D32_FLOAT = 40 (Engine/Include/ghidra_types.h:8899) used by $shadowmap_sun and $shadowmap_spot.</summary>",
        f"    internal const int ShadowmapDepthStencilDxgiFormat = {shadowmap_ds_dxgi};",
        "",
        "    /// <summary>R_InitFrameBufferRenderTarget (Game/Client/src/PC/r_init_pc/r_rendertarget.cpp:432,445): DXGI_FORMAT_D24_UNORM_S8_UINT = 45 (Engine/Include/ghidra_types.h:8904) used only on the 2D swapchain backbuffer (gfxRenderTargets[2]).</summary>",
        f"    internal const int FrameBufferDepthStencilDxgiFormat = {framebuffer_ds_dxgi};",
        "",
        "    /// <summary>DCONSTr_polygonOffsetScale (Engine/Data/ghidra_data_definitions.cpp:3754,59949): -1.0f.</summary>",
        f"    internal const float PolygonOffsetScaleConst = {float_literal(poly_scale_const)};",
        "",
        "    /// <summary>sm_polygonOffsetBias default (Engine/src/Renderer/gfx_d3d_r_dvars.cpp:1855-1866): 0x2000 (8192).</summary>",
        f"    internal const int ShadowmapPolygonOffsetBiasDefault = {sm_bias_default};",
        "",
        "    /// <summary>sm_polygonOffsetScale default (Engine/src/Core/dvar.cpp:756-766, DCONSTcg_hudLegacySplitscreenScale at ghidra_data_definitions.cpp:1409,57604): 2.0f.</summary>",
        f"    internal const float ShadowmapPolygonOffsetScaleDefault = {float_literal(sm_scale_default)};",
        "",
        "    /// <summary>s_cbufferSizes (Engine/Data/ghidra_data_definitions.cpp:51725,56654,102275): byte sizes of b0..b3 (PerSceneConsts, PerObjectConsts, $Globals, dlights).</summary>",
        f"    internal static readonly int[] ConstantBufferSizes = [{', '.join(str(x) for x in cb_sizes)}];",
        "",
        "    /// <summary>s_cullTable (Engine/Data/ghidra_data_definitions.cpp:52384,102384; gfx_d3d_r_state.cpp:438): D3D11_CULL_MODE [NONE=1, NONE=1, BACK=3, FRONT=2] indexed by (stateBits0 &gt;&gt; 14) &amp; 3.</summary>",
        f"    internal static readonly uint[] CullTable = [{', '.join(str(x) for x in cull_table)}];",
        "",
        "    /// <summary>s_depthTestTable (Engine/Data/ghidra_data_definitions.cpp:52467,102408; gfx_d3d_r_state.cpp:371): D3D11_COMPARISON_FUNC [ALWAYS=8, GREATER=5, EQUAL=3, GREATER_EQUAL=7] indexed by (stateBits1 &gt;&gt; 2) &amp; 3.</summary>",
        f"    internal static readonly uint[] DepthTestTable = [{', '.join(str(x) for x in depth_test_table)}];",
        "",
        "    /// <summary>",
        "    /// R_HW_CreateRasterizerState (Engine/src/Renderer/gfx_d3d_r_state.cpp:432-483) + s_polygonOffsetBitNames",
        "    /// (Engine/Data/ghidra_data_definitions.cpp:53156,102550,142112-142115): indexed by (stateBits1 &gt;&gt; 4) &amp; 3.",
        "    /// Entries 1 (\"1\") and 2 (\"2\") are both decal polygon-offset tiers (scratch = 1, 2 -> DepthBias = +256, +512;",
        "    /// SlopeScaledDepthBias = +1.0f, +2.0f; DepthBiasClamp = 0.0f); entry 3 (\"shadowmap\", 0x30) uses negated",
        "    /// sm_polygonOffsetBias / sm_polygonOffsetScale defaults (-8192, -2.0f, 0.0f).",
        "    /// </summary>",
        "    internal static readonly T6PolygonOffsetEntry[] PolygonOffsetTable =",
        "    [",
    ]

    for idx, name, bits, db, sdb, clamp, is_sm in poly_entries:
        sm_lit = "true" if is_sm else "false"
        out.append(
            f'        new({idx}, "{name}", 0x{bits:02x}u, {db}, {float_literal(sdb)}, {float_literal(clamp)}, {sm_lit}),'
        )

    out += [
        "    ];",
        "",
        "    /// <summary>g_customVertexCodeConstMapping (Engine/Data/ghidra_data_definitions.cpp:47790,100886, 37 entries): R_SetCustomCodeConstants vertex pre-writes.</summary>",
        "    internal static readonly T6CustomCodeConstMapping[] CustomVertexCodeConstMapping =",
        "    [",
    ]

    for cb, dst, idx, fr, rc in vs_mappings:
        out.append(f"        new({cb}, {dst}, {idx}, {fr}, {rc}),")

    out += [
        "    ];",
        "",
        "    /// <summary>g_customPixelCodeConstMapping (Engine/Data/ghidra_data_definitions.cpp:47783,100882, 41 entries): R_SetCustomCodeConstants pixel pre-writes.</summary>",
        "    internal static readonly T6CustomCodeConstMapping[] CustomPixelCodeConstMapping =",
        "    [",
    ]

    for cb, dst, idx, fr, rc in ps_mappings:
        out.append(f"        new({cb}, {dst}, {idx}, {fr}, {rc}),")

    out += [
        "    ];",
        "",
        "    /// <summary>s_streamDestInfo (Engine/Data/ghidra_data_definitions.cpp:53370,102609,142468-142487, 20 entries): Material_BuildVertexDecl destination shader input semantics.</summary>",
        "    internal static readonly T6StreamDestInfo[] StreamDestInfo =",
        "    [",
    ]

    for sem, idx in stream_dests:
        out.append(f'        new("{sem}", {idx}),')

    out += [
        "    ];",
        "",
        "    /// <summary>s_streamSourceInfo (Engine/Data/ghidra_data_definitions.cpp:53371,102610, 20 x 11 entries): Material_BuildVertexDecl vertex stream element layouts per T6VertexDeclType.</summary>",
        "    internal static readonly T6StreamSourceInfo[][] StreamSourceInfo =",
        "    [",
    ]

    for decl in range(20):
        elems = ", ".join(f"new(0x{s:02x}, {o}, {t})" for s, o, t in stream_sources[decl])
        out.append(f"        [{elems}],")

    out += [
        "    ];",
        "",
        "    /// <summary>g_vertexDataStride0 (Engine/Data/ghidra_data_definitions.cpp:48456,101114, 20 entries): R_SetStreamsForBspSurface stream 0 byte strides.</summary>",
        f"    internal static readonly byte[] WorldVertexDataStride0 = [{', '.join(str(x) for x in stride0)}];",
        "",
        "    /// <summary>g_vertexDataStride1 (Engine/Data/ghidra_data_definitions.cpp:48457,101115, 20 entries): R_SetStreamsForBspSurface stream 1 byte strides.</summary>",
        f"    internal static readonly byte[] WorldVertexDataStride1 = [{', '.join(str(x) for x in stride1)}];",
        "}",
    ]

    return "\n".join(out) + "\n"


def main() -> None:
    root, check_only, stdout_only = parse_args(sys.argv)
    generated = build_csharp(root)
    if stdout_only:
        sys.stdout.write(generated)
        return
    dest_path = pathlib.Path(__file__).resolve().parent.parent.parent / "Source" / "BlackOps2CSharp" / "T6ShaderTables.g.cs"
    if check_only:
        existing = dest_path.read_text(encoding="utf-8")
        if existing != generated:
            raise SystemExit(f"MISMATCH: {dest_path} does not match generate_shader_tables.py output")
        print(f"OK: {dest_path} matches generate_shader_tables.py output ({len(generated)} bytes)")
        return
    dest_path.write_text(generated, encoding="utf-8", newline="\n")
    print(f"wrote {dest_path} ({len(generated)} bytes) from {root}")


if __name__ == "__main__":
    main()
