using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The cgame's HUD publication to LUI (t6mp LUI_CoD_HUD*.obj): the force refresh Engine.ForceHUDRefresh and the first
// snapshot run (006ac580), its per-subsystem events (hud_update_team_change / _weapon_select / _weapon / _ammo /
// _offhand / _rewards / _actionslots / _momentum / _inventory_weapon / _rounds_played / _scores / _ctf_carriers /
// _vehicle / _killstreak_hud / _game_timer), and the snapshot hook CG_SetNextSnap calls (00580110). C# transcription
// of the reference's lui_cod_hud_force_client.cpp, lui_cod_hud_force_helpers_a.cpp / _b.cpp and
// lui_cod_hud_snapshot_client.cpp, each body checked against the t6mp disassembly in its banner.
//
// The cgame state is LuiCodEngine's model (LuiCodCgame.cs). Weapons: the port models bg_weaponVariantDefs only as far
// as the host's game supplies weapons; the cgame of a game without weapons has weapon index 0 everywhere, which every
// helper below tests first (retail's `weapon.weaponIdx == 0` / `weaponData == 0` early-outs). Live ammo queries use
// the game's shared weapon math over the owned HUD snapshot, while metadata comes from the registered zone table.
// ============================================================================
internal static partial class LuiCod
{
    static LuiCodEngine HudE => LuiCodEngine.Current;

    static LuiCodCgame HudCg([System.Runtime.CompilerServices.CallerMemberName] string reader = "") =>
        HudE.cgArray ?? throw new HksTrapException(0x0113f18c, $"{reader}: cgArray is NULL (retail dereferences it)");

    static LuiCodSnapshot HudNextSnap(LuiCodCgame cg, [System.Runtime.CompilerServices.CallerMemberName] string reader = "") =>
        cg.nextSnap ?? throw new HksTrapException(0x0113f18c, $"{reader}: cgArray->nextSnap is NULL (retail dereferences it)");

    static bool LUIX_HUD_BeginEvent(int controllerIndex, ReadOnlySpan<byte> name) =>
        LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controllerIndex)), name, LUI_luaVM) != 0;

    static Loader.XMemory HudMemory => (HudE.Assets ?? throw new InvalidOperationException("HUD weapons: no asset database")).Database.Memory;
    static ILuiCodHudWeaponQueries HudQueries => HudE.HudWeaponQueries ??
        throw new InvalidOperationException("HUD weapons: no snapshot weapon queries installed");
    static int HudAmmoInClip(LuiCodPlayerState ps, uint weapon) => (weapon & 0xff) == 0 ? 0 : HudQueries.AmmoInClip(ps, weapon);
    static int HudAmmoReserve(LuiCodPlayerState ps, uint weapon) => (weapon & 0xff) == 0 ? 0 : HudQueries.AmmoReserve(ps, weapon);
    static uint LUIX_HUD_WeaponVariant(uint weapon) => HudE.Weapons.BG_GetWeaponVariantDef(weapon);
    static uint LUIX_HUD_WeaponDef(uint weapon)
    {
        uint variant = LUIX_HUD_WeaponVariant(weapon);
        return variant == 0 ? 0 : HudMemory.U32(variant + Loader.L.WeaponVariantDef.weapDef);
    }
    static ReadOnlySpan<byte> HudWeaponString(uint address)
    {
        if (address == 0) return default;
        ReadOnlySpan<byte> bytes = HudMemory.Tail(address);
        int nul = bytes.IndexOf((byte)0);
        return nul < 0 ? bytes : bytes[..nul];
    }
    static void LUIX_HUD_SetMaterial(ReadOnlySpan<byte> key, uint material)
    {
        L_push(LUI_luaVM, HksObject.Of(HKS_TLIGHTUSERDATA, material));
        hks_setfield(LUI_luaVM, -2, key);
    }
    static float LUIX_HUD_IconAspect(int ratio) => ratio == 1 ? 2f : ratio == 2 ? 4f : 1f;
    static bool LUIX_HUD_LowClip(LuiCodPlayerState ps, uint weapon)
    {
        uint def = LUIX_HUD_WeaponDef(weapon);
        if ((weapon & 0xff) == 0 || def == 0 || HudMemory.U8(def + 0x645) != 0) return false;
        int ammo = HudQueries.AmmoInClip(ps, weapon);
        if (ammo < 0) return false;
        ammo = Math.Min(ammo, 999);
        int clip = Math.Min(HudQueries.ClipSize(weapon), 999);
        return clip > 0 && clip * HudMemory.F32(def + Loader.L.WeaponDef.lowAmmoWarningThreshold) >= ammo;
    }

    // ===========================================================================================================
    // t6mp 00983a90 (ESI = controller, [esp+4] = team): "hud_update_team_change" {controller, team, playername =
    // cg->bgs.clientinfo[nextSnap->ps.clientNum].name (+0xc), clantag (+0x80), immediate = true}; 0042efe0 maps the
    // controller first (result unused).
    // ===========================================================================================================
    static void LUIX_HUD_UpdateTeamChange(int controllerIndex, int team)
    {
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_team_change"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableInt("team"u8, team, LUI_luaVM);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        var cg = HudCg();
        int clientNum = HudNextSnap(cg).ps.clientNum;
        var ci = cg.clientinfo[clientNum];
        cg.Read("clientinfo.name", "hud_update_team_change (00983a90)");
        cg.Read("clientinfo.clanAbbrev", "hud_update_team_change (00983a90)");
        LUI_SetTableString("playername"u8, ci.name, LUI_luaVM);
        LUI_SetTableString("clantag"u8, ci.clanAbbrev, LUI_luaVM);
        LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    /// <summary>hud_update_weapon_select (t6mp 0069d580) for CG_SelectWeaponIndex (0053aa50).</summary>
    internal static void HUD_UpdateWeaponSelect(int controllerIndex, LuiCodPlayerState ps, uint weapon) =>
        LUIX_HUD_UpdateWeaponSelect(controllerIndex, ps, weapon);

    // t6mp 0069d580: hud_update_weapon_select (the selected weapon's names), then 0066b2d0; nothing for weapon index 0.
    static void LUIX_HUD_UpdateWeaponSelect(int controllerIndex, LuiCodPlayerState ps, uint weapon)
    {
        if ((weapon & 0xff) == 0)
            return;
        uint variant = LUIX_HUD_WeaponVariant(weapon), def = LUIX_HUD_WeaponDef(weapon);
        if (variant == 0 || def == 0) return;
        if (HudMemory.I32(def + Loader.L.WeaponDef.offhandSlot) == 4 && HudMemory.U8(def + 0x637) == 0) return;
        if (HudMemory.I32(def + Loader.L.WeaponDef.inventoryType) == 3)
        {
            uint alt = HudQueries.AltWeapon(weapon);
            if ((alt & 0xff) == 0) alt = ps.lastWeaponAltModeSwitch;
            variant = LUIX_HUD_WeaponVariant(alt);
            if (variant == 0) return;
        }
        if (LUIX_HUD_BeginEvent(controllerIndex, "hud_update_weapon_select"u8))
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_SetTableString("weaponDisplayName"u8, HudWeaponString(HudMemory.U32(variant + Loader.L.WeaponVariantDef.szDisplayName)), LUI_luaVM);
            uint[] attachments = HudE.Weapons.BG_GetWeaponAttachments_desc(weapon);
            for (int i = 0; i < 3; ++i)
            {
                uint attachment = attachments[i];
                if (attachment == 0 || HudMemory.I32(attachment + Loader.L.WeaponAttachment.attachmentType) == 0) continue;
                ReadOnlySpan<byte> key = i == 0 ? "attachment1DisplayName"u8 : i == 1 ? "attachment2DisplayName"u8 : "attachment3DisplayName"u8;
                LUI_SetTableString(key, HudWeaponString(HudMemory.U32(attachment + Loader.L.WeaponAttachment.szDisplayName)), LUI_luaVM);
            }
            LUI_EndEvent(LUI_luaVM);
        }
        LUIX_HUD_UpdateWeapon(controllerIndex, ps, weapon);
    }

    // t6mp 0066b2d0: weapon metadata followed by an unconditional immediate ammo refresh.
    static void LUIX_HUD_UpdateWeapon(int controllerIndex, LuiCodPlayerState ps, uint weapon)
    {
        if ((weapon & 0xff) == 0) return;
        uint def = LUIX_HUD_WeaponDef(weapon);
        if (def == 0) return;
        if (LUIX_HUD_BeginEvent(controllerIndex, "hud_update_weapon"u8))
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_SetTableInt("weapon"u8, (int)(weapon & 0xff), LUI_luaVM);
            LUI_SetTableInt("inventorytype"u8, HudMemory.I32(def + Loader.L.WeaponDef.inventoryType), LUI_luaVM);
            uint icon = HudMemory.U32(def + Loader.L.WeaponDef.fireTypeIcon);
            if (icon != 0) LUIX_HUD_SetMaterial("fireTypeMaterial"u8, icon);
            LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        LUIX_HUD_UpdateAmmo(ps, controllerIndex, weapon, true);
    }

    // t6mp 00984370: hud_update_ammo; nothing for weapon index 0.
    static void LUIX_HUD_UpdateAmmo(LuiCodPlayerState ps, int controllerIndex, uint weapon, bool immediate)
    {
        if ((weapon & 0xff) == 0)
            return;
        uint def = LUIX_HUD_WeaponDef(weapon);
        if (def == 0) return;
        int ammo = HudQueries.AmmoInClip(ps, weapon), reserve = HudQueries.AmmoReserve(ps, weapon);
        bool lowClip = LUIX_HUD_LowClip(ps, weapon);
        if (HudMemory.I32(def + Loader.L.WeaponDef.offhandSlot) == 4 && HudMemory.U8(def + 0x637) == 0) return;
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_ammo"u8)) return;
        if (immediate) LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableInt("ammoInClip"u8, ammo, LUI_luaVM);
        LUI_SetTableInt("ammoStock"u8, reserve, LUI_luaVM);
        LUI_SetTableBool("lowClip"u8, lowClip, LUI_luaVM);
        if (HudQueries.IsDualWield(weapon))
        {
            uint dual = HudQueries.DualWeapon(weapon);
            LUI_SetTableInt("ammoInDWClip"u8, HudQueries.AmmoInClip(ps, dual), LUI_luaVM);
            LUI_SetTableBool("lowDWClip"u8, LUIX_HUD_LowClip(ps, dual), LUI_luaVM);
        }
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005bcb20: the first (requested 1) or second (requested 2) held weapon (ps +0x248, 15 x 0x1c) whose WeaponDef
    // offhandSlot (+0x64) is 1..3. A held weapon 0 (or with a zero index byte) is skipped before its def is read.
    // ---------------------------------------------------------------------------------------------------------------
    static uint LUIX_HUD_FirstUsableOffhand(LuiCodPlayerState ps, int requested)
    {
        int ordinal = requested == 2 ? 1 : 0;
        for (int i = 0; i != 15; ++i)
        {
            uint weapon = ps.heldWeapons[i];
            if (weapon == 0 || (weapon & 0xff) == 0)
                continue;
            uint def = LUIX_HUD_WeaponDef(weapon);
            if (def == 0 || (uint)(HudMemory.I32(def + Loader.L.WeaponDef.offhandSlot) - 1) > 2) continue;
            if (ordinal-- > 0) continue;
            if (HudQueries.WeaponAmmo(ps, weapon) <= 0 && HudMemory.U8(def + 0x739) == 0 &&
                (requested != 1 || ps.grenadeTimeLeft <= 0)) return 0;
            return weapon;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00983400 (EAX = ps, ECX = controller): lethal = 005bcb20(ps, 1), tactical = 005bcb20(ps, 2);
    // "hud_update_offhand" {controller, lethal = {ammo, material, aspectRatio} when lethal, tactical = {ammo, material}
    // when tactical}.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateOffhand(LuiCodPlayerState ps, int controllerIndex)
    {
        uint lethal = LUIX_HUD_FirstUsableOffhand(ps, 1);
        uint tactical = LUIX_HUD_FirstUsableOffhand(ps, 2);
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_offhand"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        if ((lethal & 0xff) != 0)
        {
            uint def = LUIX_HUD_WeaponDef(lethal);
            LUI_BeginTable("lethal"u8, 0, 0, LUI_luaVM);
            LUI_SetTableInt("ammo"u8, HudQueries.AmmoInClip(ps, lethal), LUI_luaVM);
            LUIX_HUD_SetMaterial("material"u8, HudMemory.U32(def + Loader.L.WeaponDef.hudIcon));
            LUI_SetTableNumber("aspectRatio"u8, LUIX_HUD_IconAspect(HudMemory.I32(def + Loader.L.WeaponDef.hudIconRatio)), LUI_luaVM);
            LUI_EndTable(LUI_luaVM);
        }
        if ((tactical & 0xff) != 0)
        {
            uint def = LUIX_HUD_WeaponDef(tactical);
            LUI_BeginTable("tactical"u8, 0, 0, LUI_luaVM);
            LUI_SetTableInt("ammo"u8, HudQueries.AmmoInClip(ps, tactical), LUI_luaVM);
            LUIX_HUD_SetMaterial("material"u8, HudMemory.U32(def + Loader.L.WeaponDef.hudIcon));
            LUI_EndTable(LUI_luaVM);
        }
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009830d0: "hud_update_rewards" on rootName: one indexed table per action slot of type 1
    // (ACTIONSLOTTYPE_SPECIFYWEAPON, ps +0x550) whose weapon is a streak-group unlockable item. Slots of other types are
    // skipped without reading anything.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateRewards(LuiCodPlayerState ps, ReadOnlySpan<byte> rootName)
    {
        if (LUI_BeginEvent(rootName, "hud_update_rewards"u8, LUI_luaVM) == 0)
            return;
        int outputIndex = 1;
        for (int slot = 0; slot != 4; ++slot)
        {
            if (ps.actionSlotType[slot] != 1)
                continue;
            uint weapon = ps.actionSlotWeapon[slot];
            if ((weapon & 255) == 0) continue;
            uint def = LUIX_HUD_WeaponDef(weapon);
            if (def == 0 || HudMemory.U32(def + Loader.L.WeaponDef.parentWeaponName) == 0) continue;
            int itemIndex = BG_GetWeaponTableItemIndex(weapon);
            var unlockables = HudE.Unlockables;
            int item = unlockables.BG_UnlockablesGetItemInfo(itemIndex, 0x009830d0);
            if (item == -1 || unlockables.I32(item + BgUnlockables.item_group) != 19) continue;
            uint material = HudE.Weapons.BG_GetDpadIcon(weapon, out int ratio);
            if (material == 0) continue;
            LUIX_HUD_BeginIndexedTable(outputIndex++);
            var name = LuiCodSeam.LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.CopyOrNull(unlockables.BG_UnlockablesGetColStringForItemIndex(itemIndex, 3)));
            LUI_SetTableString("itemName"u8, name.IsNull ? default : name.Bytes, LUI_luaVM);
            LUI_SetTableInt("slotIndex"u8, slot, LUI_luaVM);
            LUIX_HUD_SetMaterial("material"u8, material);
            LUI_SetTableString("materialName"u8, System.Text.Encoding.Latin1.GetBytes(HudMemory.CString(HudMemory.U32(material))), LUI_luaVM);
            LUI_SetTableNumber("aspectRatio"u8, LUIX_HUD_IconAspect(ratio), LUI_luaVM);
            LUI_SetTableInt("momentumCost"u8, unlockables.I16(item + BgUnlockables.item_momentumCost), LUI_luaVM);
            LUI_SetTableInt("weaponIndex"u8, (int)(weapon & 255), LUI_luaVM);
            LUI_SetTableInt("ammo"u8, HudQueries.WeaponAmmo(ps, weapon), LUI_luaVM);
            LUI_SetTableInt("quantity"u8, (unlockables.U8(item + BgUnlockables.item_flags) >> 3) & 3, LUI_luaVM);
            hks_settable_idx(LUI_luaVM, -3);
        }
        LUI_EndEvent(LUI_luaVM);
    }

    static void LUIX_HUD_BeginIndexedTable(int index)
    {
        L_push(LUI_luaVM, HksObject.Number(index));
        hks_createtable(LUI_luaVM, 0, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00983680: "hud_update_actionslots" {controller, actionSlotData = {[slot + 1] = {ammo, aspectRatio, material,
    // hasSelectFireAttachment}}} for the slots of type 1 (a held specified weapon) and 2 (the alt-mode of ps->weapon);
    // other types are skipped.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateActionSlots(int controllerIndex, LuiCodPlayerState ps)
    {
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_actionslots"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_BeginTable("actionSlotData"u8, 0, 0, LUI_luaVM);
        for (int slot = 0; slot != 4; ++slot)
        {
            int type = ps.actionSlotType[slot];
            uint weapon;
            if (type == 1)
            {
                weapon = ps.actionSlotWeapon[slot];
                if ((weapon & 0xff) == 0 || !HudQueries.IsWeaponValid(ps, weapon))
                    continue;
            }
            else if (type == 2)
            {
                weapon = ps.weapon;
                if ((weapon & 0xff) == 0)
                    continue;
                uint def = LUIX_HUD_WeaponDef(weapon);
                if (def == 0 || (HudMemory.I32(def + Loader.L.WeaponDef.inventoryType) != 3 && (HudQueries.AltWeapon(weapon) & 255) == 0)) continue;
            }
            else continue;
            uint material = HudE.Weapons.BG_GetDpadIcon(weapon, out int ratio);
            int ammo = HudQueries.WeaponAmmo(ps, weapon);
            bool selectFire = HudQueries.HasAttachment(weapon, 22);
            if (material == 0) continue;
            LUIX_HUD_BeginIndexedTable(slot + 1);
            LUI_SetTableInt("ammo"u8, ammo, LUI_luaVM);
            LUI_SetTableNumber("aspectRatio"u8, LUIX_HUD_IconAspect(ratio), LUI_luaVM);
            LUIX_HUD_SetMaterial("material"u8, material);
            LUI_SetTableBool("hasSelectFireAttachment"u8, selectFire, LUI_luaVM);
            hks_settable_idx(LUI_luaVM, -3);
        }
        LUI_EndTable(LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 00983880 (ESI = controller, EDI = ps, [esp+4] = teleported): "hud_update_momentum" {controller, clientNum
    // (ps +0x1a0), momentum (ps +0x1b4), teleported}.
    static void LUIX_HUD_UpdateMomentum(int controllerIndex, LuiCodPlayerState ps, bool teleported)
    {
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_momentum"u8))
            return;
        HudCg().Read("ps.momentum", "hud_update_momentum (00983880)");
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableInt("clientNum"u8, ps.clientNum, LUI_luaVM);
        LUI_SetTableInt("momentum"u8, ps.momentum, LUI_luaVM);
        LUI_SetTableBool("teleported"u8, teleported, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00983910 (EAX = ps, [esp+4] controller, [esp+8] teleported): weapon = ps->inventoryWeapon (+0x570); a held
    // nonzero weapon gives the d-pad material and ratio (0050f300) and its ammo (00607410). itemIndex =
    // BG_GetWeaponTableItemIndex(weapon) (005846f0's WeaponDef, its parentWeaponName +0x40 through 00636430) -- read
    // for weapon 0 too (bg_weaponVariantDefs[0] is the default weapon). "hud_update_inventory_weapon" {itemName (""
    // for -1, else the localized statstable name 005e9100 / 00677bd0), ammo, aspectRatio, teleported, weaponIndex,
    // materialName and material when there is one}.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateInventoryWeapon(int controllerIndex, LuiCodPlayerState ps, bool teleported)
    {
        uint weapon = ps.inventoryWeapon;
        uint material = 0;
        int ratio = 0, ammo = 0;
        if (weapon != 0 && (weapon & 0xff) != 0 && Array.IndexOf(ps.heldWeapons, weapon) >= 0)
        {
            material = HudE.Weapons.BG_GetDpadIcon(weapon, out ratio);
            ammo = HudQueries.WeaponAmmo(ps, weapon);
        }
        int itemIndex = BG_GetWeaponTableItemIndex(weapon);
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_inventory_weapon"u8))
            return;
        LuiCStr itemName = itemIndex == -1
            ? LuiCStr.Copy(""u8)
            : LuiCodSeam.LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.CopyOrNull(HudE.Unlockables.BG_UnlockablesGetColStringForItemIndex(itemIndex, 3)));
        LUI_SetTableString("itemName"u8, itemName.IsNull ? default : itemName.Bytes, LUI_luaVM);
        LUI_SetTableInt("ammo"u8, ammo, LUI_luaVM);
        LUI_SetTableNumber("aspectRatio"u8, LUIX_HUD_IconAspect(ratio), LUI_luaVM);
        LUI_SetTableBool("teleported"u8, teleported, LUI_luaVM);
        LUI_SetTableInt("weaponIndex"u8, (int)(weapon & 0xff), LUI_luaVM);
        if (material != 0)
        {
            LUI_SetTableString("materialName"u8, System.Text.Encoding.Latin1.GetBytes(HudMemory.CString(HudMemory.U32(material))), LUI_luaVM);
            LUIX_HUD_SetMaterial("material"u8, material);
        }
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // BG_GetWeaponTableItemIndex (t6mp 005846f0 + 00636430, as 00983954..0098395e inline it): the WeaponDef of
    // bg_weaponVariantDefs[weapon & 0xff] and its parentWeaponName (+0x40); 00636430(name): NULL or "" -> -1, else the
    // statstable item whose reference matches (0x325fd88 items). bg_weaponVariantDefs[0] is the default weapon the
    // cgame loads with BG_LoadDefaultWeaponVariantDef_FastFile (DB_FindXAssetHeader(ASSET_TYPE_WEAPON, "none")).
    // ---------------------------------------------------------------------------------------------------------------
    static int BG_GetWeaponTableItemIndex(uint weapon)
    {
        var db = HudE.Assets?.Database ?? throw new InvalidOperationException("BG_GetWeaponTableItemIndex: no asset database");
        uint variant = HudE.Weapons.BG_GetWeaponVariantDef(weapon);
        if (variant == 0 && (weapon & 255) == 0)
            variant = db.FindXAssetHeader(Loader.XAssetType.Weapon, "none");
        if (variant == 0)
            throw new HksTrapException(0x00874f00, "BG_LoadDefaultWeaponVariantDef_FastFile: the weapon 'none' is not loaded");
        var m = db.Memory;
        uint def = m.U32(variant + (uint)Loader.L.WeaponVariantDef.weapDef);
        uint name = m.U32(def + (uint)Loader.L.WeaponDef.parentWeaponName);
        if (name == 0)
            return -1;
        return HudE.Unlockables.BG_UnlockablesGetItemIndexFromRef(System.Text.Encoding.Latin1.GetBytes(m.CString(name)));
    }

    // t6mp 00983b60 (ECX = controller, [esp+4] matchState, [esp+8] wasDemoJump): "hud_update_rounds_played"
    // {roundsPlayed = matchState->archivedState.roundsPlayed (+0x10), wasDemoJump}.
    static void LUIX_HUD_UpdateRounds(int controllerIndex, LuiCodMatchState matchState, bool wasDemoJump)
    {
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_rounds_played"u8))
            return;
        HudCg().Read("matchState.roundsPlayed", "hud_update_rounds_played (00983b60)");
        LUI_SetTableInt("roundsPlayed"u8, matchState.roundsPlayed, LUI_luaVM);
        LUI_SetTableBool("wasDemoJump"u8, wasDemoJump, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00983bc0 (EAX = matchState, [esp+4] controller, [esp+8] team): only when 004031f0 (1 < the gametype setting
    // teamCount, 006c43c0(4)). yourScore = team <= 8 ? teamScores[team] (+0x34) : 0; enemyScore = the largest of
    // teamScores[1..8] other than team's (starting from 0); "hud_update_scores" {controller, yourScore, enemyScore,
    // alliesScore = teamScores[1], axisScore = teamScores[2], team}.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateScores(int controllerIndex, int team, LuiCodMatchState matchState)
    {
        if (!LUIX_HUD_TeamBased())
            return;
        HudCg().Read("matchState.teamScores", "hud_update_scores (00983bc0)");
        int[] scores = matchState.teamScores;
        int yourScore = team <= 8 ? scores[team] : 0;
        int enemyScore = 0;
        for (int i = 1; i <= 8; ++i)
        {
            if (i != team && enemyScore < scores[i])
                enemyScore = scores[i];
        }
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_scores"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableInt("yourScore"u8, yourScore, LUI_luaVM);
        LUI_SetTableInt("enemyScore"u8, enemyScore, LUI_luaVM);
        LUI_SetTableInt("alliesScore"u8, scores[1], LUI_luaVM);
        LUI_SetTableInt("axisScore"u8, scores[2], LUI_luaVM);
        LUI_SetTableInt("team"u8, team, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 00d44ad0: the team_t name table 0044dc00 indexes (TEAM_FREE .. TEAM_SPECTATOR).
    static readonly byte[][] s_hudTeamNames =
    [
        "TEAM_FREE"u8.ToArray(), "TEAM_ALLIES"u8.ToArray(), "TEAM_AXIS"u8.ToArray(), "TEAM_THREE"u8.ToArray(),
        "TEAM_FOUR"u8.ToArray(), "TEAM_FIVE"u8.ToArray(), "TEAM_SIX"u8.ToArray(), "TEAM_SEVEN"u8.ToArray(),
        "TEAM_EIGHT"u8.ToArray(), "TEAM_SPECTATOR"u8.ToArray(),
    ];

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0069b790 (controller, force) (disassembly 0069b790..0069ba18): lcn = 0042efe0(controller); nothing without
    // cgArray or nextSnap. ownTeam = cg->bgs.clientinfo[cg->clientNum].team. For i < com_maxclients (0025e456c) with
    // clientinfo[i].infoValid and team 1 or 2, the client's centity (cg_entitiesArray[lcn][i], 0x380 each): when its
    // +0x378 bit 1 is set, +0x164 bit 0 marks the old carrier and +0x1e4 bit 0 the new carrier of that team (team 1 ->
    // old1 / new1, else old2 / new2; all start -1). Unless force, nothing when old1 == new1 and old2 == new2. friendly =
    // ownTeam == 1 ? new2 : new1, enemy = ownTeam == 1 ? new1 : new2. "hud_update_ctf_carriers" {controller, team =
    // 0044dc00(ownTeam), friendlyCarrier / enemyCarrier = CL_GetClientName (0055d8e0, 0x26 bytes) when >= 0,
    // friendlyFlagAway / enemyFlagAway = cg +0x81f6c / +0x81f70 == 1 (swapped for ownTeam != 1)}.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_CheckCTFCarriers(int controllerIndex, bool force)
    {
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        var cg = HudE.cgArray;
        if (cg == null || cg.nextSnap == null)
            return;
        int ownTeam = cg.clientinfo[cg.clientNum].team;
        int count = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8)
                                      ?? throw new InvalidOperationException("com_maxclients is not registered"));
        int old1 = -1, old2 = -1, new1 = -1, new2 = -1;
        for (int i = 0; i < count; ++i)
        {
            var info = cg.clientinfo[i];
            if (!info.infoValid || (info.team != 1 && info.team != 2))
                continue;
            cg.Read("cg_entities.flagCarrier", "hud_update_ctf_carriers (0069b790)");
            var cent = cg.clientEntities[i];
            bool valid = ((cent.flags378 >> 1) & 1) != 0;
            if (valid && (cent.prevStateFlags164 & 1) != 0)
            {
                if (info.team == 1) old1 = i;
                else old2 = i;
            }
            if (valid && (cent.nextStateFlags1e4 & 1) != 0)
            {
                if (info.team == 1) new1 = i;
                else new2 = i;
            }
        }
        if (!force && old1 == new1 && old2 == new2)
            return;
        int friendly = ownTeam == 1 ? new2 : new1;
        int enemy = ownTeam == 1 ? new1 : new2;
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_ctf_carriers"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableString("team"u8, s_hudTeamNames[ownTeam], LUI_luaVM);
        if (friendly >= 0 || enemy >= 0)
            throw new HksTrapException(0x0055d8e0, "hud_update_ctf_carriers: CL_GetClientName is not transcribed");
        cg.Read("cg.ctfFlagState", "hud_update_ctf_carriers (0069b790)");
        bool team1Away = cg.ctfFlagState[0] == 1, team2Away = cg.ctfFlagState[1] == 1;
        LUI_SetTableBool("friendlyFlagAway"u8, ownTeam == 1 ? team1Away : team2Away, LUI_luaVM);
        LUI_SetTableBool("enemyFlagAway"u8, ownTeam == 1 ? team2Away : team1Away, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00982e90 (controller, ps): remote control = cg +0x69928 != 0 and ps->killCamEntity (+0xbf0) not 0 /
    // 1023; ps->eFlags (+0xfc) & 0x4000 (in a vehicle) or & 0x300 (on a turret), not remote controlled: emits
    // "hud_update_vehicle" {vehicleType, entityNum when there is one, immediate = true}.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateVehicle(int controllerIndex, LuiCodPlayerState ps)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        bool killcamEntity = HudCg().inKillCam != 0 && ps.killCamEntity != 1023 && ps.killCamEntity != 0;
        bool inVehicle = (ps.eFlags & 0x4000) != 0 && !killcamEntity;
        bool onTurret = (ps.eFlags & 0x300) != 0 && !killcamEntity;
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_vehicle"u8))
            return;
        if (inVehicle || onTurret)
        {
            ReadOnlySpan<byte> vehicleType = string.IsNullOrEmpty(ps.vehicleType)
                ? ""u8
                : System.Text.Encoding.UTF8.GetBytes(ps.vehicleType);
            LUI_SetTableString("vehicleType"u8, vehicleType, LUI_luaVM);
            if ((ushort)ps.viewlockedEntNum != 0x3ff)
                LUI_SetTableInt("entityNum"u8, ps.viewlockedEntNum, LUI_luaVM);
        }
        LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 00983300 (EDI = controller, ESI = ps): "hud_update_killstreak_hud" {controller, reaper / predator /
    // chopperGunner = true for eFlags2 (+0x100) bits 2 / 4 / 8 when not remote controlling another entity (+0xbf0 is
    // 1023 or 0), infrared = true for otherFlags (+0x18) & 0x1000}.
    static void LUIX_HUD_UpdateKillstreakHUD(int controllerIndex, LuiCodPlayerState ps)
    {
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_killstreak_hud"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        bool allowed = ps.killCamEntity == 1023 || ps.killCamEntity == 0;
        if ((ps.eFlags2 & 2) != 0 && allowed)
            LUI_SetTableBool("reaper"u8, true, LUI_luaVM);
        if ((ps.eFlags2 & 4) != 0 && allowed)
            LUI_SetTableBool("predator"u8, true, LUI_luaVM);
        if ((ps.eFlags2 & 8) != 0 && allowed)
            LUI_SetTableBool("chopperGunner"u8, true, LUI_luaVM);
        if ((ps.otherFlags & 0x1000) != 0)
            LUI_SetTableBool("infrared"u8, true, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 00408ca0: 0042efe0(controller); with cgsArray, cgArray and cgArray->nextSnap: "hud_update_game_timer"
    // {timeLeft = cgsArray->gameEndTime (+0x1b8) - nextSnap->serverTime (+8)}.
    public static void LUIX_HUD_UpdateGameTimer(int controllerIndex)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        var cgs = HudE.cgsArray;
        var cg = HudE.cgArray;
        if (cgs == null || cg == null || cg.nextSnap == null)
            return;
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_game_timer"u8))
            return;
        cg.Read("cgs.gameEndTime", "hud_update_game_timer (00408ca0)");
        LUI_SetTableInt("timeLeft"u8, cgs.gameEndTime - cg.nextSnap.serverTime, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006ac580: the HUD force refresh (controller, ps, team, matchState): "hud_update_refresh" {controller}, then
    // in order team change (00983a90), weapon select (0069d580), ammo (00984370, immediate), offhand (00983400), rewards
    // (009830d0 on the controller's root), action slots (00983680), momentum (00983880, teleported), inventory weapon
    // (00983910, teleported), rounds (00983b60, not a demo jump), scores (00983bc0), CTF carriers (0069b790, forced),
    // vehicle (00982e90); the killstreak HUD (00983300) when eFlags2 & 0xe or otherFlags & 0x1000; unless eFlags2 &
    // 0x10000000 or eFlags2 & 2, "hud_force_kill_killstreak_hud" {controller}; the game timer (00408ca0).
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004031f0: 1 < the gametype setting teamCount (006c43c0(4)). The t6zm image's function in that slot (00915920)
    // is the constant 1: every Zombies HUD score path is the team path and the FFA arms (00980b20 / 00981000) never run.
    static bool LUIX_HUD_TeamBased() =>
        HudE.ModeProfile.IsZombies || 1 < HudE.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4);

    static void LUIX_HUD_ForceRefresh(int controllerIndex, LuiCodPlayerState ps, int team, LuiCodMatchState matchState)
    {
        if (HudE.ModeProfile.IsZombies)
        {
            LUIX_HUD_ForceRefreshZombies(controllerIndex, ps, team, matchState);
            return;
        }
        if (LUIX_HUD_BeginEvent(controllerIndex, "hud_update_refresh"u8))
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        LUIX_HUD_UpdateTeamChange(controllerIndex, team);
        LUIX_HUD_UpdateWeaponSelect(controllerIndex, ps, ps.weapon);
        LUIX_HUD_UpdateAmmo(ps, controllerIndex, ps.weapon, true);
        LUIX_HUD_UpdateOffhand(ps, controllerIndex);
        LUIX_HUD_UpdateRewards(ps, CStr(LUI_CoD_GetRootNameForController(controllerIndex)));
        LUIX_HUD_UpdateActionSlots(controllerIndex, ps);
        LUIX_HUD_UpdateMomentum(controllerIndex, ps, true);
        LUIX_HUD_UpdateInventoryWeapon(controllerIndex, ps, true);
        LUIX_HUD_UpdateRounds(controllerIndex, matchState, false);
        LUIX_HUD_UpdateScores(controllerIndex, team, matchState);
        LUIX_HUD_CheckCTFCarriers(controllerIndex, true);
        LUIX_HUD_UpdateVehicle(controllerIndex, ps);
        if ((ps.eFlags2 & 0x0e) != 0 || (ps.otherFlags & 0x1000) != 0)
            LUIX_HUD_UpdateKillstreakHUD(controllerIndex, ps);
        if ((ps.eFlags2 & 0x10000000) == 0 && (ps.eFlags2 & 2) == 0 &&
            LUIX_HUD_BeginEvent(controllerIndex, "hud_force_kill_killstreak_hud"u8))
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        LUIX_HUD_UpdateGameTimer(controllerIndex);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004201b0 (localClientNum, const score_s *score): finds the first scoreboard column of type 0x17
    // (matchScoreBoardData[localClientNum].scoreboardColumnTypes[0..4]) and returns score->columns[i] (+0x20 + 4*i),
    // or -1 when no column has type 0x17.
    // ---------------------------------------------------------------------------------------------------------------
    static int LUIX_HUD_GetFFAScoreValue(int localClientNum, LuiCodScore score)
    {
        int[] types = HudE.matchScoreBoardData[localClientNum].scoreboardColumnTypes;
        for (int i = 0; i < 5; ++i)
            if (types[i] == 0x17)
                return score.columns[i];
        return -1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00983d20 (EAX = clientNum, EDI = the snapshot's client score count (+0x2a1c), [esp+4] controller, [esp+8]
    // the snapshot's client scores (+0x21a28, 0x120 each)): in a team gametype (004031f0: 1 < teamCount) nothing.
    // Otherwise the local client's and the leading other client's scores (004201b0: place 2 when local is place 1,
    // else place 1) as "hud_update_scores" {controller, yourScore, enemyScore, alliesScore = 0, axisScore = 0, team = 0}.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_UpdateFFAScores(int controllerIndex, int clientNum, IReadOnlyList<LuiCodClientStateMessage> clients)
    {
        if (LUIX_HUD_TeamBased())
            return;
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        int yourScore = 0, enemyScore = 0;
        for (int i = 0; i < clients.Count; ++i)
        {
            if (clients[i].clientIndex != clientNum)
                continue;
            yourScore = LUIX_HUD_GetFFAScoreValue(localClientNum, clients[i].score);
            int targetPlace = clients[i].score.place == 1 ? 2 : 1;
            if (targetPlace > 0)
            {
                for (int j = 0; j < clients.Count; ++j)
                {
                    if (clients[j].score.place == targetPlace)
                    {
                        enemyScore = LUIX_HUD_GetFFAScoreValue(localClientNum, clients[j].score);
                        break;
                    }
                }
            }
            break;
        }
        if (!LUIX_HUD_BeginEvent(controllerIndex, "hud_update_scores"u8))
            return;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableInt("yourScore"u8, yourScore, LUI_luaVM);
        LUI_SetTableInt("enemyScore"u8, enemyScore, LUI_luaVM);
        LUI_SetTableInt("alliesScore"u8, 0, LUI_luaVM);
        LUI_SetTableInt("axisScore"u8, 0, LUI_luaVM);
        LUI_SetTableInt("team"u8, 0, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00982d10: compare the owned snapshots using the registered clip/pool mappings;
    // shared ammo must not duplicate the selected weapon's publication.
    // ---------------------------------------------------------------------------------------------------------------
    static bool LUIX_HUD_AmmoChanged(LuiCodPlayerState current, LuiCodPlayerState previous, uint oldWeapon, uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0) return false;
        if (HudQueries.IsDualWield(weapon))
        {
            uint dual = HudQueries.DualWeapon(weapon);
            if (HudQueries.AmmoInClip(previous, dual) != HudQueries.AmmoInClip(current, dual)) return true;
        }
        if (HudQueries.AmmoInClip(previous, oldWeapon) != HudQueries.AmmoInClip(current, weapon) &&
            (current.weapon == weapon || HudQueries.ClipWeapon(weapon) != HudQueries.ClipWeapon(current.weapon))) return true;
        return HudQueries.AmmoReserve(previous, oldWeapon) != HudQueries.AmmoReserve(current, weapon) &&
            (current.weapon == weapon || HudQueries.PoolWeapon(weapon) != HudQueries.PoolWeapon(current.weapon));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009844f0 (EAX = current, [esp+4] controller, [esp+8] previous): selectedChanged = the selected weapon (+0x1b8)
    // differs; per held weapon (+0x248, 15): a different weapon marks the offhands changed; the same weapon with
    // changed ammo (00982d10: false at once for weapon 0 / index 0) marks offhands (WeaponDef offhandSlot != 0), the
    // selected weapon's ammo, or the other weapons. Then 0069d580 when selectedChanged, 00984370 (immediate =
    // selectedChanged) when the selected ammo changed (selectedChanged counts), 00983400 for the offhands, 009830d0 +
    // 00983680 for the others.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_CheckWeapons(int controller, LuiCodPlayerState current, LuiCodPlayerState previous)
    {
        bool selectedChanged = previous.weapon != current.weapon;
        bool ammoChanged = selectedChanged, offhandChanged = false, otherChanged = false;
        for (int i = 0; i != 15; ++i)
        {
            uint oldWeapon = previous.heldWeapons[i], weapon = current.heldWeapons[i];
            if (oldWeapon != weapon)
            {
                offhandChanged = true;
                continue;
            }
            if (weapon == 0 || (weapon & 0xff) == 0)
                continue;   // 00982d10: no ammo change for weapon 0
            if (!LUIX_HUD_AmmoChanged(current, previous, oldWeapon, weapon)) continue;
            uint def = LUIX_HUD_WeaponDef(weapon);
            if (HudMemory.I32(def + Loader.L.WeaponDef.offhandSlot) != 0) offhandChanged = true;
            else if (current.weapon == weapon) ammoChanged = true;
            else otherChanged = true;
        }
        if (selectedChanged)
            LUIX_HUD_UpdateWeaponSelect(controller, current, current.weapon);
        if (ammoChanged)
            LUIX_HUD_UpdateAmmo(current, controller, current.weapon, selectedChanged);
        if (offhandChanged)
            LUIX_HUD_UpdateOffhand(current, controller);
        if (otherChanged)
        {
            LUIX_HUD_UpdateRewards(current, CStr(LUI_CoD_GetRootNameForController(controller)));
            LUIX_HUD_UpdateActionSlots(controller, current);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00983e90 (ESI = current, [esp+4] controller, [esp+8] previous): per action slot (4): a changed type
    // (+0x550), or for type 1 a changed specified weapon (+0x560) / for type 2 a changed selected weapon, or changed ammo
    // of the slot's weapon (type 1: the specified weapon, else the held weapon of the same index; BG_GetAmmoInClip and
    // BG_GetTotalAmmoReserve of both states) republishes the rewards and action slots (and, when the type did not
    // change, the slot ammo 00983590) and stops.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUIX_HUD_CheckActionSlots(int controller, LuiCodPlayerState current, LuiCodPlayerState previous)
    {
        for (int slot = 0; slot != 4; ++slot)
        {
            int type = current.actionSlotType[slot];
            int oldType = previous.actionSlotType[slot];
            bool typeChanged = type != oldType;
            uint weapon = type == 1 ? current.actionSlotWeapon[slot] : current.heldWeapons[slot];
            uint oldWeapon = oldType == 1 ? previous.actionSlotWeapon[slot] : previous.heldWeapons[slot];
            bool changed = typeChanged;
            if (!changed && type == 1) changed = weapon != oldWeapon;
            if (!changed && type == 2) changed = current.weapon != previous.weapon;
            if (!changed) changed = HudAmmoInClip(current, weapon) != HudAmmoInClip(previous, oldWeapon) ||
                HudAmmoReserve(current, weapon) != HudAmmoReserve(previous, oldWeapon);
            if (!changed) continue;
            LUIX_HUD_UpdateRewards(current, CStr(LUI_CoD_GetRootNameForController(controller)));
            LUIX_HUD_UpdateActionSlots(controller, current);
            if (!typeChanged) LUIX_HUD_UpdateActionSlotsAmmo(controller, current);
            return;
        }
    }

    // t6mp 00983590: compact one-based array with original zero-based slotIndex.
    static void LUIX_HUD_UpdateActionSlotsAmmo(int controller, LuiCodPlayerState ps)
    {
        if (!LUIX_HUD_BeginEvent(controller, "hud_update_actionslots_ammo"u8)) return;
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        int outputIndex = 1;
        for (int slot = 0; slot < 4; ++slot)
        {
            if (ps.actionSlotType[slot] != 1) continue;
            uint weapon = ps.actionSlotWeapon[slot];
            int ammo = (weapon & 0xff) != 0 && (weapon != 0 || Array.IndexOf(ps.heldWeapons, weapon) >= 0)
                ? HudQueries.WeaponAmmo(ps, weapon) : 0;
            LUIX_HUD_BeginIndexedTable(outputIndex++);
            LUI_SetTableInt("ammo"u8, ammo, LUI_luaVM);
            LUI_SetTableInt("slotIndex"u8, slot, LUI_luaVM);
            hks_settable_idx(LUI_luaVM, -3);
        }
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 00983ff0 (controller, previous, current): eFlags2 (+0x100) & 0xe or otherFlags (+0x18) & 0x1000 changed ->
    // 00983300; with cgArray, current eFlags2 & 0xe, cg->inKillCam (+0x69928) and a changed killCamEntity (+0xbf0) ->
    // 00983300 again.
    static void LUIX_HUD_CheckKillstreakHUD(int controller, LuiCodPlayerState previous, LuiCodPlayerState current)
    {
        uint flags2 = previous.eFlags2 ^ current.eFlags2, other = previous.otherFlags ^ current.otherFlags;
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var cg = HudE.cgArray;
        if ((flags2 & 0xe) != 0 || (other & 0x1000) != 0)
            LUIX_HUD_UpdateKillstreakHUD(controller, current);
        if (cg != null && (current.eFlags2 & 0xe) != 0 && cg.inKillCam != 0 &&
            current.killCamEntity != previous.killCamEntity)
            LUIX_HUD_UpdateKillstreakHUD(controller, current);
    }

    // t6mp 00984080 (EAX = next matchState, [esp+4] controller, [esp+8] team, [esp+0xc] snap matchState, [esp+0x10]
    // teleported): in a team gametype (004031f0), unless teleported, nothing when teamScores[0..8] (+0x34) are unchanged;
    // then the scores publication of 00983bc0.
    static void LUIX_HUD_CheckScores(int controller, int team, LuiCodMatchState next, LuiCodMatchState snap, bool teleported)
    {
        if (!LUIX_HUD_TeamBased())
            return;
        if (!teleported)
        {
            bool changed = false;
            for (int i = 0; i <= 8 && !changed; ++i)
                changed = snap.teamScores[i] != next.teamScores[i];
            if (!changed)
                return;
        }
        LUIX_HUD_UpdateScores(controller, team, next);
    }

    // t6mp 00984210 (EAX = next->numClients, ESI = next's client scores, [esp+4] controller, [esp+8] clientNum,
    // [esp+0xc] snap's client scores, [esp+0x10] teleported): in a team gametype nothing; otherwise when teleported or
    // any client's score.columns[0] (+0xec) differs from snap, calls LUIX_HUD_UpdateFFAScores (00983d20).
    static void LUIX_HUD_CheckFFAScores(int controllerIndex, int clientNum, IReadOnlyList<LuiCodClientStateMessage> nextClients, IReadOnlyList<LuiCodClientStateMessage> snapClients, bool teleported)
    {
        if (LUIX_HUD_TeamBased())
            return;
        if (!teleported)
        {
            bool changed = false;
            for (int i = 0; i < nextClients.Count; ++i)
            {
                int prev = i < snapClients.Count ? snapClients[i].score.columns[0] : 0;
                if (nextClients[i].score.columns[0] != prev)
                {
                    changed = true;
                    break;
                }
            }
            if (!changed)
                return;
        }
        LUIX_HUD_UpdateFFAScores(controllerIndex, clientNum, nextClients);
    }

    /// <summary>t6mp 0342aa4c: the team-change latch of 00984260 (the last infoValid of the local clientinfo).</summary>
    static int s_hudLastInfoValid;

    // t6mp 00984260 (EAX = cgArray, [esp+4] controller): with cgArray and nextSnap: info = clientinfo[cg->clientNum];
    // when info.infoValid: the team change (00983a90, info.team) unless the latch was set and team == oldteam (+0x30);
    // the latch = info.infoValid (0 when invalid).
    static void LUIX_HUD_CheckTeamChange(int controller)
    {
        var cg = HudE.cgArray;
        if (cg == null || cg.nextSnap == null)
            return;
        var info = cg.clientinfo[cg.clientNum];
        int valid = 0;
        if (info.infoValid)
        {
            if (s_hudLastInfoValid == 0 || info.team != info.oldteam)
                LUIX_HUD_UpdateTeamChange(controller, info.team);
            valid = 1;
        }
        s_hudLastInfoValid = valid;
    }

    // t6mp 009842c0 (EDI = previous, ESI = current, [esp+4] controller): entering or leaving a vehicle (eFlags +0xfc &
    // 0x4000), a changed viewlocked entity (+0x474) or client number -> 00982e90; with cgArray, current in a vehicle,
    // cg->inKillCam (+0x69928) and a changed killCamEntity -> 00982e90 again.
    static void LUIX_HUD_CheckVehicle(int controller, LuiCodPlayerState previous, LuiCodPlayerState current)
    {
        bool entered = (previous.eFlags & 0x4000) == 0 && (current.eFlags & 0x4000) != 0;
        bool left = (previous.eFlags & 0x4000) != 0 && (current.eFlags & 0x4000) == 0;
        if (entered || left || previous.viewlockedEntNum != current.viewlockedEntNum || previous.clientNum != current.clientNum)
            LUIX_HUD_UpdateVehicle(controller, current);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var cg = HudE.cgArray;
        if (cg != null && (current.eFlags & 0x4000) != 0 && cg.inKillCam != 0 &&
            current.killCamEntity != previous.killCamEntity)
            LUIX_HUD_UpdateVehicle(controller, current);
    }

    // t6mp 00982e00 (EAX = controller, [esp+4] previous, [esp+8] current): with cgArray and nextSnap, when pm_type (+4)
    // becomes 6 (the intermission) and the local client's menu type (00589ba0) is not 8 / 9 / 10: 005c4c80 (Menus_CloseAll
    // of uiDC 006d6970, then UI_SetActiveMenu(lcn, 0)), cg.selectedGamerIndex (+0x6957c) = 0 and UI_SetActiveMenu(lcn, 8):
    // the scoreboard opens for the end of the match.
    static void LUIX_HUD_CheckSpectatorTransition(int controller, LuiCodPlayerState previous, LuiCodPlayerState current)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var cg = HudE.cgArray;
        if (cg == null || cg.nextSnap == null)
            return;
        if (previous.pm_type == 6 || current.pm_type != 6)
            return;
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (HudE.currentMenuType is 8 or 9 or 10)
            return;
        var client = HudE.PartyClient ?? throw new HksTrapException(0x005c2cb0,
            "LUIX_HUD_CheckSpectatorTransition: UI_SetActiveMenu has no client host");
        client.UI_CloseAllMenus(localClientNum);                 // 005c4c80
        cg.selectedGamerIndex = 0;
        client.UI_SetActiveMenu(localClientNum, 8);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00580110 (lcn, wasDemoJump), called by the cgame's snapshot transition (00649ee1). With nextSnap's snapFlags
    // & 0x10 set nothing (not even the copy). The first snapshot (snap == nextSnap) or one after a snapFlags & 0x10
    // snapshot is a force refresh (006ac580) followed by the FFA scoreboard publication (00983d20). Later snapshots
    // publish what changed against the previous UI player state (cg +0x4ae78): teleported = cg +0x80b4c or a changed
    // client number (then the "hud_refresh" system is requested, 005e7bf0(controller, 5)); the weapons (009844f0), the
    // action slots (00983e90), the momentum (00983880), the inventory weapon (00983910), the killstreak HUD (00983ff0),
    // the rounds played (00983b60), the team scores (00984080), the FFA scores (00984210), the team (00984260), the CTF
    // carriers (0069b790), the vehicle (009842c0), the spectator transition (00982e00), the objectives (00982b40), and
    // the team change once more when teleported. Then the previous UI player state is the current one (memcpy 0x2a08).
    // ---------------------------------------------------------------------------------------------------------------
    public static void CG_UpdateHUD(int localClientNum, bool wasDemoJump)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        var cg = HudCg();
        LuiCodSnapshot next = HudNextSnap(cg);
        LuiCodSnapshot snap = cg.snap ?? throw new HksTrapException(0x00580131, "CG_UpdateHUD: cg->snap is NULL (retail dereferences it)");
        LuiCodPlayerState current = next.ps, previous = cg.lastUIPlayerState;
        int team = cg.clientinfo[current.clientNum].team;
        if ((next.snapFlags & 0x10) != 0)
            return;
        if (ReferenceEquals(snap, next) || (snap.snapFlags & 0x10) != 0)
        {
            LUIX_HUD_ForceRefresh(controller, current, team, next.matchState);
            LUIX_HUD_UpdateFFAScores(controller, current.clientNum, next.clients);
        }
        else
        {
            bool teleported = cg.playerTeleported || previous.clientNum != current.clientNum;
            if (teleported)
                LUI_CoD_SystemNeedsUpdate(controller, 5);
            LUIX_HUD_CheckWeapons(controller, current, previous);
            LUIX_HUD_CheckActionSlots(controller, current, previous);
            if (previous.momentum != current.momentum)
                LUIX_HUD_UpdateMomentum(controller, current, teleported);
            if (previous.inventoryWeapon != current.inventoryWeapon)
                LUIX_HUD_UpdateInventoryWeapon(controller, current, teleported);
            LUIX_HUD_CheckKillstreakHUD(controller, previous, current);
            if (snap.matchState.roundsPlayed != next.matchState.roundsPlayed)
                LUIX_HUD_UpdateRounds(controller, next.matchState, wasDemoJump);
            LUIX_HUD_CheckScores(controller, team, next.matchState, snap.matchState, teleported);
            LUIX_HUD_CheckFFAScores(controller, current.clientNum, next.clients, snap.clients, teleported);
            LUIX_HUD_CheckTeamChange(controller);
            LUIX_HUD_CheckCTFCarriers(controller, false);
            LUIX_HUD_CheckVehicle(controller, previous, current);
            // t6zm 00413ab0 has no spectator transition call (t6mp 00982e00).
            if (!HudE.ModeProfile.IsZombies)
                LUIX_HUD_CheckSpectatorTransition(controller, previous, current);
            // 00982b40: the objectives (ps +0x5ec.., 32 x 0x30) are not modelled: zero in both states, so no comparison
            // differs and no "new_objective" / "objective_update_%s" event is sent.
            // t6zm 00413c47..00413c71: a change of the allies / axis team scores or of sideHasMeat publishes the zombie
            // scoreboard.
            if (HudE.ModeProfile.IsZombies && (snap.matchState.teamScores[1] != next.matchState.teamScores[1] ||
                snap.matchState.teamScores[2] != next.matchState.teamScores[2] ||
                LUIX_HUD_SideHasMeat(snap.matchState) != LUIX_HUD_SideHasMeat(next.matchState)))
                LUIX_HUD_UpdateScoreboardZombie(controller, team, next.matchState);
            if (teleported)
                LUIX_HUD_UpdateTeamChange(controller, team);
        }
        previous.CopyFrom(current);
    }

    // ===========================================================================================================
    // t6mp 00972f90: Engine.ForceHUDRefresh([controller]) (disassembly 00972f90..0097301c): controller = the primary
    // controller (00576cc0), or argument 1 when it is the only argument and a number; 0042efe0(controller). Then
    // (cgArray and its nextSnap dereferenced unchecked) unless nextSnap->snapFlags & 0x10: 006ac580(controller,
    // &nextSnap->ps, cg->bgs.clientinfo[cg->clientNum].team, &nextSnap->matchState). Returns 0.
    // ===========================================================================================================
    // t6mp 00972db0 / 005d48f0: low-byte weapon index, then case-sensitive type-name comparison.
    static readonly string[] HudWeaponTypeNames = ["bullet", "grenade", "projectile", "binoculars", "gas", "bomb", "mine", "melee", "riotshield"];
    static uint HudBindingWeapon(uint L)
    {
        uint arg = LUI_ArgObj(L, 1);
        return unchecked((byte)(arg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg))) : 0));
    }

    [LuiCodFunction(0x00972db0)]
    public static int LUI_CoD_LuaCall_IsWeaponType(uint L)
    {
        uint def = LUIX_HUD_WeaponDef(HudBindingWeapon(L));
        if (def == 0) throw new HksTrapException(0x005846f0, "IsWeaponType: registered weapon definition unavailable");
        int type = HudMemory.I32(def + Loader.L.WeaponDef.weapType);
        if ((uint)type >= HudWeaponTypeNames.Length) throw new HksTrapException(0x005d48f0, "IsWeaponType: invalid authored weapon type");
        uint arg = LUI_ArgObj(L, 2);
        uint requested = arg == 0 ? 0 : hks_tolstring(L, arg, out _);
        bool matches = requested != 0 && HksVm.Current.Memory.CString(requested).SequenceEqual(
            System.Text.Encoding.ASCII.GetBytes(HudWeaponTypeNames[type]));
        hks_pushboolean(L, matches ? 1 : 0);
        return 1;
    }

    // t6mp 00972e50: same low-byte lookup, DWORD WeaponDef::overheatWeapon (+0x48).
    [LuiCodFunction(0x00972e50)]
    public static int LUI_CoD_LuaCall_IsOverheatWeapon(uint L)
    {
        uint def = LUIX_HUD_WeaponDef(HudBindingWeapon(L));
        if (def == 0) throw new HksTrapException(0x005846f0, "IsOverheatWeapon: registered weapon definition unavailable");
        hks_pushboolean(L, HudMemory.I32(def + Loader.L.WeaponDef.overheatWeapon) != 0 ? 1 : 0);
        return 1;
    }

    // t6mp 0097f8f0; recovered lui_cod_functions_hud.cpp:53. Range names are case-sensitive.
    [LuiCodFunction(0x0097f8f0)]
    public static int LUI_CoD_LuaCall_GetIString(uint L)
    {
        uint indexArg = LUI_ArgObj(L, 1), rangeArg = LUI_ArgObj(L, 2);
        int index = indexArg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(indexArg))) : 0;
        uint range = rangeArg != 0 ? hks_tolstring(L, rangeArg, out _) : 0;
        if (range == 0) return 0;
        ReadOnlySpan<byte> name = HksVm.Current.Memory.CString(range);
        int rangeBase;
        if (name.SequenceEqual("CS_LOCALIZED_STRINGS"u8)) rangeBase = 0x1e8;
        else if (name.SequenceEqual("CS_SCRIPT_MENUS"u8)) rangeBase = 0x80a;
        else return 0;
        // The managed configstring table always owns a value (including its shared empty string).
        hks_pushlstring(L, HudE.gameState.Get(rangeBase + index));
        return 1;
    }

    // PC retail maps the optional controller, then calls the one-byte RET at 00909e90.
    // Recovered lui_cod_seam_client.cpp:1069 / :1646: no PC streaming side effect.
    [LuiCodFunction(0x009775b0)]
    public static int LUI_CoD_LuaCall_StreamTouchWeaponTextures(uint L)
    {
        uint arg = LUI_ArgObj(L, 1);
        int controller = arg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg))) : 0;
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        return 0;
    }

    [LuiCodFunction(0x00977600)]
    public static int LUI_CoD_LuaCall_StreamSetCustomClass(uint L)
    {
        uint controllerArg = LUI_ArgObj(L, 1), classArg = LUI_ArgObj(L, 2);
        int controller = controllerArg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(controllerArg))) : 0;
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        _ = classArg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(classArg))) : 0;
        return 0;
    }

    [LuiCodFunction(0x00972f90)]
    public static int LUI_CoD_LuaCall_ForceHUDRefresh(uint L)
    {
        int controllerIndex = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        uint b = HksVm.Current.Memory.U32(L + HL.lua_State.@base);
        uint top = HksVm.Current.Memory.U32(L + HL.lua_State.top);
        if (((top - b) & ~7u) == 8 && b < top && lui_cod_isnumber_obj(L, b))
            controllerIndex = hks_ftoi_trunc(hks_tonumber_obj(L, getobj(b)));
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        var cg = HudCg();
        LuiCodSnapshot next = HudNextSnap(cg);
        if ((next.snapFlags & 0x10) == 0)
            LUIX_HUD_ForceRefresh(controllerIndex, next.ps, cg.clientinfo[cg.clientNum].team, next.matchState);
        return 0;
    }
}

/// <summary>Read-only shared weapon queries over the client's owned snapshot; never server memory.</summary>
internal interface ILuiCodHudWeaponQueries
{
    int AmmoInClip(LuiCodPlayerState ps, uint weapon);
    int AmmoReserve(LuiCodPlayerState ps, uint weapon);
    int WeaponAmmo(LuiCodPlayerState ps, uint weapon);
    int ClipSize(uint weapon);
    bool IsDualWield(uint weapon);
    uint DualWeapon(uint weapon);
    uint AltWeapon(uint weapon);
    uint ClipWeapon(uint weapon);
    uint PoolWeapon(uint weapon);
    bool IsWeaponValid(LuiCodPlayerState ps, uint weapon);
    bool HasAttachment(uint weapon, int attachmentType);
}

internal sealed partial class LuiCodEngine
{
    public ILuiCodHudWeaponQueries? HudWeaponQueries;
}
