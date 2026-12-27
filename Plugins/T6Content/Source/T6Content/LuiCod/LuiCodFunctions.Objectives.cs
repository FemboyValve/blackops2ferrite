using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The objective Engine bindings of the in-game HUD (Engine.GetObjective*, Engine.Objective*, Engine.SetObjective*,
// Engine.IsPlayer*), transcribed from the reference's lui_cod_hud_objective_client.cpp and the t6mp disassembly in
// each banner. Every getter inlines the objective accessor (e.g. 0098003a..0098005a): cgArray and cgArray->nextSnap
// ? cg + 0x48694 + index * 0x30 (predictedPlayerState.objective[index], not range-checked) : NULL; a getter that
// dereferences the NULL result in retail is a loud trap here. The port does not predict: predictedPlayerState is the
// snapshot's player state and its objectives are the model's cg.predictedObjectives.
// ============================================================================
internal static partial class LuiCodFunctions
{
    // the objective accessor; null = retail's NULL.
    static LuiCodObjective? ObjectiveAt(int index)
    {
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.nextSnap == null)
            return null;
        if ((uint)index >= 32)
            throw new HksTrapException(0x00980051, $"objective index {index} reads past predictedPlayerState.objective[32]");
        cg.Read("predictedPlayerState.objective", "the objective bindings");
        return cg.predictedObjectives[index];
    }

    static LuiCodObjective ObjectiveDeref(int index, uint address) =>
        ObjectiveAt(index) ?? throw new HksTrapException(address, "the objective accessor returned NULL (no snapshot): retail dereferences it");

    // CS_OBJECTIVES (488 = 0x1e8) + name (+0x22, unsigned short) through the configstring getter 0063c1d0 (cls.gameState:
    // never NULL, "" when unset), up to its NUL.
    static ReadOnlySpan<byte> ObjectiveConfigString(LuiCodObjective o)
    {
        ReadOnlySpan<byte> name = LuiCodEngine.Current.gameState.Get(0x1e8 + o.name);
        int end = name.IndexOf((byte)0);
        return end < 0 ? name : name[..end];
    }

    // t6mp 0097fff0: Engine.GetObjectiveName(controller, index): 0042efe0(controller); the accessor, dereferenced
    // (state == 0: no result); the CS_OBJECTIVES string (0063c1d0) pushed with its strlen (005e1450) when non-NULL.
    [LuiCodFunction(0x0097fff0)]
    public static int LUI_CoD_LuaCall_GetObjectiveName(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveDeref(index, 0x0098005c);
        if (o.state == 0)
            return 0;
        Hks.Hks.hks_pushlstring(L, ObjectiveConfigString(o));
        return 1;
    }

    // t6mp 009748b0: Engine.GetObjectiveIndexFromName(controller, name): nothing without argument 2 or its string;
    // the first of the 32 objectives (accessor dereferenced, the controller mapped each time) with a nonzero state whose
    // CS_OBJECTIVES name is I_strcmp-equal (00555a80): its index as a number; else nothing.
    [LuiCodFunction(0x009748b0)]
    public static int LUI_CoD_LuaCall_GetObjectiveIndexFromName(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        LuiCStr wanted = lui_t0_tostring(L, 2);
        if (wanted.IsNull)
            return 0;
        for (int index = 0; index < 32; ++index)
        {
            _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
            var o = ObjectiveDeref(index, 0x009748f0);
            if (o.state == 0)
                continue;
            if (BgParse.I_strcmp(ObjectiveConfigString(o), wanted.Bytes) == 0)
            {
                lui_t0_pushnumber(L, index);
                return 1;
            }
        }
        return 0;
    }

    // t6mp 00974990: Engine.GetObjectiveState(controller, index): the state, the accessor dereferenced.
    [LuiCodFunction(0x00974990)]
    public static int LUI_CoD_LuaCall_GetObjectiveState(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        lui_t0_pushnumber(L, ObjectiveDeref(index, 0x009749d0).state);
        return 1;
    }

    // t6mp 00974a20: Engine.GetObjectiveEntity: nothing without the accessor, or for entNum 1022 / 1023; else entNum.
    [LuiCodFunction(0x00974a20)]
    public static int LUI_CoD_LuaCall_GetObjectiveEntity(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveAt(index);
        if (o == null || o.entNum == 1022 || o.entNum == 1023)
            return 0;
        lui_t0_pushnumber(L, o.entNum);
        return 1;
    }

    // t6mp 00974ae0: Engine.GetObjectivePosition: nothing without the accessor; else origin[0..2] (3 results).
    [LuiCodFunction(0x00974ae0)]
    public static int LUI_CoD_LuaCall_GetObjectivePosition(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveAt(index);
        if (o == null)
            return 0;
        lui_t0_pushnumber(L, o.origin[0]);
        lui_t0_pushnumber(L, o.origin[1]);
        lui_t0_pushnumber(L, o.origin[2]);
        return 3;
    }

    // t6mp 00974ba0: Engine.GetObjectiveTeam: nothing without the accessor; else the byte teamNum (+0x2e).
    [LuiCodFunction(0x00974ba0)]
    public static int LUI_CoD_LuaCall_GetObjectiveTeam(uint L) => ObjectiveNumber(L, o => o.teamNum);

    // t6mp 00974c40: Engine.GetObjectiveVisibleTeams: the signed short teamMask (+0x24).
    [LuiCodFunction(0x00974c40)]
    public static int LUI_CoD_LuaCall_GetObjectiveVisibleTeams(uint L) => ObjectiveNumber(L, o => o.teamMask);

    // t6mp 00974ce0: Engine.GetObjectiveOwner: the signed short ownerNum (+0x20).
    [LuiCodFunction(0x00974ce0)]
    public static int LUI_CoD_LuaCall_GetObjectiveOwner(uint L) => ObjectiveNumber(L, o => o.ownerNum);

    // t6mp 00974d80: Engine.GetObjectiveProgress: (float)progress (+0x26) * 0.0039215689 (single-precision mulss).
    [LuiCodFunction(0x00974d80)]
    public static int LUI_CoD_LuaCall_GetObjectiveProgress(uint L) => ObjectiveNumber(L, o => (float)o.progress * 0.0039215689f);

    // t6mp 00974e30: Engine.GetObjectiveGamemodeFlags: the byte gamemodeFlags (+0x2c).
    [LuiCodFunction(0x00974e30)]
    public static int LUI_CoD_LuaCall_GetObjectiveGamemodeFlags(uint L) => ObjectiveNumber(L, o => o.gamemodeFlags);

    // The shared getter shape: controller and index truncated, the controller mapped, nothing without the accessor.
    static int ObjectiveNumber(uint L, Func<LuiCodObjective, float> value)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveAt(index);
        if (o == null)
            return 0;
        lui_t0_pushnumber(L, value(o));
        return 1;
    }

    // t6mp 00974ed0: Engine.ObjectiveIsPlayerUsing(controller, index, client): nothing without the accessor; then
    // clientUseMask[client >> 5] & (1 << (client & 31)) as a boolean.
    [LuiCodFunction(0x00974ed0)]
    public static int LUI_CoD_LuaCall_ObjectiveIsPlayerUsing(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveAt(index);
        if (o == null)
            return 0;
        int client = lui_t0_tointeger(L, 3);
        if ((client >> 5) != 0)
            throw new HksTrapException(0x00974f30, $"ObjectiveIsPlayerUsing: client {client} reads past clientUseMask[0]");
        lui_t0_pushboolean(L, (o.clientUseMask[0] & (1 << (client & 0x1f))) != 0 ? 1 : 0);
        return 1;
    }

    // t6mp 00974fa0 / 00975070: Engine.ObjectiveIsTeamUsing / ObjectiveIsAnyOtherTeamUsing(controller, index, team):
    // controller, index, team truncated first; nothing without the accessor; clientUseMask[0] & teamPlayerMask[team]
    // (resp. & ~teamPlayerMask[team]) != 0.
    [LuiCodFunction(0x00974fa0)]
    public static int LUI_CoD_LuaCall_ObjectiveIsTeamUsing(uint L) => ObjectiveTeamUsing(L, false);

    [LuiCodFunction(0x00975070)]
    public static int LUI_CoD_LuaCall_ObjectiveIsAnyOtherTeamUsing(uint L) => ObjectiveTeamUsing(L, true);

    static int ObjectiveTeamUsing(uint L, bool other)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        int team = lui_t0_tointeger(L, 3);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveAt(index);
        if (o == null)
            return 0;
        var cg = LuiCodEngine.Current.cgArray!;
        if ((uint)team >= 10)
            throw new HksTrapException(0x00974ff0, $"team {team} reads past cg->teamPlayerMask");
        int mask = cg.teamPlayerMask[team];
        lui_t0_pushboolean(L, (o.clientUseMask[0] & (other ? ~mask : mask)) != 0 ? 1 : 0);
        return 1;
    }

    // t6mp 00975140: Engine.ObjectiveGetTeamUsingCount: nothing without the accessor; the teams 0..9 whose
    // teamPlayerMask intersects clientUseMask[0].
    [LuiCodFunction(0x00975140)]
    public static int LUI_CoD_LuaCall_ObjectiveGetTeamUsingCount(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int index = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var o = ObjectiveAt(index);
        if (o == null)
            return 0;
        var cg = LuiCodEngine.Current.cgArray!;
        int count = 0;
        for (int team = 0; team < 10; ++team)
        {
            if ((o.clientUseMask[0] & cg.teamPlayerMask[team]) != 0)
                ++count;
        }
        lui_t0_pushnumber(L, count);
        return 1;
    }

    // objectiveMapInfo[objective][slot] (cg+0x68960 + (slot + objective * 2) * 12), not range-checked in retail.
    static LuiCodObjectiveMapInfo ObjectiveMapInfo(LuiCodCgame cg, int objective, int slot, uint address)
    {
        int i = slot + objective * 2;
        if ((uint)i >= (uint)cg.objectiveMapInfo.Length)
            throw new HksTrapException(address, $"objectiveMapInfo[{objective}][{slot}] is past cg->objectiveMapInfo[64][2]");
        return cg.objectiveMapInfo[i];
    }

    // t6mp 00975250: Engine.SetObjectiveIcon(controller, objective, slot, name): with cgArray and nextSnap, the icon of
    // objectiveMapInfo[objective][slot] = 00734000(name): "" -> rgp.defaultMaterial, else the material asset; a NULL
    // name is dereferenced (trap).
    [LuiCodFunction(0x00975250)]
    public static int LUI_CoD_LuaCall_SetObjectiveIcon(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.nextSnap == null)
            return 0;
        int objective = lui_t0_tointeger(L, 2);
        int slot = lui_t0_tointeger(L, 3);
        LuiCStr name = lui_t0_tostring(L, 4);
        if (name.IsNull)
            throw new HksTrapException(0x009752c0, "Engine.SetObjectiveIcon: a NULL material name is dereferenced");
        var assets = (Lui.ILuiAssets)(Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is not set"));
        uint material = name.Bytes.Length == 0 ? assets.DefaultMaterial : assets.FindMaterial(name.Bytes);
        ObjectiveMapInfo(cg, objective, slot, 0x009752f0).icon = material;
        return 0;
    }

    // t6mp 00975320: Engine.ClearObjectiveIcon(controller, objective, slot): with cgArray and nextSnap the icon = NULL.
    [LuiCodFunction(0x00975320)]
    public static int LUI_CoD_LuaCall_ClearObjectiveIcon(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.nextSnap == null)
            return 0;
        ObjectiveMapInfo(cg, lui_t0_tointeger(L, 2), lui_t0_tointeger(L, 3), 0x00975360).icon = 0;
        return 0;
    }

    // The five flag setters (t6mp 009753b0 bit 0 ignoreEntity, 00975490 bit 1 rotateWithEntity, 00975570 bit 3
    // clipToMap, 00975730 bit 4 colorMaterialInCode, 00975650 bit 5 stencilToPartialMap): with cgArray and nextSnap,
    // objective and slot truncated, argument 4 toboolean, one bit of objectiveMapInfo[objective][slot] +8 replaced.
    static int ObjectiveFlag(uint L, int bit, uint address)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.nextSnap == null)
            return 0;
        var info = ObjectiveMapInfo(cg, lui_t0_tointeger(L, 2), lui_t0_tointeger(L, 3), address);
        bool value = Lui.Lui.LUI_ObjTruthy(lui_t0_arg(L, 4));
        info.flags = (byte)((info.flags & ~(1 << bit)) | ((value ? 1 : 0) << bit));
        return 0;
    }

    [LuiCodFunction(0x009753b0)]
    public static int LUI_CoD_LuaCall_SetObjectiveIgnoreEntity(uint L) => ObjectiveFlag(L, 0, 0x009753b0);

    [LuiCodFunction(0x00975490)]
    public static int LUI_CoD_LuaCall_SetObjectiveRotateWithEntity(uint L) => ObjectiveFlag(L, 1, 0x00975490);

    [LuiCodFunction(0x00975570)]
    public static int LUI_CoD_LuaCall_SetObjectiveClipToMap(uint L) => ObjectiveFlag(L, 3, 0x00975570);

    [LuiCodFunction(0x00975730)]
    public static int LUI_CoD_LuaCall_SetObjectiveColorMaterialInCode(uint L) => ObjectiveFlag(L, 4, 0x00975730);

    [LuiCodFunction(0x00975650)]
    public static int LUI_CoD_LuaCall_SetObjectiveStencilToPartialMap(uint L) => ObjectiveFlag(L, 5, 0x00975650);

    // t6mp 009741a0 / 00974220 / 009742a0: Engine.IsPlayerInVehicle / IsPlayerRemoteControlling /
    // IsPlayerWeaponViewOnlyLinked: with cgArray and nextSnap, predictedPlayerState.eFlags & 0x4000 / eFlags2 &
    // 0x10000000 / linkFlags & 4 as a boolean; false otherwise.
    [LuiCodFunction(0x009741a0)]
    public static int LUI_CoD_LuaCall_IsPlayerInVehicle(uint L) => PlayerFlag(L, ps => (ps.eFlags & 0x4000) != 0);

    [LuiCodFunction(0x00974220)]
    public static int LUI_CoD_LuaCall_IsPlayerRemoteControlling(uint L) => PlayerFlag(L, ps => (ps.eFlags2 & 0x10000000) != 0);

    [LuiCodFunction(0x009742a0)]
    public static int LUI_CoD_LuaCall_IsPlayerWeaponViewOnlyLinked(uint L) => PlayerFlag(L, ps => (ps.linkFlags & 4) != 0);

    static int PlayerFlag(uint L, Func<LuiCodPlayerState, bool> test)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        lui_t0_pushboolean(L, cg != null && cg.nextSnap != null && test(cg.nextSnap.ps) ? 1 : 0);
        return 1;
    }
}
