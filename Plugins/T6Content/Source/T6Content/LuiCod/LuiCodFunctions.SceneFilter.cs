using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The scene filter Engine bindings (the HUD's full-screen post filters: airvehiclehud.lua, the HUD's reset), transcribed
// from the reference's lui_cod_hud_scene_filter_client.cpp and the t6mp disassembly in each banner. They write the
// cgame's generic filter passes (cg +0x8122c ..: [8 filters][4 passes], pass 0 only), which the scene render applies
// as post passes. The Ferrite renderer does not apply them: an enabled filter is reported once.
// ============================================================================
internal static partial class LuiCodFunctions
{
    static bool s_sceneFilterReported;

    // t6mp 0097da50: Engine.DisableSceneFilter([controller], [filter]): 0042efe0(controller); with cgArray the
    // truncated argument 2 (0 when absent, then stored unchecked) in [0, 8): genericFilterPassEnabled[filter][0] = 0.
    [LuiCodFunction(0x0097da50)]
    public static int LUI_CoD_LuaCall_DisableSceneFilter(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null)
            return 0;
        if (lui_t0_arg(L, 2) == 0)
        {
            cg.genericFilterPassEnabled[0] = false;
            return 0;
        }
        int filter = lui_t0_tointeger(L, 2);
        if (filter >= 0 && filter < 8)
            cg.genericFilterPassEnabled[filter * 4] = false;
        return 0;
    }

    // t6mp 0097d980: Engine.EnableSceneFilter([controller], [filter], material): 0042efe0(controller); with cgArray:
    // filter = the truncated argument 2 (0 when absent; >= 8 unsigned returns); argument 3 the material (full userdata:
    // its payload +0x10, light userdata: the pointer, else NULL); with a material pass 0 is enabled with it, target
    // and samplers 0.
    [LuiCodFunction(0x0097d980)]
    public static int LUI_CoD_LuaCall_EnableSceneFilter(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null)
            return 0;
        uint filter = 0;
        if (lui_t0_arg(L, 2) != 0)
        {
            filter = (uint)lui_t0_tointeger(L, 2);
            if (filter >= 8)
                return 0;
        }
        uint arg = lui_t0_arg(L, 3);
        if (arg == 0)
            return 0;
        HksObject o = getobj(arg);
        uint material = (o.t & 0xf) == HKS_TUSERDATA ? o.v + 0x10 : (o.t & 0xf) == HKS_TLIGHTUSERDATA ? o.v : 0;
        if (material == 0)
            return 0;
        int pass = (int)filter * 4;
        cg.genericFilterPassEnabled[pass] = true;
        cg.genericFilterPassMaterial[pass] = material;
        cg.genericFilterPassTarget[pass] = 0;
        cg.genericFilterPassSampler0[pass] = 0;
        cg.genericFilterPassSampler1[pass] = 0;
        if (!s_sceneFilterReported)
        {
            s_sceneFilterReported = true;
            LuiCodSeam.Print("T6 cgame: Engine.EnableSceneFilter enabled a scene filter pass; the Ferrite renderer does not apply the cgame's generic filter passes\n");
        }
        return 0;
    }

    // t6mp 0097dad0: Engine.SetSceneFilterConstant([controller], [filter], [constant], [value]): with cgArray: filter
    // (>= 8 unsigned returns) and constant (>= 16 unsigned returns), both 0 when absent; value 0.0 when absent;
    // genericFilterPassParam[filter][0][constant] = value.
    [LuiCodFunction(0x0097dad0)]
    public static int LUI_CoD_LuaCall_SetSceneFilterConstant(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null)
            return 0;
        uint filter = 0;
        if (lui_t0_arg(L, 2) != 0)
        {
            filter = (uint)lui_t0_tointeger(L, 2);
            if (filter >= 8)
                return 0;
        }
        uint constant = 0;
        if (lui_t0_arg(L, 3) != 0)
        {
            constant = (uint)lui_t0_tointeger(L, 3);
            if (constant >= 16)
                return 0;
        }
        float value = lui_t0_tonumber(L, 4);
        cg.genericFilterPassParam[(int)filter * 4 * 16 + (int)constant] = value;
        return 0;
    }
}
