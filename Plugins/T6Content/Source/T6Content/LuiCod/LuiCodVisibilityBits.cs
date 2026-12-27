using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// sharedUiInfo.visibilityBits (t6mp 029862a0): the 64 HUD visibility bits (ui/t6/hud/visibilitybits.lua names them:
// BIT_HUD_VISIBLE 0 .. BIT_IS_PLAYER_IN_AFTERLIFE 63) the cgame recomputes every frame (006ad2f0, from
// CG_DrawActiveFrame 0055c9c0 at 0055d56e, which CL_CGameRendering 007ee410 calls) and publishes as the LUI events
// "hud_update_bit_<n>" (006f0260) when they change; the HUD's Lua reads them with UIExpression.IsVisibilityBitSet.
// C# transcription of the t6mp disassembly (no reference transcription exists), every helper with its banner.
// The cgame state is the model's (LuiCodCgame*.cs); the port does not predict, so predictedPlayerState is the
// snapshot's player state, with current prediction supplied by the game before layout.
// ============================================================================
internal static partial class LuiCod
{
    static LuiCodEngine VisE => LuiCodEngine.Current;

    // t6mp 0052fba0: the bit is set in visibilityBits[lcn] (1ULL << bit through __allshl 00a777f0).
    static bool UI_IsVisibilityBitSet_desc(int localClientNum, int bit)
    {
        ulong mask = (bit & 0xff) >= 64 ? 0 : 1UL << (bit & 0xff);
        return (VisE.visibilityBits[localClientNum] & mask) != 0;
    }

    // t6mp 004dede0: clears the bit in visibilityBits[lcn].
    static void UI_ClearVisibilityBit_desc(int localClientNum, int bit)
    {
        ulong mask = (bit & 0xff) >= 64 ? 0 : 1UL << (bit & 0xff);
        VisE.visibilityBits[localClientNum] &= ~mask;
    }

    // All metadata uses the same owned, registered zone table as the HUD and game.
    static uint VisVariant(uint weapon, uint address)
    {
        uint variant = VisE.Weapons.BG_GetWeaponVariantDef(weapon);
        if (variant == 0)
            throw new HksTrapException(address, $"bg_weaponVariantDefs[{weapon & 255}] is NULL (retail dereferences it)");
        return variant;
    }
    static uint VisWeaponDef(uint weapon, uint address) =>
        VisE.Assets!.Database.Memory.U32(VisVariant(weapon, address) + Loader.L.WeaponVariantDef.weapDef);

    // t6mp 00625770, including offhand and melee state branches.
    internal static uint VisViewmodelWeapon(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        cg.Read("predictedPlayerState.weaponstate", "BG_GetViewmodelWeaponIndex (00625770)");
        if ((ps.weapFlags & 2) != 0 && ps.weaponstate >= 0x16 && ps.weaponstate <= 0x1d)
            return ps.offHandWeapon;
        if ((ps.weaponstate == 0x13 || ps.weaponstate == 0x14) && !VisUseAsMelee(ps.weapon))
            return ps.meleeWeapon;
        return ps.weapon;
    }
    static bool VisUseAsMelee(uint weapon)
    {
        var z = VisE.Assets!.Database.Memory;
        uint def = VisWeaponDef(weapon, 0x005ecac0);
        if (z.U8(def + Loader.L.WeaponDef.bHasBayonet) != 0 || z.U8(def + Loader.L.WeaponDef.bUseAsMelee) != 0)
            return true;
        foreach (uint attachment in VisE.Weapons.BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0) break;
            if (z.U8(attachment + Loader.L.WeaponAttachment.bUseAsMelee) != 0) return true;
        }
        return false;
    }
    // t6mp 00449d90: variant perks, then leading attachments, ending at the first NULL.
    internal static bool VisWeaponHasPerk(uint weapon, int perk)
    {
        var z = VisE.Assets!.Database.Memory;
        uint bit = 1u << (perk & 31), word = (uint)(perk >> 5) * 4;
        if ((z.U32(VisVariant(weapon, 0x00449d90) + 0x248 + word) & bit) != 0) return true;
        foreach (uint attachment in VisE.Weapons.BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0) break;
            if ((z.U32(attachment + 0xfc + word) & bit) != 0) return true;
        }
        return false;
    }

    // t6mp 00661230: leading unique holes inherit unique zero; third field retains NULL.
    static uint[] VisAttachmentUniques(uint weapon)
    {
        var z = VisE.Assets!.Database.Memory;
        uint table = z.U32(VisVariant(weapon, 0x00661230) + Loader.L.WeaponVariantDef.attachmentUniques);
        uint first = z.U32(table);
        uint[] selected = new uint[3];
        uint third = (weapon >> 20) & 63, second = (weapon >> 14) & 63, primary = (weapon >> 8) & 63;
        if (third != 0) { selected[0] = selected[1] = first; selected[2] = z.U32(table + third * 4); }
        if (second != 0) { selected[0] = first; selected[1] = z.U32(table + second * 4); if (selected[1] == 0) selected[1] = first; }
        if (primary != 0) { selected[0] = z.U32(table + primary * 4); if (selected[0] == 0) selected[0] = first; }
        return selected;
    }
    // t6mp 0068fc50 / 006e3e30: first differing unique property, otherwise base.
    static uint VisOverlayProperty(uint weapon, uint uniqueOffset, uint baseValue)
    {
        var z = VisE.Assets!.Database.Memory;
        uint variant = VisVariant(weapon, 0x0068fc50);
        uint first = z.U32(z.U32(variant + Loader.L.WeaponVariantDef.attachmentUniques));
        if (first != 0)
            foreach (uint unique in VisAttachmentUniques(weapon))
            {
                if (unique == 0) break;
                uint value = z.U32(unique + uniqueOffset);
                if (value != z.U32(first + uniqueOffset)) return value;
            }
        return baseValue;
    }
    // t6mp 004debe0 / 006b4b80: first leading attachment differing from default.
    static float VisZoomFraction(uint weapon, bool entering)
    {
        var z = VisE.Assets!.Database.Memory;
        uint offset = entering ? 0x44u : 0x48u;
        foreach (uint attachment in VisE.Weapons.BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0) break;
            float value = z.F32(attachment + offset);
            if (value != z.F32(VisE.Weapons.bg_weaponAttachmentDefault + offset)) return value;
        }
        return z.F32(VisVariant(weapon, 0x004debe0) + (entering ? 0x230u : 0x234u));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fb580 (ps): guided missile view: eFlags2 & 0x40000, or the view weapon's guidedMissileType (+0x770) 6 with
    // fWeaponPosFrac (+0x1e0) >= 0.5 (00bd2234); then fWeaponPosFrac >= 0.95 (00be7834) or viewlocked_entNum (+0x474)
    // != 1023. Else false.
    // ---------------------------------------------------------------------------------------------------------------
    static bool CG_GuidedMissileView_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        cg.Read("predictedPlayerState.fWeaponPosFrac", "the visibility bits (006fb580)");
        bool candidate = (ps.eFlags2 & 0x40000) != 0;
        if (!candidate)
        {
            uint def = VisWeaponDef(ps.weapon, 0x006fb598);
            candidate = VisE.Assets!.Database.Memory.I32(def + (uint)Loader.L.WeaponDef.guidedMissileType) == 6 &&
                        ps.fWeaponPosFrac >= 0.5f;
        }
        if (!candidate)
            return false;
        cg.Read("predictedPlayerState.viewlocked_entNum", "the visibility bits (006fb580)");
        return ps.fWeaponPosFrac >= 0.95f || ps.viewlockedEntNum != 1023;
    }

    // t6mp 006715d0 (lcn): remote missile: predicted eFlags2 & 0x10000000 and viewlocked_entNum != 1023 with that
    // entity's centity valid and either ET_MISSILE (4) or its weapon a guided missile type 2.
    static bool CG_RemoteMissileView_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        if ((ps.eFlags2 & 0x10000000) == 0)
            return false;
        if ((ushort)ps.viewlockedEntNum == 0x3ff)
            return false;
        int entNum = ps.viewlockedEntNum;
        if ((uint)entNum < (uint)cg.clientEntities.Length)
        {
            var cent = cg.clientEntities[entNum];
            if (cent.nextStateType == 4)
                return true;
            if (cent.nextStateWeapon != 0)
            {
                uint variant = VisE.Weapons.BG_GetWeaponVariantDef(cent.nextStateWeapon);
                if (variant != 0)
                {
                    uint def = VisE.Assets!.Database.Memory.U32(variant + Loader.L.WeaponVariantDef.weapDef);
                    if (def != 0 && VisE.Assets.Database.Memory.I32(def + (uint)Loader.L.WeaponDef.guidedMissileType) == 2)
                        return true;
                }
            }
        }
        return false;
    }

    // t6mp 0065ed00 (ps): (signed byte ps +0x100 & 0x10) >> 4.
    static bool VisEFlags2Bit4(LuiCodPlayerState ps) => (ps.eFlags2 & 0x10) != 0;

    // t6mp 00513c00 (lcn): 006715d0, or eFlags2 & 8, or linkFlags & 4; with eFlags2 & 0x10000000 and viewlocked !=
    // 1023 the viewlocked entity is a remote-controlled vehicle (RC-XD / AGR / Dragonfire); else false.
    static bool CG_RemoteControlView_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        if (CG_RemoteMissileView_desc(cg, ps))
            return true;
        if ((ps.eFlags2 & 8) != 0 || (ps.linkFlags & 4) != 0)
            return true;
        if ((ps.eFlags2 & 0x10000000) == 0)
            return false;
        return (ushort)ps.viewlockedEntNum != 0x3ff;
    }

    // t6mp 006208e0 (cg_compass.cpp:1787): predictedPlayerState.locationSelectionInfo (cg +0x48558) != 0,
    // forced false while migrating (clientUIActives[0] +0x10 == clientMigrationState != 0).
    internal static bool CG_IsSelectingLocation_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        if (ps.locationSelectionInfo == 0)
            return false;
        return VisE.clientMigrationState == 0;
    }

    // t6mp 004bc3e0: a flash: cg +0x69890 - cg->time + cg +0x69894 > 0 and the shock parameters' (+0x6988c) +0x10 == 1.
    internal static bool CG_IsFlashed_desc(LuiCodCgame cg)
    {
        cg.Read("cg.shellShock", "the visibility bits (004bc3e0)");
        if (cg.shellShockStartTime_desc - cg.time + cg.shellShockDuration_desc <= 0)
            return false;
        throw new HksTrapException(0x004bc3fe, "the shell-shock parameters (cg +0x6988c) are not modelled");
    }

    // t6mp 004e14a0: cg->snap's player state: perk 26 (ps +0x548 bit 26) or its view weapon's perk 26: false;
    // else ps +0x5dc >= 0.25 (00c65f9c).
    internal static bool CG_IsFlashedByTactical_desc(LuiCodCgame cg)
    {
        LuiCodSnapshot snap = cg.snap ?? throw new HksTrapException(0x004e14a7, "cg->snap is NULL (retail dereferences it)");
        cg.Read("predictedPlayerState.perks", "the visibility bits (004e14a0)");
        if (((snap.ps.perks[0] >> 0x1a) & 1) != 0)
            return false;
        if (VisWeaponHasPerk(VisViewmodelWeapon(cg, snap.ps), 0x1a))
            return false;
        cg.Read("ps.float5dc", "the visibility bits (004e14a0)");
        return !(0.25f > snap.ps.float5dc_desc);
    }

    // t6mp 0043f000: predictedPlayerState +0x84 byte | cg +0x4809c byte (the third-person view).
    static bool CG_IsThirdPerson_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        cg.Read("cg.thirdPerson", "the visibility bits (0043f000)");
        return (ps.thirdPerson_desc | cg.renderingThirdPerson_desc) != 0;
    }

    // t6mp 00522e30 (lcn): key catcher 8 (clientUIActives[0] +4) or the controller's LUI "UI active" byte
    // (034263b9 + controller * 0x24, 00499a70).
    static bool CG_IsUIActive_desc(int localClientNum)
    {
        if ((VisE.keyCatchers & 8) != 0)
            return true;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        return LUI_CoD_ControllerInputByte(controller, ControllerInput_uiActive) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0043f390 (cg, &frac): the ADS fraction of a scoped view weapon: none (false) when neither 0068fc50 nor
    // 006e3e30 gives the weapon a scope overlay, or when fWeaponPosFrac (+0x1e0) is 0; otherwise the zoom fraction
    // (004debe0 / 006b4b80), selected by the client ADS transition direction.
    // t6mp 006a4a40 (lcn): connection state < CA_ACTIVE: false; the turret's weapon (004db970: eFlags & 0x300 with
    // ps +0x518 and its entity) with its scope overlay (006e3e30); else 0043f390.
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool CG_IsScoped_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        var host = RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set");
        if (host.ClientConnectionState < 10)
            return false;
        if ((ps.eFlags & 0x300) != 0)
            throw new HksTrapException(0x004db984, "the turret's weapon (ps +0x518, its entity) is not modelled");
        uint weapon = VisViewmodelWeapon(cg, ps);
        var z = VisE.Assets!.Database.Memory;
        uint variant = VisVariant(weapon, 0x0043f390), def = VisWeaponDef(weapon, 0x0043f390);
        uint reticle = VisOverlayProperty(weapon, 0xcc, z.U32(def + 0x594));
        if (reticle == 0 && VisOverlayProperty(weapon, 0xc4, z.U32(variant + 0x254)) == 0) return false;
        if (ps.fWeaponPosFrac == 0.0f) return false;
        float fraction = VisZoomFraction(weapon, cg.positionToAds);
        float zoom = ps.fWeaponPosFrac - (1.0f - fraction);
        if (zoom > 0.0f) zoom /= fraction;
        return zoom > 0.01f;
    }

    // t6mp 006aaf90: the view weapon (00625770) is nonzero, fWeaponPosFrac == 1.0 and its def +0x598 == 1.
    internal static bool CG_IsADSJavelin_desc(LuiCodCgame cg, LuiCodPlayerState ps)
    {
        uint weapon = VisViewmodelWeapon(cg, ps);
        if ((weapon & 0xff) == 0)
            return false;
        return ps.fWeaponPosFrac == 1.0f && VisE.Assets!.Database.Memory.I32(VisWeaponDef(weapon, 0x006aafc9) + 0x598) == 1;
    }

    // t6mp 00731360: the renderer's extra-cam state (043c761c && 03a4789c). The Ferrite renderer has no extra cam:
    // false. t6mp 006b0db0 (lcn): 00731360, then CA_ACTIVE and 00561090 or cg +0x64a20 or the dvar 0345573c: false
    // without the extra cam.
    static bool CG_ExtraCamActive_desc() => false;

    // t6mp 00618f10: a demo is playing (00510790) and the demo's camera mode ... : false outside a demo.
    static bool CG_DemoFreeCamera_desc()
    {
        if (!VisE.demoPlaying)
            return false;
        throw new HksTrapException(0x00618f1c, "the demo camera tests (demo playback) are not transcribed");
    }

    // ===============================================================================================================
    // t6mp 006ad2f0: the visibility bits of lcn (disassembly 006ad2f0..006adc6d). previous = bits[lcn]; bits = 0.
    // Nothing more unless connection state == CA_ACTIVE, clientUIActives flags bit 5 (the cgame runs), cgArray and
    // nextSnap. Then, in t6mp order:
    //   bits = cg +0x68958 << 4 | clientinfo[cg->clientNum] +0x65c | forced bits (029862a8);
    //   58 pm_type >= 10 (dead); 30 006fb580; 59 006715d0; 52 0065ed00; 30 00513c00; 23 inKillCam; 24 006208e0;
    //   25 004bc3e0 || 004e14a0; 38 + 55 otherFlags bit 6 without eFlags2 0x10000000 or linkFlags 4; 56 0043f000;
    //   26 00522e30; 27 otherFlags & 0x1a; 49 & 0x10; 50 & 2; 63 & 0x20; 28 006a4a40 with guidedMissileType != 6;
    //   29 eFlags & 0x4000; 31 the (selected or current) weapon's fuelTankWeapon; 32 an active location selection;
    //   35 006aaf90; 37 006b0db0; 38 / 36 the extra cam tests; the team bit 40..43 (none without infoValid: 40);
    //   44 compass visible (not hardcore (13), or a radar flag, or 1); 45 ui_hud_showobjicons; 44 cleared by
    //   00513c00 / 0065ed00; zombies' 44 / 62 perks (bit 54); 48 ui_hud_obituaries; 46 the scoreboard menu; 51
    //   wagermatchhud; 33 / 34 / 21 / 22 / 19 / 20 the demo bits; 47 popups visible. Then 006f0260 publishes the
    //   changes.
    // ===============================================================================================================
    public static void CG_UpdateVisibilityBits_desc(int localClientNum)
    {
        var e = VisE;
        ulong previous = e.visibilityBits[localClientNum];
        e.visibilityBits[localClientNum] = 0;
        var host = RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set");
        if (host.ClientConnectionState != 10)
            return;
        if ((e.clientUIActiveFlags >> 5 & 1) == 0)
            return;
        var cg = e.cgArray;
        if (cg == null || cg.nextSnap == null)
            return;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        bool killcam = false, uiActive = false, spectatingClient = false, teamRadar = false;
        ulong bits;
        void Set(int bit) => bits |= 1UL << bit;

        cg.Read("cg.serverVisibilityBits", "the visibility bits (006ad37e)");
        cg.Read("clientinfo.uiVisibilityFlags.1-3", "the visibility bits (006ad3a3)");
        bits = (ulong)cg.serverVisibilityBits << 4;
        bits |= cg.clientinfo[cg.clientNum].uiVisibilityFlags;
        bits |= e.visibilityBitsForced[localClientNum];
        if (ps.pm_type >= 10)
            Set(58);
        if ((e.sessionModeState & 0x10) != 0)
            Set(54);
        if (CG_GuidedMissileView_desc(cg, ps))
            Set(30);
        if (CG_RemoteMissileView_desc(cg, ps))
            Set(59);
        if (VisEFlags2Bit4(ps))
            Set(52);
        if (CG_RemoteControlView_desc(cg, ps))
            Set(30);
        if (cg.inKillCam != 0)
        {
            Set(23);
            killcam = true;
        }
        if (CG_IsSelectingLocation_desc(cg, ps))
            Set(24);
        if (CG_IsFlashed_desc(cg) || CG_IsFlashedByTactical_desc(cg))
            Set(25);
        if (((ps.otherFlags >> 6) & 1) != 0 && (ps.eFlags2 & 0x10000000) == 0 && (ps.linkFlags & 4) == 0)
        {
            Set(38);
            if ((e.sessionModeState & 0x10) == 0)
                Set(55);
        }
        if (CG_IsThirdPerson_desc(cg, ps))
            Set(56);
        if (CG_IsUIActive_desc(localClientNum))
        {
            Set(26);
            uiActive = true;
        }
        if ((ps.otherFlags & 0x1a) != 0)
        {
            Set(27);
            spectatingClient = true;
        }
        if ((ps.otherFlags & 0x10) != 0)
            Set(49);
        if ((ps.otherFlags & 2) != 0)
            Set(50);
        if ((ps.otherFlags & 0x20) != 0)
            Set(63);
        if (CG_IsScoped_desc(cg, ps) &&
            e.Assets!.Database.Memory.I32(VisWeaponDef(ps.weapon, 0x006ad648) + (uint)Loader.L.WeaponDef.guidedMissileType) != 6)
            Set(28);
        if ((ps.eFlags & 0x4000) != 0)
            Set(29);
        // 006ad697: the selected weapon (cg +0x69674) when its index is below bg_numWeapons + 1 (0048c6b0) and the player
        // holds it (004420e0: weapon 0 is never held), else ps->weapon; its def's fuelTankWeapon (+0x59).
        cg.Read("cg.weaponSelect", "the visibility bits (006ad697)");
        uint select = cg.weaponSelect_desc;
        uint fuelWeapon = ps.weapon;
        if ((select & 0xff) < e.Weapons.bg_numWeapons + 1 && (select & 0xff) != 0 && ps.heldWeapons.Contains(select))
            fuelWeapon = select;
        if (e.Assets!.Database.Memory.U8(VisWeaponDef(fuelWeapon, 0x006ad6c6) + (uint)Loader.L.WeaponDef.fuelTankWeapon) != 0)
            Set(31);
        int selection = ps.locationSelectionInfo;
        if ((sbyte)(selection & 0xf) < 0xf && selection != 0)
            Set(32);
        if (CG_IsADSJavelin_desc(cg, ps))
            Set(35);
        if (CG_ExtraCamActive_desc())
            Set(37);
        cg.Read("cg.extraCam", "the visibility bits (006ad75d)");
        if ((cg.extraCam81e24_desc != 0 || (cg.extraCam81e20_desc != 0 && (ps.weapFlags & 0x800000) == 0)) && !CG_DemoFreeCamera_desc())
            Set(38);
        // 006ad79f: without the extra cam (006b0db0 false) the 81e24 / 81e20 tests decide (005ee720 only follows a live
        // extra cam).
        if ((cg.extraCam81e24_desc != 0 || (cg.extraCam81e20_desc != 0 && (ps.weapFlags & 0x800000) == 0)) &&
            (ps.eFlags & 0x4000) == 0 && !CG_DemoFreeCamera_desc())
            Set(36);
        // 006ad807: 0042e800 (PC: false): bit 39 never.
        var info = cg.clientinfo[cg.clientNum];
        bool teamMode = false;
        if (!info.infoValid)
        {
            Set(40);
        }
        else
        {
            cg.Read("clientinfo.team", "the visibility bits (006ad843)");
            int team = info.team;
            if (Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu7_ui_multiteam_compass_fix"u8)
                                   ?? throw new InvalidOperationException("tu7_ui_multiteam_compass_fix is not registered")) &&
                e.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4) > 2)
                teamMode = (uint)(team - 1) <= 7;
            switch (team)
            {
                case 0: Set(40); break;
                case 1: Set(41); break;
                case 2: Set(42); break;
                case 9: Set(43); break;
            }
        }
        e.visibilityBits[localClientNum] = bits;
        bool radarAllies = UI_IsVisibilityBitSet_desc(localClientNum, 6) && UI_IsVisibilityBitSet_desc(localClientNum, 0x29);
        bool radarAxis = UI_IsVisibilityBitSet_desc(localClientNum, 7) && UI_IsVisibilityBitSet_desc(localClientNum, 0x2a);
        bool radarClient = UI_IsVisibilityBitSet_desc(localClientNum, 2);
        bool radarFree = radarClient && UI_IsVisibilityBitSet_desc(localClientNum, 0x28);
        teamRadar = radarClient && teamMode;
        bool zombie = UI_IsVisibilityBitSet_desc(localClientNum, 0x36);
        if (!UI_IsVisibilityBitSet_desc(localClientNum, 0xd) || radarAllies || radarAxis || radarFree || teamRadar ||
            UI_IsVisibilityBitSet_desc(localClientNum, 1))
            e.visibilityBits[localClientNum] |= 1UL << 44;
        if (Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("ui_hud_showobjicons"u8)
                              ?? throw new InvalidOperationException("ui_hud_showobjicons is not registered")) != 0)
            e.visibilityBits[localClientNum] |= 1UL << 45;
        if (CG_RemoteControlView_desc(cg, ps))
            UI_ClearVisibilityBit_desc(localClientNum, 0x2c);
        if (VisEFlags2Bit4(ps))
            UI_ClearVisibilityBit_desc(localClientNum, 0x2c);
        if (zombie)
        {
            if (cg.ClientHasPerk(cg.clientNum, 0x3a, VisWeaponHasPerk))
                e.visibilityBits[localClientNum] |= 1UL << 44;
            else
                UI_ClearVisibilityBit_desc(localClientNum, 0x2c);
        }
        if (Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("ui_hud_obituaries"u8)
                              ?? throw new InvalidOperationException("ui_hud_obituaries is not registered")) != 0)
            e.visibilityBits[localClientNum] |= 1UL << 48;
        // 006adab9: the scoreboard menu type (0067a720: 8 / 9 / 10) or the legacy menu "scoreboard" open (00465010:
        // Menus_FindByName over the UI context's menus; the port loads no legacy menus: never open).
        if (e.currentMenuType is 8 or 9 or 10)
            e.visibilityBits[localClientNum] |= 1UL << 46;
        if (e.GametypeSettings.Com_GametypeSettings_GetUInt("wagermatchhud"u8, false) != 0)
            e.visibilityBits[localClientNum] |= 1UL << 51;
        if (zombie && cg.ClientHasPerk(cg.clientNum, 0x2a, VisWeaponHasPerk))
            e.visibilityBits[localClientNum] |= 1UL << 62;
        if (e.demoPlaying)
            throw new HksTrapException(0x006adb4c, "the demo visibility bits (33, 34, 21, 22, 19, 20: demo playback) are not transcribed");
        // 006adb6b .. 006adbce: 00584a10 (movie rendering), 004a5800 / 00697ca0 (the demo system byte 031a4a04) and
        // 0058f130 (the demo camera): all false / nothing without a demo.
        bool scoreboardOpen = UI_IsVisibilityBitSet_desc(localClientNum, 0x2e);
        bool bit19 = UI_IsVisibilityBitSet_desc(localClientNum, 0x13);
        bool bit20 = UI_IsVisibilityBitSet_desc(localClientNum, 0x14);
        bool bit21 = UI_IsVisibilityBitSet_desc(localClientNum, 0x15);
        if ((!spectatingClient || killcam) && !scoreboardOpen && !uiActive && !bit19 && !bit20 && !bit21)
            e.visibilityBits[localClientNum] |= 1UL << 47;
        CG_PublishVisibilityBits_desc(localClientNum, previous, e.visibilityBits[localClientNum]);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006f0260 (lcn, previous, current): nothing when unchanged. controller = 00534d70(lcn); without cgArray or
    // nextSnap the "hud_refresh" system is requested (005e7bf0(controller, 5)); else for every changed bit 0..63
    // "hud_update_bit_%d" (Com_sprintf 0x20) {controller} on the controller's root.
    // ---------------------------------------------------------------------------------------------------------------
    static void CG_PublishVisibilityBits_desc(int localClientNum, ulong previous, ulong current)
    {
        if (previous == current)
            return;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        var cg = VisE.cgArray;
        if (cg == null || cg.nextSnap == null)
        {
            LUI_CoD_SystemNeedsUpdate(controller, 5);
            return;
        }
        ReadOnlySpan<byte> root = CStr(LUI_CoD_GetRootNameForController(controller));
        for (int bit = 0; bit < 0x40; ++bit)
        {
            ulong mask = 1UL << bit;
            if ((previous & mask) == (current & mask))
                continue;
            byte[] name = System.Text.Encoding.ASCII.GetBytes("hud_update_bit_" + bit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (LUI_BeginEvent(root, name, LUI_luaVM) == 0)
                continue;
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }
}
