using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The LUI frame (retail t6mp LUI_CoD.obj / LUI.obj): LUI_CoD_RunFrame, the two LUI_CoD_Render levels, LUI_Render (the
// per-root walk set-up), LUI_RenderBlur and the LUI_CollectGarbage worker command. C# transcription of the
// BlackOps2 reconstruction's modules/lui_pc/lui_frame.cpp (unit S7-RENDER; t6mp addresses in every banner).
//
// The LUI_CoD globals (rootData, isFrontend, 03426374, the GC argument byte) are the LuiCod layer's
// (LuiCodInit.Globals.cs), read at their t6mp addresses in the VM's address space.
// ============================================================================

internal static partial class Lui
{
    /// <summary>t6mp 0327155c: LUI_currentRootUserData_desc (LUI_Render sets it for the walk, then 0).</summary>
    public static uint LUI_currentRootUserData_desc
    {
        get => M.U32(T6_LUI_currentRootUserData_desc);
        set => M.W32(T6_LUI_currentRootUserData_desc, value);
    }

    // t6mp 00c83224 / 00c82fc4: the clear colours (0,0,0,0) and (0,0,0,1).
    static readonly Vector4 s_clearTransparent = new(0.0f, 0.0f, 0.0f, 0.0f);
    static readonly Vector4 s_clearBlack = new(0.0f, 0.0f, 0.0f, 1.0f);

    // t6mp 00c82530: the identity MatrixIdentity44 (0043d6b0) copies.
    static readonly float[] s_identity44 = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

    // =========================================================================================================
    // Dvars LUI part 2 reads
    // =========================================================================================================

    /// <summary>The dvar <paramref name="name"/> of the current dvar system; a loud trap when it is not registered
    /// (retail's dvar_t pointer is set at boot by its owner, so a NULL here is a missing registration).</summary>
    static Dvar LuiDvar(ReadOnlySpan<byte> name) =>
        Dvars.Current.Dvar_FindVar(name) ??
        throw new HksTrapException(0x0042d410, $"dvar {System.Text.Encoding.Latin1.GetString(name)} is not registered");

    static bool LuiDvarBool(ReadOnlySpan<byte> name) => Dvars.Dvar_GetBool(LuiDvar(name));

    /// <summary>
    /// Registers the engine dvars LUI part 2 reads whose engine owners the port does not have yet, with their retail
    /// registrations (read from the t6mp image unless noted):
    ///   tu11_luiCompleteAnimationFix BOOL true, 0x20000 (t6mp 0088bc4e, Com_InitDvars);
    ///   loc_warnings BOOL false, 0 (t6mp 006fa851, SEH_InitLanguage);
    ///   ui_safearea BOOL false, 0 (t6mp 006b8d62, ScrPlace_Init; lui_element_frontend_extra.cpp:645);
    ///   r_znear FLOAT 4.0 [1.0, 10000.0], 0x5080 (t6mp 007186da, R_RegisterDvars: 00d2b5c4 / 00d2b368 / 00d2b354,
    ///     flags 0x5000 | 0x80 for a multiplayer renderer).
    /// A dvar that is already registered is left as it is.
    /// </summary>
    public static void LUI_RegisterPart2EngineDvars(Dvars dvars)
    {
        if (dvars.Dvar_FindVar("tu11_luiCompleteAnimationFix"u8) == null)
            dvars.Dvar_RegisterBool("tu11_luiCompleteAnimationFix"u8, true, 0x20000, "");
        if (dvars.Dvar_FindVar("loc_warnings"u8) == null)
            dvars.Dvar_RegisterBool("loc_warnings"u8, false, 0, "Enable localization warnings");
        if (dvars.Dvar_FindVar("ui_safearea"u8) == null)
            dvars.Dvar_RegisterBool("ui_safearea"u8, false, 0, "");
        if (dvars.Dvar_FindVar("r_znear"u8) == null)
            dvars.Dvar_RegisterFloat("r_znear"u8, 4.0f, 1.0f, 10000.0f, 0x5080,
                "Things closer than this aren't drawn.  Reducing this increases z-fighting in the distance.");
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0071c8e0: R_GetDefaultNearClip (disassembled from the t6mp image): v = Dvar_GetFloat(r_znear) (005be6f0);
    // m = v - 4 < 0 ? v : 4 (x87 compare); 1 - v >= 0 ? 1 : m.
    // ---------------------------------------------------------------------------------------------------------
    internal static float R_GetDefaultNearClip() => R_GetDefaultNearClip(Dvars.Current);

    /// <summary>R_GetDefaultNearClip over <paramref name="dvars"/> (the client's dvar system outside a LUI frame).</summary>
    internal static float R_GetDefaultNearClip(Dvars dvars)
    {
        float v = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_znear"u8) ??
            throw new HksTrapException(0x0042d410, "dvar r_znear is not registered"));
        float m = v - 4.0f < 0.0f ? v : 4.0f;
        return 1.0f - v >= 0.0f ? 1.0f : m;
    }

    // t6mp 0071c950: the depth-hack near clip of the LUI views (fld 00d2b5c8 = 0.1f).
    static float LUI_R_GetDepthHackNearClip_desc() => 0.1f;

    // =========================================================================================================
    // LUI_Render and the blur overlay (LUI.obj)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00969870: LUI::LUI_RenderBlur (root element in ESI, root user data in EDI). The blur fades over 250 ms
    // from RootUserData +0xa0 (the fade start; cleared when the fade completes), in when +0x9c is set, out
    // otherwise: scriptVector0 = (f, 0.5, 0, 0) as a shader constant set, R_UI3D_SetBlurRadius(f * 2.99), the
    // "ui_blur" material (sharedUiInfo.assets.blur, t6mp 0295937c, registered by UI_Project_AssetCache at 004f632b)
    // over the root rectangle, and the root's cache marked dirty.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_RenderBlur(uint root, uint rootData, uint L)
    {
        float t = (float)(Sys_Milliseconds() - I(rootData, HL.RootUserData.rawa0)) * 0.004f;
        float f = t - 1.0f >= 0.0f ? 1.0f : t;
        float value;
        if (-t >= 0.0f)
        {
            value = 0.0f;
        }
        else
        {
            value = f;
            if (f == 1.0f)
                SetI(rootData, HL.RootUserData.rawa0, 0);
        }
        if (I(rootData, HL.RootUserData.raw9c) == 0)
            value = 1.0f - value;
        var scs = new ShaderConstantSet();
        R_InitShaderConstantSet(scs);
        int idx = R_AllocShaderConstantSet(scs, "scriptVector0");
        R_SetShaderConstantSetValue(scs, idx, new Vector4(value, 0.5f, 0.0f, 0.0f));
        R_AddCmdSetShaderConstantSet(scs);
        R_UI3D_SetBlurRadius(value * 2.99f);
        LUI_DrawRectangle_desc(root, F(root, HL.LUIElement.left), F(root, HL.LUIElement.top), F(root, HL.LUIElement.right),
                               F(root, HL.LUIElement.bottom), 1.0f, 1.0f, 1.0f, 1.0f,
                               LUI_Material_RegisterHandle_desc("ui_blur"u8), L);
        LUI_Interface_MarkCacheDirty(root, L);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0054bf10: LUI::LUI_Render (LocalClientNum_t, char const *, lua_State *). Resets the stencil stack (serial
    // 1, depth 0, level 0's serial 1) and the transform stack (depth 0, identity), records the root's user data for
    // the walk, leaves {root = <root element userdata>} on the stack during it, and walks the root element with
    // alpha 1. With a blur active on the root (RootUserData +0x9c / +0xa0) the blur overlay is drawn first (or, with
    // lui_disable_blur, the blur radius is zeroed), and the walk runs inside UI3D window 0 (popped after unless the
    // walk already did).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_Render(int localClientNum, ReadOnlySpan<byte> rootName, uint L)
    {
        uint rootData = LUI_GetRootUserData(L, rootName);
        LUI_stencilSerial = 1;
        LUI_stencilDepth = 0;
        SetI(LUI_stencilRect(0), HL.LUIStencilRect.serial, 1);
        LUI_matrixDepth = 0;
        LUI_currentRootUserData_desc = rootData;
        LUI_Matrix_LoadIdentity(Mat(LUI_matrixStack(0)));
        uint root = LUI_GetRootElement(L, rootName);
        LUI_PushRootScratchTable(root, L);
        if (I(rootData, HL.RootUserData.raw9c) == 0 && I(rootData, HL.RootUserData.rawa0) == 0)
        {
            LUIElement_Render(localClientNum, root, root, rootData, L, 1.0f);
            L_settop(L, L_top(L) - 8);
            LUI_currentRootUserData_desc = 0;
            return;
        }
        if (!Dvars.Dvar_GetBool(Dvars.Current.lui_disable_blur))
            LUI_RenderBlur(root, rootData, L);
        else
            R_UI3D_SetBlurRadius(0.0f);
        int size = g_ui3dStack_size;
        R_UI3DStack_Push(0);
        LUIElement_Render(localClientNum, root, root, rootData, L, 1.0f);
        if (g_ui3dStack_size != size)
            R_UI3DStack_Pop();
        L_settop(L, L_top(L) - 8);
        LUI_currentRootUserData_desc = 0;
    }

    // =========================================================================================================
    // LUI_CoD_Render (LUI_CoD.obj)
    // =========================================================================================================

    // engine MatrixTranspose44 (t6mp 004fbc30).
    static void MatrixTranspose44(ReadOnlySpan<float> m, Span<float> o)
    {
        for (int r = 0; r < 4; ++r)
            for (int c = 0; c < 4; ++c)
                o[r * 4 + c] = m[c * 4 + r];
    }

    // engine com_math MatrixMultiply44 (t6mp 006b8250, the SSE build of 006f6b60: out[i][j] = sum_k a[i][k] b[k][j],
    // accumulated in k order).
    static void MatrixMultiply44(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> o)
    {
        Span<float> t = stackalloc float[16];
        for (int i = 0; i < 4; ++i)
            for (int j = 0; j < 4; ++j)
                t[i * 4 + j] = a[i * 4 + 0] * b[0 * 4 + j] + a[i * 4 + 1] * b[1 * 4 + j] + a[i * 4 + 2] * b[2 * 4 + j] +
                               a[i * 4 + 3] * b[3 * 4 + j];
        t.CopyTo(o);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00727310 -> 007270f0: R_SetupViewProjectionMatrices(viewParms, applyZoom). The projection-zoom block reads
    // r_projectionZoom_desc (0360cd8c..), zero in retail until 0074fd30 enables it (nothing on the LUI path does):
    // not taken. Then viewProjection = view * projection and its inverse (MatrixInverse44 00605b20).
    // ---------------------------------------------------------------------------------------------------------
    static void R_SetupViewProjectionMatrices(LuiViewParms viewParms)
    {
        MatrixMultiply44(viewParms.ViewMatrix, viewParms.ProjectionMatrix, viewParms.ViewProjectionMatrix);
        // MatrixInverse44 (t6mp 00605b20, the SSE build of com_math 006f6e00): the reference names the engine body;
        // the LUI_Matrix_Invert transcription (006c4810) is a different function. Until 00605b20 is transcribed the
        // inverse is computed with LUI_Matrix_Invert's cofactor formula (identical in exact arithmetic; the last
        // float bit may differ). OPEN ITEM: nothing on the LUI path reads inverseViewProjection back.
        LUI_Matrix_Invert(viewParms.ViewProjectionMatrix, viewParms.InverseViewProjectionMatrix);
    }

    /// <summary>frontEndDataOut-&gt;viewParms[index] of the LUI root views (index 8 full root, 7 controller root).</summary>
    static readonly Dictionary<int, LuiViewParms> s_viewParms = [];

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096e610: LUI::LUI_CoD_Render(LocalClientNum_t, RootData *) (C name LUI_CoD_RenderRoot; checked against the
    // t6mp disassembly). Sets up the root's view (frontEndDataOut->viewParms[root +0x80]: identity view, the root's
    // projection and inverse transposed in, near clips, the view projection, then viewProjection := projection),
    // clears to transparent, begins the view with the game-time constant (time = root +0x84 ms * 0.001), repeats the
    // view set-up for each of the 6 UI3D windows (clearing each on the frontend), walks the root under the LUI
    // critical section, and sets the 2D projection for the main view and each window.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_RenderRoot(int localClientNum, uint rootData)
    {
        var mem = M;
        int index = mem.I32(rootData + LuiCod.LuiCod.RootData_viewParmsIndex);
        if (!s_viewParms.TryGetValue(index, out var viewParms))
            s_viewParms[index] = viewParms = new LuiViewParms { Index = index };
        s_identity44.CopyTo(viewParms.ViewMatrix, 0);
        viewParms.ZNear = R_GetDefaultNearClip();
        viewParms.DepthHackNearClip = LUI_R_GetDepthHackNearClip_desc();
        MatrixTranspose44(Mat(rootData + LuiCod.LuiCod.RootData_projection), viewParms.ProjectionMatrix);
        MatrixTranspose44(Mat(rootData + LuiCod.LuiCod.RootData_inverseProjection), viewParms.InverseViewProjectionMatrix);
        R_SetupViewProjectionMatrices(viewParms);
        LUI_Matrix_Copy(viewParms.ProjectionMatrix, viewParms.ViewProjectionMatrix);
        R_AddCmdClearScreen(2, s_clearTransparent, 0.0f, 0);
        var gameTime = R_GetGameTimeConstant_desc((float)mem.I32(rootData + LuiCod.LuiCod.RootData_lastRealTime) * 0.001f);
        var sceneDef = RequireRenderHost().SceneDef;
        R_AddCmdBeginView(sceneDef, viewParms);
        R_AddCmdSetCustomConstant(GetCodeConst_GameTimeParam(), gameTime);
        for (int i = 0; i < 6; ++i)
        {
            R_UI3DStack_Push(i);
            if (LuiCod.LuiCod.LUI_CoD_isFrontend_desc)
                R_AddCmdClearScreen(2, s_clearTransparent, 0.0f, 0);
            R_AddCmdBeginView(sceneDef, viewParms);
            R_AddCmdSetCustomConstant(GetCodeConst_GameTimeParam(), gameTime);
            R_UI3DStack_Pop();
        }
        Sys_EnterCriticalSection(CRITSECT_LUI);
        try
        {
            LUI_Render(localClientNum, CStr(rootData + LuiCod.LuiCod.RootData_name), LUI_luaVM);
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_LUI);
        }
        R_AddCmdProjectionSet2D();
        for (int i = 0; i < 6; ++i)
        {
            R_UI3DStack_Push(i);
            R_AddCmdProjectionSet2D();
            R_UI3DStack_Pop();
        }
    }

    // t6mp 007ee5d0 (descriptive; SCR_DrawScreenField's clear for every state but CA_ACTIVE, the client's
    // R_AddCmdClearScreenInternal(&colorBlack)): R_AddCmdClearScreen(4, &colorBlack 00c82fc4, 0, 0) under the
    // command-list bracket.
    public static void SCR_ClearScreenBlack_desc() => R_AddCmdClearScreen(4, s_clearBlack, 0.0f, 0);

    // t6mp 005c09c0: CL_AllLocalClientsDisconnected (the loop over clientUIActives' single PC entry testing flags & 1
    // and connectionState >= 4).
    static bool LUI_CL_AllLocalClientsDisconnected()
    {
        var e = LuiCodEngine.Current;
        if ((e.clientUIActiveFlags & 1) != 0 && RequireRenderHost().ClientConnectionState >= 4)
            return false;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006dad60: LUI::LUI_CoD_Render(LocalClientNum_t). Needs a LUI state. Frontend: the full root; in game: the
    // controller's root. An inactive root draws nothing; in game with every local client disconnected the screen is
    // cleared to black instead. Otherwise the root is rendered, and in game, for the controller in 03426374, the full
    // root is rendered over the whole display followed by the viewport of the scene (cgsArray->sceneViewport*
    // scaled by the display size) and the 2D projection.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_Render(int localClientNum)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiRender);
        if (LUI_luaVM == 0)
            return;
        var engine = LuiCodEngine.Current;
        int controller = engine.clientGameStates[localClientNum].controllerIndex;
        bool frontend = LuiCod.LuiCod.LUI_CoD_isFrontend_desc;
        uint rootData = frontend ? LuiCod.LuiCod.LUI_CoD_rootData(0) : LuiCod.LuiCod.LUI_CoD_rootData(1 + controller);
        if (M.U8(rootData + LuiCod.LuiCod.RootData_active) == 0)
            return;
        if (!frontend && LUI_CL_AllLocalClientsDisconnected())
        {
            R_AddCmdClearScreen(4, s_clearBlack, 0.0f, 0);
            return;
        }
        LUI_CoD_RenderRoot(localClientNum, rootData);
        if (!frontend && LuiCod.LuiCod.LUI_CoD_dword_03426374 == controller)
        {
            R_AddCmdSetViewportValues(0, 0, (int)engine.displayWidth, (int)engine.displayHeight);
            LUI_CoD_RenderRoot(localClientNum, LuiCod.LuiCod.LUI_CoD_rootData(0));
            float[]? vp = engine.sceneViewport;
            if (vp == null)
                throw new HksTrapException(0x006dad60, "in-game LUI_CoD_Render with no cgsArray (retail dereferences it)");
            if (vp[2] > 0.0f && vp[3] > 0.0f)
            {
                float displayHeight = (float)engine.displayHeight;
                float displayWidth = (float)engine.displayWidth;
                R_AddCmdSetViewportValues(LUI_Cvttss2si(vp[0] * displayWidth), LUI_Cvttss2si(vp[1] * displayHeight),
                                          LUI_Cvttss2si(displayWidth * vp[2]), LUI_Cvttss2si(displayHeight * vp[3]));
                R_AddCmdProjectionSet2D();
            }
        }
    }

    // =========================================================================================================
    // Garbage collection worker and the frame
    // =========================================================================================================

    // t6mp 006adfb0: LUI::LUI_PostGC (called after lua_gc in the collect callback): zeroes LUI_eventCount.
    public static void LUI_PostGC() => LUI_eventCount = 0;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00610300: LUI::LUI_CollectGarbageCallback. The byte LUI_CoD_RunFrame passed (the batch's inline parameter
    // data, captured when the command was queued); under the LUI critical section a set byte runs one incremental GC
    // step (lua_gc(L, 5, 0)) and LUI_PostGC. Retail takes the section with Sys_TryEnterCriticalSection (005c48f0)
    // and returns 1 (the job system runs it again) while it is busy; entering it blocking is the same outcome (the
    // step runs once the section is free, never inside it).
    // ---------------------------------------------------------------------------------------------------------
    static void LUI_CollectGarbageCallback(byte data)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiHksCollectGarbage);
        Sys_EnterCriticalSection(CRITSECT_LUI);
        try
        {
            if (LUI_luaVM != 0 && data != 0)
            {
                hks_lua_gc(LUI_luaVM, 5, 0);
                LUI_PostGC();
            }
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_LUI);
        }
    }

    // The jq batch of LUI_CollectGarbageModule / WorkerCmd (t6mp 01050860 / 010508a0 / 01050870): the byte is copied
    // into the batch when queued (dataSize 1).
    static void LUI_QueueCollectGarbage(byte data) =>
        RequireRenderHost().QueueWorker(() => LUI_CollectGarbageCallback(data));

    // t6mp 005bd5a0 (descriptive; SCR_DrawScreenField's connecting arm): the same LUI_CollectGarbage worker command
    // LUI_CoD_RunFrame queues, then the argument byte 034263dc set to 1.
    public static void LUI_CoD_QueueCollectGarbage_desc()
    {
        LUI_QueueCollectGarbage(M.U8(LuiCod.LuiCod.T6_LUI_CoD_gcArgument));
        M.W8(LuiCod.LuiCod.T6_LUI_CoD_gcArgument, 1);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004f58c0: LUI::LUI_CoD_RunFrame. On the main thread: a PC-only lazy LUI_CoD_Init(true) while LUI is down
    // and the extra frontend memory (03426554) is allocated, then LUI_CoD_Layout, LUI_CoD_Render and a
    // LUI_CollectGarbage worker command (argument: the byte 034263dc, set to 1 after queueing). Off the main thread
    // the same without the lazy init, only when the LUI critical section is free.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_RunFrame(int localClientNum)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiRunFrame);
        if (!RequireRenderHost().Sys_IsMainThread())
            // The off-main-thread arm runs the frame only when Sys_TryEnterCriticalSection(0x28) succeeds; the port's
            // critical sections (Lui.Sys_EnterCriticalSection) have no try-enter yet: a loud trap until a host runs
            // LUI off the main thread.
            throw new HksTrapException(0x004f58c0, "LUI_CoD_RunFrame off the main thread (Sys_TryEnterCriticalSection)");
        if (LUI_initialized == 0 && M.U32(LuiCod.LuiCod.T6_g_luiExtraMemory) != 0)
            LuiCod.LuiCod.LUI_CoD_Init(true);
        LUI_CoD_Layout(localClientNum);
        LUI_CoD_Render(localClientNum);
        LUI_CoD_QueueCollectGarbage_desc();
    }
}
