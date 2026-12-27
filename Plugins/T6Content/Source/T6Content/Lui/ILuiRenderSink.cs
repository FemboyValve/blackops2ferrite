using System.Numerics;

namespace T6.Content.Lui;

// ============================================================================
// The engine-neutral output of the LUI port (T6HksPortContract.md, "Engine seam"). Retail LUI draws through the
// client renderer front end, which writes commands into the frame's command list (s_cmdList) for the render thread;
// the BlackOps2 reconstruction transcribes that front end in modules/r_rendercmds_pc (r_rendercmds_lui.h:27-50).
// This interface is that command list: one method per R_AddCmd* wrapper LUI reaches, with the command's payload as
// retail writes it (id and byte layout in each comment). The front-end state that decides WHAT is written (the UI3D
// window stack, the stencil-writing drop inside UI3D windows, the $default material fallback, the colour packer)
// is transcribed in LuiRenderCmds.cs, so a sink only records or executes commands.
//
// Every command carries the header byte GfxCmdHeader.ui3d that R_GetCommandBuffer (t6mp 0070fa70) stores:
// 0 outside a UI3D window, else (window | 0x80) for the window on top of g_ui3dStack.
//
// Materials are zone Material pointers (the XAsset header address in the zone memory, exactly what LUI stores in
// element +0x00 and what Engine.RegisterMaterial hands to Lua). Quad data is exactly the command payload:
// quadCount * 4 vec3 positions (x, y, 0 in LUI root pixels, already transformed by the LUI menu transform), quadCount
// * 4 vec2 texture coordinates, and one packed GfxColor per quad (bytes r, g, b, a in memory order; the little-endian
// uint is r | g << 8 | b << 16 | a << 24). Corner order per quad: (x0,y0) (x1,y0) (x0,y1) (x1,y1); the back end
// (RB_DrawUIQuadsCmd) draws the triangles (3,0,2) (2,0,1).
// ============================================================================

/// <summary>The payload of one R_AddCmdDrawUIQuads / R_AddCmdDrawUIQuadsReplaceImage command.</summary>
public readonly ref struct LuiUIQuads
{
    /// <summary>+0x08 (id 0x17) / +0x0c (id 0x18): the quad count (a short in retail).</summary>
    public readonly short QuadCount;

    /// <summary>quadCount * 12 floats: four (x, y, z) corners per quad.</summary>
    public readonly ReadOnlySpan<float> Xyz;

    /// <summary>quadCount * 8 floats: four (s, t) corners per quad.</summary>
    public readonly ReadOnlySpan<float> St;

    /// <summary>quadCount packed GfxColors (one per quad).</summary>
    public readonly ReadOnlySpan<uint> Colors;

    public LuiUIQuads(short quadCount, ReadOnlySpan<float> xyz, ReadOnlySpan<float> st, ReadOnlySpan<uint> colors)
    {
        int n = quadCount;
        if (n < 0 || xyz.Length < n * 12 || st.Length < n * 8 || colors.Length < n)
            throw new ArgumentException($"UI quad payload too small for {n} quads");
        QuadCount = quadCount;
        Xyz = xyz[..(n * 12)];
        St = st[..(n * 8)];
        Colors = colors[..n];
    }
}

/// <summary>One entry of a ShaderConstantSet (r_shader_constant_set.obj): the constant's name and its vec4.</summary>
public readonly record struct LuiShaderConstant(string Name, Vector4 Value);

/// <summary>
/// The GfxSceneDef (0x14 bytes) R_AddCmdBeginView copies into the command: the engine's scene.def of the frame.
/// </summary>
public readonly record struct LuiSceneDef(int Time, float FloatTime, Vector3 ViewOffset);

/// <summary>
/// The GfxViewParms record R_AddCmdBeginView points at (frontEndDataOut-&gt;viewParms[index]) as LUI_CoD_Render
/// (t6mp 0096e610) leaves it: matrices row-major as GfxViewParms stores them (vec4_t[4]).
/// </summary>
public sealed class LuiViewParms
{
    /// <summary>The index into frontEndDataOut-&gt;viewParms (RootData +0x80: 8 full root, 7 controller root).</summary>
    public int Index;
    public readonly float[] ViewMatrix = new float[16];
    public readonly float[] ProjectionMatrix = new float[16];
    public readonly float[] ViewProjectionMatrix = new float[16];
    public readonly float[] InverseViewProjectionMatrix = new float[16];
    public float ZNear;
    public float DepthHackNearClip;

    public LuiViewParms Clone()
    {
        var c = new LuiViewParms { Index = Index, ZNear = ZNear, DepthHackNearClip = DepthHackNearClip };
        ViewMatrix.CopyTo(c.ViewMatrix, 0);
        ProjectionMatrix.CopyTo(c.ProjectionMatrix, 0);
        ViewProjectionMatrix.CopyTo(c.ViewProjectionMatrix, 0);
        InverseViewProjectionMatrix.CopyTo(c.InverseViewProjectionMatrix, 0);
        return c;
    }
}

/// <summary>
/// The render commands LUI emits (r_rendercmds_lui.h:27-50, t6mp addresses and command ids in each comment).
/// Implementations record them (<see cref="LuiRenderRecordingSink"/>) or translate them to an engine renderer.
/// </summary>
public interface ILuiRenderSink
{
    /// <summary>R_AddCmdSetCustomConstant (t6mp 00711660, id 1, 0x18 bytes): +4 the code-constant type, +8 the
    /// vector.</summary>
    void SetCustomConstant(byte ui3d, uint type, Vector4 value);

    /// <summary>R_AddCmdClearScreen (t6mp 00711c60, id 5, 0x1c bytes): +4 whichToClear, +5 stencil, +8 depth,
    /// +0xc colour.</summary>
    void ClearScreen(byte ui3d, int whichToClear, Vector4 color, float depth, byte stencil);

    /// <summary>R_AddCmdBeginView (t6mp 007116a0, id 6, 0x1c bytes): +4 the scene def, +0x18 the view parms
    /// (a snapshot here: retail passes the pointer, which nothing rewrites before the render thread reads it).</summary>
    void BeginView(byte ui3d, LuiSceneDef sceneDef, LuiViewParms viewParms);

    /// <summary>R_AddCmdSetViewportValues (t6mp 007116e0, id 7, 0x14 bytes).</summary>
    void SetViewportValues(byte ui3d, int x, int y, int w, int h);

    /// <summary>R_AddCmdSetScissorValues (t6mp 00711710, id 8, 0x18 bytes): +4 enabled, +8.. x, y, w, h (LUI's
    /// LUI_UseStencil passes x0, y0, x1, y1 in the last four slots, as retail does).</summary>
    void SetScissorValues(byte ui3d, bool enabled, int x, int y, int w, int h);

    /// <summary>R_AddCmdDrawUIQuads (t6mp 00711cb0, id 0x17): +4 material, +8 quad count, +0xa
    /// min(|stencil|, 0xff), +0xb bit 0 = stencil &lt; 0 (a stencil-writing command), then the quads.</summary>
    void DrawUIQuads(byte ui3d, uint material, LuiUIQuads quads, byte stencilRef, bool stencilWrite);

    /// <summary>R_AddCmdDrawUIQuadsReplaceImage (t6mp 00711da0, id 0x18): as <see cref="DrawUIQuads"/> plus +8 the
    /// material whose first texture replaces code image 0x1c.</summary>
    void DrawUIQuadsReplaceImage(byte ui3d, uint material, uint replacement, LuiUIQuads quads, byte stencilRef,
                                 bool stencilWrite);

    /// <summary>R_AddCmdProjectionSet2D (t6mp 00711f80, id 0x1e, 8 bytes): projection type 0 at +4.</summary>
    void ProjectionSet2D(byte ui3d);

    /// <summary>R_AddCmdSetShaderConstantSet (t6mp 00712030, id 0x20, 0x7c bytes): the copied constant set.</summary>
    void SetShaderConstantSet(byte ui3d, ReadOnlySpan<LuiShaderConstant> constants);

    /// <summary>R_UI3D_SetBlurRadius (t6mp 00738620): not a command, the store to g_ui3dStatus.blurRadius the
    /// back end reads when it composes the UI3D windows.</summary>
    void SetUI3DBlurRadius(float radius);

    /// <summary>R_UI3D_SetupBackendData (t6mp 007388d0): not a command, SCR_DrawScreenField's last statement; the
    /// frame's UI3D snapshot (frontEndDataOut-&gt;rbUI3D) the render thread composes the UI3D windows from.</summary>
    void SetupUI3DBackend(LuiUI3DBackend backend);

    /// <summary>Invalidates any cached material headers before their defining zones are unloaded.</summary>
    void ForgetMaterials() { }
}

/// <summary>The renderer's ordered resolve before a generic post-filter pass. This is
/// RB_GenericFilterFX backend ownership, separate from retail's LUI command numbers.</summary>
public interface ILuiResolvedSceneSink
{
    void ResolveSceneForGenericFilter();
}
