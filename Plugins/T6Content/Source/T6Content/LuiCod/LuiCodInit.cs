using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// LUI_CoD_Init (t6mp 006bbf80) and the small client helpers it calls that no other unit owns (unit S8-REG), 1:1 from
// the BlackOps2 reconstruction's lui_cod_pc/lui_cod_init.cpp. The LUI_CoD globals it initialises are
// LuiCodInit.Globals.cs; LUI_Init (005501e0), LUI_LoadLuaFile (004406d0), LUI_AddMenu (0050d4f0), LUI_CreateRoot
// (006aa8f0) and LUI_Matrix_Invert (006c4810) are LUI core's.
//
// The engine calls go through the seams every LUI_CoD file shares: Lui.Assets (Material_RegisterHandle, the font),
// Lui.Engine (G_ExitAfterConnectPaths), Lui.RenderHost (clientUIActives[0].connectionState), LuiCodEngine (vidConfig,
// clientUIActives[0].flags, SEH_GetCurrentLanguage, key catchers), Dvars (r_fontResolution) and LuiCodHostServices
// (DB_IsZoneTypeLoaded) -- see LuiCodHost.
// ============================================================================
internal static partial class LuiCod
{
    /// <summary>DB_IsZoneTypeLoaded(zoneFlags) (t6mp 0065be00): the host's XAsset database.</summary>
    public static Func<uint, bool>? DB_IsZoneTypeLoaded;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00734000: Material_RegisterHandle (validated in the reference: `if (!*name) return rgp.defaultMaterial
    // (035cf1e8); tail-jump 00733fd0` = DB_FindXAssetHeader(ASSET_TYPE_MATERIAL, name, 1, -1)). The imageTrack /
    // errorIfMissing / waitTime arguments (3, 1, -1) are not read.
    // ---------------------------------------------------------------------------------------------------------------
    static uint lui_cod_Material_RegisterHandle(ReadOnlySpan<byte> name)
    {
        var assets = Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is not set");
        if (name.IsEmpty)
            return assets.DefaultMaterial;
        return assets.FindMaterial(name);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00734790: R_GetFontPathFromName ("fonts/%d/%s" with r_fontResolution, T6UiAssets.FontPathFromName), then
    // 004660f0 R_RegisterFont = DB_FindXAssetHeader(ASSET_TYPE_FONT, path, 1, -1).
    // ---------------------------------------------------------------------------------------------------------------
    static uint lui_cod_R_RegisterFont(string fontName)
    {
        var assets = Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is not set");
        int resolution = Dvars.Dvar_GetInt(Dvars.Current.r_fontResolution);
        return assets.FindFont(System.Text.Encoding.Latin1.GetBytes(Ui.T6UiAssets.FontPathFromName(fontName, resolution)));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005c09c0: CL_AllLocalClientsDisconnected (validated by role in the reference: the loop over clientUIActives'
    // single PC entry, testing flags & 1 and connectionState (+8) >= 4; its first two calls are a COMDAT-folded
    // `xor eax,eax; ret`, so the loop always runs).
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool lui_cod_CL_AllLocalClientsDisconnected()
    {
        var e = LuiCodEngine.Current;
        var host = Lui.Lui.RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set");
        if ((e.clientUIActiveFlags & 1) != 0 && host.ClientConnectionState >= 4)
            return false;
        return true;
    }

    // t6mp 005630f0: CL_LocalClient_IsActive (returns clientUIActives[lcn].flags & 1; PC has one entry).
    static bool lui_cod_CL_LocalClient_IsActive(int localClientNum)
    {
        _ = localClientNum;
        return (LuiCodEngine.Current.clientUIActiveFlags & 1) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006387e0 (descriptive): the LUI root projection. memset(m, 0, 0x40); q = far / (far - near);
    // m[0] = 1 / tanX; m[5] = 1 / tanY; m[10] = q; m[11] = 1; m[14] = -(q * near).
    // ---------------------------------------------------------------------------------------------------------------
    static void lui_cod_projection_006387e0(float tanHalfFovX, float tanHalfFovY, float znear, float zfar, Span<float> m)
    {
        m[..16].Clear();
        zfar = zfar / (zfar - znear);
        m[0] = 1.0f / tanHalfFovX;
        m[10] = zfar;
        m[5] = 1.0f / tanHalfFovY;
        m[11] = 1.0f;
        m[14] = -(zfar * znear);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0096e350: LUI_CoD_CreateRoot (prototype ?LUI_CoD_CreateRoot@@, validated: sets the root active, builds its
    // projection and LUI_CreateRoot(root + 0x8c, ...)). Root arrives in ESI.
    //   tanX = (w - x) / (h - y) * (vidConfig.aspectRatioWindow * 0.26602155)
    //   projection(tanX, 0.26602155 (00c8e004), 2.0 (00d30a00), 100.0 (00c1112c)), stored transposed at root+0;
    //   LUI_CreateRoot(root->name, x, y, w, h, root->projection, LUI::luaVM); inverse at root+0x40 (006c4810).
    // LUI core's LUI_CreateRoot takes the caller's 16 floats as an array and writes them back (LUI_Resize); the
    // written-back matrix is stored to root+0 before the inverse is taken, as retail's in-place pointer would be.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUI_CoD_CreateRoot(uint root, float x, float y, float w, float h, bool create = true)
    {
        var m = Mem;
        Span<float> proj = stackalloc float[16];
        float tanX = (w - x) / (h - y);
        m.W8(root + RootData_active, 1);
        tanX = tanX * (LuiCodEngine.Current.aspectRatioWindow * 0.26602155f);
        lui_cod_projection_006387e0(tanX, 0.26602155f, 2.0f, 100.0f, proj);
        var projection = Lui.Lui.Mat(root + RootData_projection);
        for (int r = 0; r < 4; ++r)
            for (int c = 0; c < 4; ++c)
                projection[r * 4 + c] = proj[c * 4 + r];
        float[] matrix = projection.ToArray();
        if (create)
            Lui.Lui.LUI_CreateRoot(Lui.Lui.CStr(root + RootData_name), x, y, w, h, matrix, Lui.Lui.LUI_luaVM);
        else
            Lui.Lui.LUI_Resize(Lui.Lui.CStr(root + RootData_name), x, y, w, h, matrix, Lui.Lui.LUI_luaVM);
        matrix.CopyTo(Lui.Lui.Mat(root + RootData_projection));
        Lui.Lui.LUI_Matrix_Invert(Lui.Lui.Mat(root + RootData_projection), Lui.Lui.Mat(root + RootData_inverseProjection));
    }

    // NOT RETAIL (port decision): the display size changed under a running LUI (the host window was resized or its video
    // mode applied). Retail rebuilds its UI on vid_restart; here the existing roots are re-bounded in place to
    // displayHeight x (displayHeight * aspectRatioWindow), the same bounds LUI_CoD_Init gave them, without creating them again.
    internal static void LUI_CoD_ResizeRoots(LuiCodEngine engine)
    {
        float height = engine.displayHeight;
        float width = (float)((double)height * (double)engine.aspectRatioWindow);
        for (int i = 0; i < 2; ++i)
            if (LUI_CoD_rootActive(i))
                LUI_CoD_CreateRoot(LUI_CoD_rootData(i), 0.0f, 0.0f, width, height, create: false);
    }

    // I_strncpyz(dest, src, 0x20) into a RootData name.
    static void lui_cod_SetRootName(uint root, ReadOnlySpan<byte> name)
    {
        var m = Mem;
        int n = Math.Min(name.Length, 0x1f);
        m.Fill(root + RootData_name, 0, 0x20);
        m.Write(root + RootData_name, name[..n]);
    }

    // The inlined LUI_CoD_Shutdown sequence on LUI_CoD_Init's two failure paths (006bc10a / 006bc15e): Enter(0x28),
    // LUI_Shutdown, clear three fields, 005ca540, Leave(0x28), then the function's own Leave(0x28).
    static void lui_cod_init_fail_shutdown() => LUI_CoD_Shutdown();

    // ===========================================================================
    // t6mp 006bbf80: LUI_CoD_Init (retail name: prototype ?LUI_CoD_Init@LUI@@YAX_N@Z, validated call for call; the PC
    // differences are: critical section 0x28, one controller root instead of four, no view-params scale on the
    // controller root, the 00499410 key-catcher clear, zone flag 0x8000000, G_ExitAfterConnectPaths before the
    // menus, and the frontend menu goes on Com_ControllerIndexes_GetPrimary()'s root). The reference's BO2_NOT_RETAIL
    // injected "CREATE GAME" button is not part of the port.
    // ===========================================================================
    public static void LUI_CoD_Init(bool frontend)
    {
        LUI_CoD_MapGlobals(Mem);
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            LUI_CoD_Init_Body(frontend);
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    static void LUI_CoD_Init_Body(bool frontend)
    {
        var m = Mem;
        var engine = LuiCodEngine.Current;
        LUI_CoD_isFrontend_desc = false;
        if (frontend)
        {
            bool disconnected = lui_cod_CL_AllLocalClientsDisconnected();
            LUI_CoD_isFrontend_desc = true;
            if (!disconnected)
                LUI_CoD_isFrontend_desc = false;
        }
        LUI_CoD_whiteMaterial_desc = lui_cod_Material_RegisterHandle("white"u8);
        // SEH_GetCurrentLanguage: 0xb / 0xd use normalFont.
        string fontName = engine.currentLanguage == 0xb || engine.currentLanguage == 0xd ? "normalFont" : "smallFont";
        LUI_CoD_defaultFont_desc = lui_cod_R_RegisterFont(fontName);
        m.Fill(LUI_CoD_rootData(1), 0, (int)RootData_Size);
        m.Fill(LUI_CoD_rootData(0), 0, (int)RootData_Size);
        m.Fill(T6_LUI_CoD_block_034263b8, 0, 0x25);
        Lui.Lui.LUI_Init(LUI_alloc_Address, LUI_NeedMoreMemory_Address, 0);
        hks_createtable(Lui.Lui.LUI_luaVM, 0, 0);
        hks_setfield(Lui.Lui.LUI_luaVM, HKS_GLOBALSINDEX, "Engine"u8);
        LUI_CoD_RegisterFunctions();
        hks_luaL_newmetatable(Lui.Lui.LUI_luaVM, LUI_CoD_quadCacheMetatableName);
        hks_pushlstring(Lui.Lui.LUI_luaVM, "__gc"u8);
        hks_pushcclosure(Lui.Lui.LUI_luaVM, Lui.Lui.T6_LUI_CoD_LuaCall_QuadCache_GC, 0,
                         "LUI_CoD_LuaCall_QuadCache_GC"u8.ToArray(), 0);
        {
            uint L = Lui.Lui.LUI_luaVM;
            uint top = L_top(L);
            hks_settable(L, top - 24, top - 16, top - 8);
            L_settop(L, L_top(L) - 16);
            L_settop(Lui.Lui.LUI_luaVM, L_top(Lui.Lui.LUI_luaVM) - 8);
        }
        var isZoneTypeLoaded = DB_IsZoneTypeLoaded ?? throw new InvalidOperationException("LuiCod.DB_IsZoneTypeLoaded is not set");
        if (LUI_CoD_isFrontend_desc && !isZoneTypeLoaded(0x8000000))
        {
            lui_cod_init_fail_shutdown();
            return;
        }
        if (Lui.Lui.LUI_LoadLuaFile("T6.CoDRoot"u8, Lui.Lui.LUI_luaVM) == 0)
        {
            lui_cod_init_fail_shutdown();
            return;
        }
        lui_cod_SetRootName(LUI_CoD_rootData(0), "UIRootFull"u8);
        float height = engine.displayHeight;
        float width = (float)((double)height * (double)engine.aspectRatioWindow);
        LUI_CoD_CreateRoot(LUI_CoD_rootData(0), 0.0f, 0.0f, width, height);
        m.W32(LUI_CoD_rootData(0) + RootData_viewParmsIndex, 8);
        lui_cod_SetRootName(LUI_CoD_rootData(1), "UIRoot0"u8);   // Com_sprintf(name, 0x20, "UIRoot%d", 0)
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
        if (lcn != -1 && lui_cod_CL_LocalClient_IsActive(lcn))
        {
            m.W8(LUI_CoD_rootData(1) + RootData_active, 1);
            LUI_CoD_dword_03426374 = 0;
            lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
            m.W8(T6_LUI_CoD_block_034263b8, 0);
            if (!LUI_CoD_isFrontend_desc)
                LuiCodSeam.LUI_CoD_T1Seam_ClearKeyCatchers(lcn, 0xffffffefu);   // 00499410
            height = engine.displayHeight;
            width = (float)((double)height * (double)engine.aspectRatioWindow);
            LUI_CoD_CreateRoot(LUI_CoD_rootData(1), 0.0f, 0.0f, width, height);
            m.W32(LUI_CoD_rootData(1) + RootData_viewParmsIndex, 7);
        }
        var luiEngine = Lui.Lui.Engine ?? throw new InvalidOperationException("Lui.Engine is not set");
        if (luiEngine.G_ExitAfterConnectPaths())
            return;
        uint root;
        if (LUI_CoD_isFrontend_desc)
        {
            Lui.Lui.LUI_LoadLuaFile("T6.main"u8, Lui.Lui.LUI_luaVM);
            Lui.Lui.LUI_LoadLuaFile(System.Text.Encoding.Latin1.GetBytes(engine.ModeProfile.NotificationModule), Lui.Lui.LUI_luaVM);
            LuiCodDlcMenu.Install(Lui.Lui.LUI_luaVM);   // NOT RETAIL: the OPTIONS > DLC CONTENT screen (LuiCodDlcMenu.cs)
            int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
            if (LUI_CoD_isFrontend_desc || !LUI_CoD_rootActive(1 + controller))
                root = LUI_CoD_rootName(0);
            else
                root = LUI_CoD_rootName(1 + controller);
            Lui.Lui.LUI_AddMenu(Lui.Lui.CStr(root), "main"u8, -1, Lui.Lui.LUI_luaVM);
        }
        else
        {
            Lui.Lui.LUI_LoadLuaFile("T6.HUD"u8, Lui.Lui.LUI_luaVM);
            Lui.Lui.LUI_LoadLuaFile(System.Text.Encoding.Latin1.GetBytes(engine.ModeProfile.NotificationModule), Lui.Lui.LUI_luaVM);
            lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
            if (lcn == -1 || !lui_cod_CL_LocalClient_IsActive(lcn))
                return;
            if (LUI_CoD_isFrontend_desc || !LUI_CoD_rootActive(1))
                root = LUI_CoD_rootName(0);
            else
                root = LUI_CoD_rootName(1);
            Lui.Lui.LUI_AddMenu(Lui.Lui.CStr(root), "HUD"u8, 0, Lui.Lui.LUI_luaVM);
        }
    }
}
