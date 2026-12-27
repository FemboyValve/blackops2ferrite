using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// Owner draw 123 of the legacy HUD menus (menu "weaponinfo", item "lowammowarning"): the reload / low ammo / no ammo
// warning under the crosshair. CG_OwnerDrawText's case 0x7b (t6mp 005c3c50).
//
//   t6mp 005eaee0  CG_DrawPlayerWeaponLowAmmoWarning  (server 00415800)
//   t6mp 00795d00  AmmoCounterFadeAlpha: 0 with weapFlags 0x80, else CG_GetWeaponHudFadeAlpha(lcn, 0, cg.ammoFadeTime, 0)
//   t6mp 0041d3d0  CG_GetWeaponHudFadeAlpha (the fade value 0 arm: 1 with hud_enable and cg.drawHud)
//   t6mp 00795b60  GetWeapon(cg): cg.weaponSelect when the player holds it, else predictedPlayerState.weapon
//   t6mp 00700af0 -> 006015e0  CG_CheckForLowClip(ps, weapon)
//   t6mp 00695df0  BG_WeaponNotUsedOnVehicle (player_disableWeaponsOnVehicle, with eFlags 0x4000)
//   t6mp 0063add0  BG_GetAmmoNotInClip
//   t6mp 00579430  SEH_ReplaceDirectiveInStringWithBinding
// ============================================================================
internal sealed partial class LuiCodHudDraw
{
    ILuiCodHudWeaponQueries WeaponQueries(uint address) => engine_.HudWeaponQueries ??
        throw new HksTrapException(address, "the HUD weapon queries are not bound");

    // ===== t6mp 0041d3d0: CG_GetWeaponHudFadeAlpha(lcn, fadeVal 0, displayStartTime, duration) =====
    // With a fade value of 0 (every HUD caller: the duration is fistp(0.0f + 2^-30) = 0) the start time is not read: 1
    // with hud_enable and cg.drawHud (+0x695b4), else 0.
    float CG_GetWeaponHudFadeAlpha(LuiCodCgame cg)
    {
        bool hudEnabled = Dvars.Dvar_GetBool(Dv("hud_enable"u8) ?? throw new HksTrapException(0x005b95a0,
            "hud_enable is not registered (the HUD dvar registrar has not run)"));
        return hudEnabled && cg.drawHud != 0 ? 1.0f : 0.0f;
    }

    // ===== t6mp 00795b60: GetWeapon(cg) =====
    uint CG_GetSelectedWeapon(LuiCodCgame cg)
    {
        uint select = cg.weaponSelect_desc;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        // 0048c6b0: bg_numWeapons + 1; 004420e0: the player holds the weapon (weapon index 0 is never held).
        if ((select & 0xff) < engine_.Weapons.bg_numWeapons + 1 && (select & 0xff) != 0 && ps.heldWeapons.Contains(select))
            return select;
        return ps.weapon;
    }

    // ===== t6mp 006015e0: CG_CheckForLowClip(ps, weapon) =====
    // A weapon other than none and not clip-only whose clip holds no more than clipSize * lowAmmoWarningThreshold
    // rounds (both counts capped at 999).
    internal bool CG_CheckForLowClip(LuiCodPlayerState ps, uint weapon)
    {
        if ((weapon & 0xff) == 0)
            return false;
        var memory = engine_.Assets!.Database.Memory;
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        if (memory.U8(def + L.WeaponDef.bClipOnly) != 0)
            return false;
        var queries = WeaponQueries(0x006015e0);
        int ammo = queries.AmmoInClip(ps, weapon);
        if (ammo < 0)
            return false;
        if (ammo > 999)
            ammo = 999;
        int clipSize = queries.ClipSize(weapon);
        if (clipSize > 999)
            clipSize = 999;
        return clipSize > 0 && (float)clipSize * memory.F32(def + L.WeaponDef.lowAmmoWarningThreshold) >= (float)ammo;
    }

    // ===== t6mp 0063add0: BG_GetAmmoNotInClip(ps, weapon) =====
    int BG_GetAmmoNotInClip(LuiCodPlayerState ps, uint weapon)
    {
        uint pool = WeaponQueries(0x0063add0).PoolWeapon(weapon);
        for (int i = 0; i < ps.heldWeapons.Length; ++i)
            if (ps.heldWeapons[i] == pool)
                return ps.ammoNotInClip[i];
        return 0;
    }

    Vector4 UnpackedColor(ReadOnlySpan<byte> name)
    {
        Span<float> rgba = stackalloc float[4];
        Dvars.Dvar_GetUnpackedColor(Dv(name) ?? throw new InvalidOperationException(
            $"dvar {System.Text.Encoding.Latin1.GetString(name)} is not registered"), rgba);
        return new(rgba[0], rgba[1], rgba[2], rgba[3]);
    }

    // ===== t6mp 005eaee0: CG_DrawPlayerWeaponLowAmmoWarning(lcn, rect, font, fontscale, textStyle, textX, textY,
    //      textAlignMode, material) =====
    internal void CG_DrawPlayerWeaponLowAmmoWarning(int localClientNum, Rect rect, uint font, float fontscale, int textStyle,
        float textX, float textY, int textAlignMode, uint material)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x005eaee7, "CG_DrawPlayerWeaponLowAmmoWarning: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        byte[] image = ps.image ?? throw new HksTrapException(0x005eaeed, "CG_DrawPlayerWeaponLowAmmoWarning: the predicted player state has no image");
        if (ps.pm_type >= 10)
            return;
        if (BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x5b8)) >= 4)       // ps.waterlevel
            return;
        if (ps.pm_type == 5)
            return;
        if ((ps.eFlags & 0x300) != 0)
            return;
        if (ps.weaponstate is 0xb or 0xc or 0xd or 0xe or 0xf or 0x10 or 0x11 or 0x12)
            return;
        if ((ps.weapon & 0xff) == 0)                                                // 004d1060: the weapon is none
            return;
        // AmmoCounterFadeAlpha (00795d00).
        float fade = (ps.weapFlags & 0x80) != 0 ? 0.0f : CG_GetWeaponHudFadeAlpha(cg);
        if (fade == 0.0f)
            return;
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        var memory = engine_.Assets!.Database.Memory;
        var queries = WeaponQueries(0x005eaee0);
        uint weapon = CG_GetSelectedWeapon(cg);
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        bool dualWield = queries.IsDualWield(weapon);
        uint dualWeapon = 0;
        if (dualWield)
        {
            dualWeapon = queries.DualWeapon(weapon);
            if (!CG_CheckForLowClip(ps, weapon) && !CG_CheckForLowClip(ps, dualWeapon))
                return;
        }
        else if (!CG_CheckForLowClip(ps, weapon))
            return;
        // BG_WeaponNotUsedOnVehicle (00695df0).
        if ((ps.eFlags & 0x4000) != 0 && Dvars.Dvar_GetBool(Dv("player_disableWeaponsOnVehicle"u8) ??
                throw new InvalidOperationException("player_disableWeaponsOnVehicle is not registered")))
            return;
        if ((ps.eFlags & 0x300) != 0)
            return;
        bool reserve = BG_GetAmmoNotInClip(ps, weapon) > 0;
        bool dualReserve = false, empty;
        if (dualWield)
        {
            dualReserve = BG_GetAmmoNotInClip(ps, dualWeapon) > 0;
            empty = queries.AmmoInClip(ps, weapon) == 0 && queries.AmmoInClip(ps, dualWeapon) == 0;
        }
        else
            empty = queries.AmmoInClip(ps, weapon) == 0;
        if (memory.I32(def + L.WeaponDef.ammoCounterClip) == 0 || memory.U8(def + L.WeaponDef.unlimitedAmmo) != 0)
            return;
        ReadOnlySpan<byte> reference;
        Vector4 first, second;
        if (reserve || dualReserve)
        {
            if (memory.U8(def + L.WeaponDef.bNoPartialReload) != 0)
                return;
            if (queries.ClipSize(weapon) == 1)
                return;
            reference = "PLATFORM_RELOAD"u8;
            first = UnpackedColor("lowAmmoWarningColor1"u8);
            second = UnpackedColor("lowAmmoWarningColor2"u8);
        }
        else if (empty && memory.U8(def + L.WeaponDef.bIsCarriedKillstreakWeapon) == 0)
        {
            reference = "WEAPON_NO_AMMO"u8;
            first = UnpackedColor("lowAmmoWarningNoAmmoColor1"u8);
            second = UnpackedColor("lowAmmoWarningNoAmmoColor2"u8);
        }
        else
        {
            if (memory.U8(def + L.WeaponDef.bNoPartialReload) != 0)
                return;
            if (memory.I32(def + L.WeaponDef.guidedMissileType) == 6)               // MISSILE_GUIDANCE_TVGUIDED
                return;
            if (dualWield && (!CG_CheckForLowClip(ps, weapon) || !CG_CheckForLowClip(ps, dualWeapon)))
                return;
            reference = "PLATFORM_LOW_AMMO_NO_RELOAD"u8;
            first = UnpackedColor("lowAmmoWarningNoReloadColor1"u8);
            second = UnpackedColor("lowAmmoWarningNoReloadColor2"u8);
        }
        float blend = (MathF.Sin((float)cg.time * 0.0062831854447722435f * 1.7000000476837158f) + 1.0f) * 0.75f;
        Vector4 color = new(
            (second.X - first.X) * blend + first.X,
            (second.Y - first.Y) * blend + first.Y,
            (second.Z - first.Z) * blend + first.Z,
            ((second.W - first.W) * blend + first.W) * fade);
        if (material != 0)
            CL_DrawStretchPic(p, rect.X, rect.Y, rect.W, rect.H, rect.HorzAlign, rect.VertAlign, 0.0f, 0.0f, 1.0f, 1.0f, color, material);
        LuiCStr localized = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(reference), "low ammo warning"u8, 0);
        if (localized.IsNull)
            throw new HksTrapException(0x005eb2f1, "CG_DrawPlayerWeaponLowAmmoWarning: SEH_LocalizeTextMessage returned NULL (retail reads it)");
        // SEH_ReplaceDirectiveInStringWithBinding (00579430): a text of 0x400 bytes or more leaves the caller's stack
        // buffer as it was.
        if (localized.Bytes.Length + 1 > 0x400)
            throw new HksTrapException(0x00579450, "SEH_ReplaceDirectiveInStringWithBinding: the text does not fit (retail draws its uninitialised stack buffer)");
        var work = new List<byte>(localized.Bytes.ToArray());
        ReplaceDirectives(work, 0x400, directive => SEH_GetBindingForDirective(localClientNum, directive));
        UI_DrawWrappedText(localClientNum, p, work.ToArray(), rect, font, textX + rect.X, rect.Y + textY, fontscale, color, textStyle,
            textAlignMode);
    }
}
