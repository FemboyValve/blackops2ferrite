using System.Numerics;

namespace T6.Content.Lui;

// ============================================================================
// The client renderer front end LUI draws through: the C# transcription of the BlackOps2 reconstruction's
// Game/Client/Executable/modules/r_rendercmds_pc/r_rendercmds_lui.cpp (t6mp.exe addresses in every banner). Retail
// writes each command into the frame's command list (R_GetCommandBuffer 0070fa70); the port hands the same payload
// to the ambient ILuiRenderSink (Lui.RenderSink), so what reaches the sink is exactly what retail's list holds.
//
// Not reproduced, because they only exist for the retail command list and change no command a sink sees:
//   * the `s_cmdList->check += 0x400 / -= 0x400` bracket around every call site and the out-of-bracket counter
//     02b6c698 (read only by a debug report);
//   * the command-list capacity test (a full list drops the command; a sink is unbounded) and the critical
//     reserve for ids >= 0xb;
// R_SetupViewProjectionMatrices' projection-zoom branch is kept (r_projectionZoom_desc is zero in retail until
// 0074fd30 enables it; nothing in the front end does).
// ============================================================================

internal static partial class Lui
{
    /// <summary>The sink the LUI front end writes its commands to (the retail s_cmdList). Set by the host before
    /// a frame; null makes every command a loud error.</summary>
    public static ILuiRenderSink? RenderSink;

    static ILuiRenderSink Sink => RenderSink ?? throw new InvalidOperationException("Lui.RenderSink is not set");

    // =========================================================================================================
    // r_ui3d.obj: g_ui3dStack (t6mp 0360ced0: int stack[2], int size)
    // =========================================================================================================

    /// <summary>g_ui3dStack.stack (t6mp 0360ced0).</summary>
    public static readonly int[] g_ui3dStack_stack = new int[2];

    /// <summary>g_ui3dStack.size (t6mp 0360ced8).</summary>
    public static int g_ui3dStack_size;

    // t6mp 007385b0: R_UI3DStack_Push (push while fewer than 2 entries).
    public static void R_UI3DStack_Push(int window)
    {
        if (g_ui3dStack_size < 2)
        {
            g_ui3dStack_stack[g_ui3dStack_size] = window;
            g_ui3dStack_size = g_ui3dStack_size + 1;
        }
    }

    // t6mp 007385d0: R_UI3DStack_Pop (unconditional decrement).
    public static void R_UI3DStack_Pop() => g_ui3dStack_size = g_ui3dStack_size - 1;

    // t6mp 007385e0: R_UI3DStack_Top (the top entry, -1 when empty).
    public static int R_UI3DStack_Top() => g_ui3dStack_size != 0 ? g_ui3dStack_stack[g_ui3dStack_size - 1] : -1;

    // The header byte R_GetCommandBuffer (0070fa70) stores: (top | 0x80) inside a UI3D window, else 0; the command is
    // counted in its window (R_CountUi3dCommand, LuiUi3d.cs).
    static byte R_CmdUi3dByte(int renderCmd)
    {
        R_CountUi3dCommand(renderCmd);
        if (g_ui3dStack_size == 0)
            return 0;
        int top = g_ui3dStack_stack[g_ui3dStack_size - 1];
        return top < 0 ? (byte)0 : (byte)(top | 0x80);
    }

    // =========================================================================================================
    // The R_AddCmd* wrappers (r_rendercmds.obj)
    // =========================================================================================================

    // t6mp 00711710: R_AddCmdSetScissorValues (id 8, 0x18 bytes).
    public static void R_AddCmdSetScissorValues(bool enabled, int x, int y, int w, int h) =>
        Sink.SetScissorValues(R_CmdUi3dByte(8), enabled, x, y, w, h);

    // t6mp 007116e0: R_AddCmdSetViewportValues (id 7, 0x14 bytes).
    public static void R_AddCmdSetViewportValues(int x, int y, int w, int h) =>
        Sink.SetViewportValues(R_CmdUi3dByte(7), x, y, w, h);

    // t6mp 00711c60: R_AddCmdClearScreen (id 5, 0x1c bytes).
    public static void R_AddCmdClearScreen(int whichToClear, Vector4 color, float depth, byte stencil) =>
        Sink.ClearScreen(R_CmdUi3dByte(5), whichToClear, color, depth, stencil);

    // t6mp 00711f80: R_AddCmdProjectionSet2D (id 0x1e, 8 bytes).
    public static void R_AddCmdProjectionSet2D() => Sink.ProjectionSet2D(R_CmdUi3dByte(0x1e));

    // t6mp 007116a0: R_AddCmdBeginView (id 6, 0x1c bytes: the scene def copied, the view parms pointer).
    public static void R_AddCmdBeginView(LuiSceneDef sceneDef, LuiViewParms viewParms) =>
        Sink.BeginView(R_CmdUi3dByte(6), sceneDef, viewParms.Clone());

    // t6mp 00711660: R_AddCmdSetCustomConstant (id 1, 0x18 bytes).
    public static void R_AddCmdSetCustomConstant(uint type, Vector4 vec) =>
        Sink.SetCustomConstant(R_CmdUi3dByte(1), type, vec);

    // t6mp 00712030: R_AddCmdSetShaderConstantSet (id 0x20, 0x7c bytes; R_CopyShaderConstantSet 00737d70 copies
    // the used entries).
    public static void R_AddCmdSetShaderConstantSet(ShaderConstantSet scs) =>
        Sink.SetShaderConstantSet(R_CmdUi3dByte(0x20), scs.UsedConstants());

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00711cb0: R_AddCmdDrawUIQuads (id 0x17). Inside a UI3D window (stack top >= 0) only stencil-writing
    // commands (stencil < 0) are dropped; a null material becomes rgp.defaultMaterial (035cf1e8); +0xa is
    // min(|stencil|, 0xff), +0xb bit 0 = stencil < 0.
    // ---------------------------------------------------------------------------------------------------------
    public static void R_AddCmdDrawUIQuads(uint material, short quadCount, ReadOnlySpan<float> xyz,
                                           ReadOnlySpan<float> st, ReadOnlySpan<uint> color, int stencil)
    {
        if (g_ui3dStack_size != 0 && g_ui3dStack_stack[g_ui3dStack_size - 1] >= 0 && stencil < 0)
            return;
        if (material == 0)
            material = RequireAssets().DefaultMaterial;
        int mag = (stencil ^ (stencil >> 31)) - (stencil >> 31);
        if (mag > 0xff)
            mag = 0xff;
        Sink.DrawUIQuads(R_CmdUi3dByte(0x17), material, new LuiUIQuads(quadCount, xyz, st, color), (byte)mag, stencil < 0);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00711da0: R_AddCmdDrawUIQuadsReplaceImage (id 0x18; the reconstruction transcribes it in
    // lui_element_frontend_extra.cpp, the only caller's file). Same UI3D drop, both materials default to
    // rgp.defaultMaterial.
    // ---------------------------------------------------------------------------------------------------------
    public static void R_AddCmdDrawUIQuadsReplaceImage(uint material, uint replacement, short quadCount,
                                                       ReadOnlySpan<float> xyz, ReadOnlySpan<float> st,
                                                       ReadOnlySpan<uint> color, int stencil)
    {
        if (g_ui3dStack_size != 0 && g_ui3dStack_stack[g_ui3dStack_size - 1] >= 0 && stencil < 0)
            return;
        if (material == 0)
            material = RequireAssets().DefaultMaterial;
        if (replacement == 0)
            replacement = RequireAssets().DefaultMaterial;
        int mag = (stencil ^ (stencil >> 31)) - (stencil >> 31);
        if (mag > 0xff)
            mag = 0xff;
        Sink.DrawUIQuadsReplaceImage(R_CmdUi3dByte(0x18), material, replacement,
                                     new LuiUIQuads(quadCount, xyz, st, color), (byte)mag, stencil < 0);
    }

    // =========================================================================================================
    // r_utils / r_shader_constant_set / r_view
    // =========================================================================================================

    // cvtps2dq under the default MXCSR: round to nearest even; NaN and out-of-range give 0x80000000.
    static int Cvtps2dq(float x)
    {
        float r = MathF.Round(x, MidpointRounding.ToEven);
        if (float.IsNaN(r) || r >= 2147483648.0f || r < -2147483648.0f)
            return int.MinValue;
        return (int)r;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006a6390 (thunk 007343d0): R_ConvertColorToBytes. Per lane: cvtps2dq(c * 255 + 0.5 - 0.49999991) back to
    // float, minps 255 then maxps(0, x) (a NaN lane keeps the second operand: 255 then 0), the unsigned conversion
    // of 00639d70 (exact for 0..255), the low byte, in r, g, b, a order. Returns the packed GfxColor.
    // ---------------------------------------------------------------------------------------------------------
    public static uint R_ConvertColorToBytes(float r, float g, float b, float a) =>
        ColorLane(r) | ColorLane(g) << 8 | ColorLane(b) << 16 | ColorLane(a) << 24;

    public static uint R_ConvertColorToBytes(ReadOnlySpan<float> color) =>
        R_ConvertColorToBytes(color[0], color[1], color[2], color[3]);

    static uint ColorLane(float c)
    {
        float x = c * 255.0f;
        x = x + 0.5f;
        x = x - 0.49999991f;
        x = Cvtps2dq(x);
        x = x < 255.0f ? x : 255.0f;          // minps(x, 255): x when x < 255, else 255
        x = 0.0f > x ? 0.0f : x;              // maxps(0, x): 0 when 0 > x, else x
        return (uint)(int)x & 0xff;
    }

    /// <summary>
    /// ShaderConstantSet (r_shader_constant_set.obj: vec4_t value[7], uchar constantSource[7], uchar used). The
    /// constant source of an entry is the scriptable code constant its name selects (R_FindScriptableConstantSource_
    /// ByName); the names are kept, which identify the source one to one.
    /// </summary>
    internal sealed class ShaderConstantSet
    {
        public readonly Vector4[] value = new Vector4[7];
        public readonly string?[] constantSource = new string?[7];
        public byte used;

        internal LuiShaderConstant[] UsedConstants()
        {
            var list = new List<LuiShaderConstant>(7);
            for (int i = 0; i < 7; ++i)
                if ((used & (1 << i)) != 0)
                    list.Add(new LuiShaderConstant(constantSource[i]!, value[i]));
            return [.. list];
        }
    }

    // t6mp 00737d60: R_InitShaderConstantSet (scs->used = 0).
    public static void R_InitShaderConstantSet(ShaderConstantSet scs) => scs.used = 0;

    // R_FindScriptableConstantSource_ByName for the names LUI allocates: "scriptVector0".."scriptVector7" are the
    // scriptable code constants (the element render walk and LUI_RenderBlur only ever pass scriptVector0..5).
    static bool R_FindScriptableConstantSource_ByName(string name) =>
        name.Length == 13 && name.StartsWith("scriptVector", StringComparison.Ordinal) && name[12] is >= '0' and <= '7';

    // engine 008a59a0: R_GetConstantIndex (the used entry with the same source, else -1).
    static int R_GetConstantIndex(ShaderConstantSet scs, string name)
    {
        if (!R_FindScriptableConstantSource_ByName(name))
            return -1;
        for (int i = 0; i < 7; ++i)
            if ((scs.used & (1 << i)) != 0 && scs.constantSource[i] == name)
                return i;
        return -1;
    }

    // engine 008a59e0: R_AllocShaderConstantSet (the existing entry of the source, else the first free slot, marked
    // used when the name is a scriptable constant).
    public static int R_AllocShaderConstantSet(ShaderConstantSet scs, string name)
    {
        int i = R_GetConstantIndex(scs, name);
        if (i >= 0)
            return i;
        for (i = 0; i < 7; ++i)
        {
            if ((scs.used & (1 << i)) == 0)
            {
                if (!R_FindScriptableConstantSource_ByName(name))
                    return i;
                scs.constantSource[i] = name;
                scs.used = (byte)(scs.used | (1 << i));
                return i;
            }
        }
        // All seven slots used: the engine body falls into an assert path (Recorder_GotoTime_f in the recovered
        // listing) and returns -1. LUI never allocates more than six.
        throw new InvalidOperationException("R_AllocShaderConstantSet: the constant set is full (engine 008a5a16)");
    }

    // engine 008a5a60 / 008a5aa0: R_SetShaderConstantSetValue (only into a used entry).
    public static bool R_SetShaderConstantSetValue(ShaderConstantSet scs, int index, Vector4 v)
    {
        if ((uint)index < 7 && (scs.used & (byte)(1 << index)) != 0)
        {
            scs.value[index] = v;
            return true;
        }
        return false;
    }

    // t6mp 00734390: GetCodeConst_GameTimeParam (`mov eax, 0x19; ret`).
    public static ushort GetCodeConst_GameTimeParam() => 0x19;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00731420 (descriptive): the game-time code constant {sin(2 pi f), cos(2 pi f), f, t} of t seconds,
    // f = t - floor(t) with the SSE signed-2^23 floor; x87 fsincos on the single-precision angle (extended
    // precision, rounded to float on the store: the double sin/cos rounded to float).
    // ---------------------------------------------------------------------------------------------------------
    public static Vector4 R_GetGameTimeConstant_desc(float timeSeconds)
    {
        float t = timeSeconds;
        uint signBits = BitConverter.SingleToUInt32Bits(t) & 0x80000000u;
        float sign = BitConverter.UInt32BitsToSingle(signBits);
        float abs = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(t) ^ signBits);
        // magic = (8388608 if |t| < 8388608 else 0) | sign
        uint magicBits = (abs < 8388608.0f ? BitConverter.SingleToUInt32Bits(8388608.0f) : 0u) | signBits;
        float magic = BitConverter.UInt32BitsToSingle(magicBits);
        float r = t + magic;
        r = r - magic;
        // d = (r - t) > sign (cmpnless: true when not(r - t <= sign), i.e. also for NaN)
        float diff = r - t;
        bool d = !(diff <= sign);
        if (d)
            r = r - 1.0f;
        float frac = t - r;
        float angle = frac * 6.28318548f;
        float s = (float)Math.Sin(angle);
        float c = (float)Math.Cos(angle);
        return new Vector4(s, c, frac, timeSeconds);
    }
}
