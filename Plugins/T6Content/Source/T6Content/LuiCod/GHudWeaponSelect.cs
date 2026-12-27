using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The HUD end of CG_SelectWeaponIndex (t6mp 0053a7d0), the cgame's weapon selection. The selection itself (the alt
// switch rule, weaponLatestPrimary, the forced select) is the gameplay client's weapon-select owner; when it changes
// cg.weaponSelect the tail of the function runs here:
//
//   0053aa36  cg.weaponSelect (+0x69674) = weapon
//   0053aa3c  CG_MenuShowNotify(lcn, 1)                                     005548c0
//   0053aa50  hud_update_weapon_select(controller, ps, cg.weaponSelect)     0069d580
//
// and what the selection writes of the HUD's cgame before it: cg.weaponSelectTime (+0x69678) at 0053a7ee, and the
// ammo counter fade time (+0x69870) CG_ActionSlotDown stamps at 0042e77c.
// ============================================================================
internal sealed partial class LuiCodCgameHudState
{
    /// <summary>
    /// The tail of CG_SelectWeaponIndex. <paramref name="snapshotPlayerState"/>: the selection came with server command
    /// 'h' (007d09cb), whose playerState is the arriving snapshot's; every other caller passes the predicted one.
    /// </summary>
    internal void CG_WeaponSelected(int localClientNum, uint weapon, bool snapshotPlayerState)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x0053a7d6, "CG_SelectWeaponIndex: cgArray is NULL");
        cg.weaponSelect_desc = weapon;
        engine_.MenuShowNotify(localClientNum, 1);
        // A client without the LUI HUD (no weapon queries installed) has no HUD event to publish.
        if (engine_.HudWeaponQueries is null)
            return;
        LuiCodPlayerState? ps = snapshotPlayerState ? latest_?.ps ?? cg.nextSnap?.ps : cg.predictedPlayerState;
        if (ps is null)
            throw new HksTrapException(0x0053aa4e, "CG_SelectWeaponIndex: no playerState for hud_update_weapon_select");
        LuiCod.HUD_UpdateWeaponSelect(LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum), ps, weapon);
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>clients[lcn] +0x44 = 0 (t6mp 0042bd00(lcn, 0)): the owner of the key table drops the toggle-ADS latch.</summary>
    public Action<int>? ClearToggleAds;
    /// <summary>t6mp 00976fa0: Engine.ActionSlotSelectWeapon(controller [, slot]) -> (localClientNum, slot).</summary>
    public Action<int, int>? ActionSlotSelectWeapon;
    /// <summary>t6mp 00977060: Engine.SwitchToInventoryWeapon(controller) -> (localClientNum).</summary>
    public Action<int>? SwitchToInventoryWeapon;
}

internal static partial class LuiCodFunctions
{
    // ===== t6mp 00976fa0: Engine.ActionSlotSelectWeapon(controller [, slot]) =====
    [LuiCodFunction(0x00976fa0)]
    public static int LUI_CoD_LuaCall_ActionSlotSelectWeapon(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var engine = LuiCodEngine.Current;
        if (engine.cgArray == null || engine.cgArray.nextSnap == null)
            return 0;
        uint slot = (uint)lui_t0_tointeger(L, 2);
        if (slot >= 4)
            return 0;
        engine.ActionSlotSelectWeapon?.Invoke(localClientNum, (int)slot);
        return 0;
    }

    // ===== t6mp 00977060: Engine.SwitchToInventoryWeapon(controller) =====
    [LuiCodFunction(0x00977060)]
    public static int LUI_CoD_LuaCall_SwitchToInventoryWeapon(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var engine = LuiCodEngine.Current;
        if (engine.cgArray == null || engine.cgArray.nextSnap == null)
            return 0;
        engine.SwitchToInventoryWeapon?.Invoke(localClientNum);
        return 0;
    }
}
