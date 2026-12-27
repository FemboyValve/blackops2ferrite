using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine bindings of the gametype settings (com_gametypesettings) the lobby's SETUP GAME screens call (EDIT GAME
// RULES, CHANGE GAME MODE), transcribed from the decrypted t6mp image (an address banner above every function).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 0097c9b0: LUI_CoD_LuaCall_SetGametypeSetting (Engine.SetGametypeSetting(name, value)): name =
    // lua_tolstring(arg 1) (006a15c0) or NULL when absent; type = Com_GametypeSettings_GetMemberType(name) (0061dae0);
    // -1: nothing. FLOAT (5) / FIXEDPOINT (6): Com_GametypeSettings_SetFloat(name, tonumber(arg 2) (00438890), 0.0
    // when absent) (00487470); any other: Com_GametypeSettings_SetUInt(name, _ftol2(tonumber(arg 2)), 0 when absent)
    // (006aca40). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x0097c9b0)]
    public static int LUI_CoD_LuaCall_SetGametypeSetting(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        if (name.IsNull)
            throw new HksTrapException(0x0097c9d1, "Engine.SetGametypeSetting: a NULL name reaches DDL_MoveTo (not transcribed)");
        var settings = LuiCodEngine.Current.GametypeSettings;
        byte[] bytes = name.Bytes.ToArray();
        int type = settings.Com_GametypeSettings_GetMemberType(bytes);
        if (type == -1)
            return 0;
        if (type == LuiCodDdl.DDL_FLOAT_TYPE || type == LuiCodDdl.DDL_FIXEDPOINT_TYPE)
            settings.Com_GametypeSettings_SetFloat(bytes, lui_t0_tonumber(L, 2));
        else
            settings.Com_GametypeSettings_SetUInt(bytes, lui_t0_tointeger(L, 2));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 0097caa0: LUI_CoD_LuaCall_IsGametypeSettingDefault (Engine.IsGametypeSettingDefault(name)): name =
    // lua_tolstring(arg 1) or NULL when absent; pushes the boolean Com_GametypeSettings_IsSettingDefault(name)
    // (0056cba0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097caa0)]
    public static int LUI_CoD_LuaCall_IsGametypeSettingDefault(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        if (name.IsNull)
            throw new HksTrapException(0x0097cabe, "Engine.IsGametypeSettingDefault: a NULL name reaches DDL_MoveTo (not transcribed)");
        bool isDefault = LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_IsSettingDefault(name.Bytes.ToArray());
        lui_t0_pushboolean(L, isDefault ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097c8a0: LUI_CoD_LuaCall_GetGametypeSettings (Engine.GetGametypeSettings()): 0050aef0(L): the gametype
    // settings DDL's root state (DDL_GetRootState 004770c0 with s_gametypeSettingsDDL 02562210) as a DDL userdata
    // over s_currentGametypeSettings (02560a10), size 0xc00 (004824b0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097c8a0)]
    public static int LUI_CoD_LuaCall_GetGametypeSettings(uint L)
    {
        var e = LuiCodEngine.Current;
        var settings = e.GametypeSettings;
        var root = new LuiCodDdlState();
        LuiCodDdl.DDL_GetRootState(ref root, settings.s_gametypeSettingsDDL);
        e.ddlBuffers_desc[ComGametypeSettings.s_currentGametypeSettings_Address] = settings.s_currentGametypeSettings;
        DDL_LUI_CreateUserData_desc(L, root, ComGametypeSettings.s_currentGametypeSettings_Address, 0xc00);
        return 1;
    }

    // The "argument 2 present and neither nil nor false" flag of 0097cc30 / 0097ccd0 (only with (top - base) &
    // ~7 >= 0x10) and of 0097cd70 / 0097cdd0 (base + 8 below top).
    static bool lui_gts_arg2truthy(uint L)
    {
        uint o = L_base(L) + 8;
        if (o >= L_top(L))
            return false;
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TNIL)
            return false;
        return !((v.t & 0xf) == HKS_TBOOLEAN && v.v == 0);
    }

    // ===========================================================================================================
    // t6mp 0097cc30: LUI_CoD_LuaCall_IsItemIndexRestricted(index [, useDefault]): index = _ftol2(tonumber(arg 1)) (0
    // when absent); useDefault = argument 2 truthy when there are at least two arguments; pushes the boolean
    // Com_GametypeSettings_IsItemRestricted(index, useDefault) (005693c0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097cc30)]
    public static int LUI_CoD_LuaCall_IsItemIndexRestricted(uint L)
    {
        int index = lui_t0_tointeger(L, 1);
        bool useDefault = (int)L_argbytes(L) >= 0x10 && lui_gts_arg2truthy(L);
        lui_t0_pushboolean(L, LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_IsItemRestricted(index, useDefault) ? 1 : 0);
        return 1;
    }

    // t6mp 0097ccd0: LUI_CoD_LuaCall_IsAttachmentIndexRestricted: 0097cc30's body with 00457770.
    [LuiCodFunction(0x0097ccd0)]
    public static int LUI_CoD_LuaCall_IsAttachmentIndexRestricted(uint L)
    {
        int index = lui_t0_tointeger(L, 1);
        bool useDefault = (int)L_argbytes(L) >= 0x10 && lui_gts_arg2truthy(L);
        lui_t0_pushboolean(L, LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_IsAttachmentRestricted(index, useDefault) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097cd70: LUI_CoD_LuaCall_SetItemIndexRestricted(index, restricted): index = _ftol2(tonumber(arg 1)) (0
    // when absent), restricted = argument 2 truthy; Com_GametypeSettings_SetItemRestricted (006c4360). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x0097cd70)]
    public static int LUI_CoD_LuaCall_SetItemIndexRestricted(uint L)
    {
        int index = lui_t0_tointeger(L, 1);
        LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetItemRestricted(index, lui_gts_arg2truthy(L));
        return 0;
    }

    // t6mp 0097cdd0: LUI_CoD_LuaCall_SetAttachmentIndexRestricted: 0097cd70's body with 0042be80.
    [LuiCodFunction(0x0097cdd0)]
    public static int LUI_CoD_LuaCall_SetAttachmentIndexRestricted(uint L)
    {
        int index = lui_t0_tointeger(L, 1);
        LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetAttachmentRestricted(index, lui_gts_arg2truthy(L));
        return 0;
    }

    // t6mp 0097ca70: LUI_CoD_LuaCall_AreGametypeSettingsDirty: pushes the boolean 006b3b20 (the settings buffer's
    // modified bit). Returns 1.
    [LuiCodFunction(0x0097ca70)]
    public static int LUI_CoD_LuaCall_AreGametypeSettingsDirty(uint L)
    {
        lui_t0_pushboolean(L, LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_AreDirty_desc() ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097caf0: LUI_CoD_LuaCall_IsPresetClassDefault(team, classIndex): both _ftol2(tonumber(arg)) (0 when
    // absent); pushes the boolean Com_GametypeSettings_IsPresetClassDefault(team, classIndex) (006995e0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097caf0)]
    public static int LUI_CoD_LuaCall_IsPresetClassDefault(uint L)
    {
        int team = lui_t0_tointeger(L, 1);
        int classIndex = lui_t0_tointeger(L, 2);
        lui_t0_pushboolean(L, LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_IsPresetClassDefault(team, classIndex) ? 1 : 0);
        return 1;
    }
}
