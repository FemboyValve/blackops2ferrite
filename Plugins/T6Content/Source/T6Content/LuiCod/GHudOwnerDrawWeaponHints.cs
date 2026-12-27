using System.Numerics;
using System.Text;
using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// The weapon hint owner draws of the legacy HUD menus (CG_OwnerDrawText, t6mp 005c37c0), from their t6mp bodies:
//
//    71  CG_DrawHoldBreathHint              t6mp 007ae530  (server 0045e390)   case 005c387f
//   311  CG_DrawHoldBreathZoomHint          t6mp 007ae720  (server 0045e5a0)   case 005c3e84
//   378  CG_DrawTurretPlaceHint             t6mp 007af470  (server 0045f3c0)   case 005c425b
//   404  CG_DrawAirburstMarkHint            t6mp 007ae910  (server 0045e7b0)   case 005c3ece
//   364  CG_DrawRemoteMissileBoostHint      t6mp 007aefe0, then CG_DrawGuidedMissileBoostHint    t6mp 007aed60   case 005c3efc
//   365  CG_DrawRemoteMissileSteerHint      t6mp 007aef30, then CG_DrawGuidedMissileDetonateHint t6mp 007aee50   case 005c3f42
//   366..368  CG_DrawGuidedMissileInfo      t6mp 007af260  (server 0045f180), type 0 / 1 / 2   cases 005c4176 / 41a9 / 41d9
//   371, 372, 375  CG_DrawRCBombHints       t6mp 007aead0  (server 0045e950), the id itself is the hint   case 005c4209
//
//   t6mp 006715d0  the player is view-locked to a wire-guided missile (remote missile)
//   t6mp 0068fc50  BG_GetOverlayReticle        t6mp 004b3630  BG_GetADSZoomFOV
//   t6mp 007af1f0  the distance from the view to the player     t6mp 007af0a0  the distance to the nearest enemy player
// ============================================================================
internal static partial class LuiCod
{
    /// <summary>BG_GetOverlayReticle (t6mp 0068fc50): the weapon's reticle (weapDef +0x594) unless one of its attachment
    /// uniques differs from the first unique's (+0xcc).</summary>
    internal static uint VisOverlayReticle(uint weapon) =>
        VisOverlayProperty(weapon, (uint)L.WeaponAttachmentUnique.overlayReticle,
            VisE.Assets!.Database.Memory.U32(VisWeaponDef(weapon, 0x0068fc50) + (uint)L.WeaponDef.overlayReticle));

    /// <summary>BG_GetADSZoomFOV (t6mp 004b3630): the variant's three zoom fields of view (+0x224), each replaced by a
    /// leading attachment's (+0x38) when that differs from the default attachment's.</summary>
    internal static (float Fov1, float Fov2, float Fov3) VisAdsZoomFov(uint weapon)
    {
        var z = VisE.Assets!.Database.Memory;
        uint variant = VisVariant(weapon, 0x004b3630);
        float f1 = z.F32(variant + 0x224), f2 = z.F32(variant + 0x228), f3 = z.F32(variant + 0x22c);
        uint standard = VisE.Weapons.bg_weaponAttachmentDefault;
        foreach (uint attachment in VisE.Weapons.BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0) break;
            if (z.F32(standard + 0x38) != z.F32(attachment + 0x38)) f1 = z.F32(attachment + 0x38);
            if (z.F32(standard + 0x3c) != z.F32(attachment + 0x3c)) f2 = z.F32(attachment + 0x3c);
            if (z.F32(standard + 0x40) != z.F32(attachment + 0x40)) f3 = z.F32(attachment + 0x40);
        }
        return (f1, f2, f3);
    }
}

internal sealed partial class LuiCodHudDraw
{
    bool DrawBreathHint() => Dvars.Dvar_GetBool(Dv("cg_drawBreathHint"u8) ??
        throw new InvalidOperationException("cg_drawBreathHint is not registered"));

    // The scoped view weapon the breath / airburst hints want: not an item (weapClass 10), with an overlay reticle.
    bool ScopedViewWeapon(LuiCodCgame cg, out uint weapon, out uint def)
    {
        var memory = engine_.Assets!.Database.Memory;
        weapon = LuiCod.VisViewmodelWeapon(cg, cg.predictedPlayerState);
        def = engine_.Weapons.BG_GetWeaponDef(weapon);
        return memory.I32(def + L.WeaponDef.weapClass) != 10 && LuiCod.VisOverlayReticle(weapon) != 0;
    }

    // The text centred on the rect's x: x - round(width / 2), at the rect's y, in white.
    void DrawCentredHint(int localClientNum, Rect rect, uint font, float fontscale, int textStyle, byte[] text)
    {
        float half = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale) * 0.5f;
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), text, 0x7fffffff, font, rect.X - RoundHalfWidth(half), rect.Y,
            rect.HorzAlign, rect.VertAlign, fontscale, Vector4.One, textStyle);
    }

    // The +holdbreath binding, else +melee_breath's, else +breath_sprint's.
    byte[] BreathKeys(int localClientNum)
    {
        byte[] keys = KeyBinding(localClientNum, "+holdbreath"u8, out int count);
        if (count == 0)
            keys = KeyBinding(localClientNum, "+melee_breath"u8, out count);
        if (count == 0)
            keys = KeyBinding(localClientNum, "+breath_sprint"u8, out _);
        return Terminated(keys);
    }

    // ===== t6mp 007ae530: CG_DrawHoldBreathHint(lcn, rect, font, fontscale, textStyle) =====
    // The client tests the migration state (clientUIActives 011c7850) where the server image tests zombies with the
    // alternate aim assist.
    internal void CG_DrawHoldBreathHint(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        if (!DrawBreathHint() || engine_.clientMigrationState != 0)
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ae562, "CG_DrawHoldBreathHint: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.weapFlags & 4) != 0 || (ps.eFlags & 0x4300) != 0)
            return;
        var memory = engine_.Assets!.Database.Memory;
        uint weapon = LuiCod.VisViewmodelWeapon(cg, ps);
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        if (memory.I32(def + L.WeaponDef.weapClass) == 10 || memory.U8(def + L.WeaponDef.bHoldBreathToSteady) == 0)
            return;
        if (LuiCod.VisOverlayReticle(weapon) == 0 || ps.fWeaponPosFrac != 1.0f)
            return;
        DrawCentredHint(localClientNum, rect, font, fontscale, textStyle,
            ReplaceConversion(Translate("PLATFORM_HOLD_BREATH"u8), BreathKeys(localClientNum)));
    }

    // ===== t6mp 007ae720: CG_DrawHoldBreathZoomHint(lcn, rect, font, fontscale, textStyle) =====
    // Only for a weapon whose three ADS zoom fields of view are not all the same (a variable zoom scope).
    internal void CG_DrawHoldBreathZoomHint(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        if (!DrawBreathHint())
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ae745, "CG_DrawHoldBreathZoomHint: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.weapFlags & 4) != 0 || (ps.eFlags & 0x4300) != 0)
            return;
        var memory = engine_.Assets!.Database.Memory;
        uint weapon = LuiCod.VisViewmodelWeapon(cg, ps);
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        if (ps.fWeaponPosFrac != 1.0f || memory.I32(def + L.WeaponDef.weapClass) == 10 || LuiCod.VisOverlayReticle(weapon) == 0)
            return;
        var (fov1, fov2, fov3) = LuiCod.VisAdsZoomFov(weapon);
        if (fov1 == fov2 && fov2 == fov3)
            return;
        byte[] keys = Terminated(KeyBinding(localClientNum, "+melee"u8, out _));
        DrawCentredHint(localClientNum, rect, font, fontscale, textStyle, ReplaceConversion(Translate("PLATFORM_HOLD_BREATH_ZOOM"u8), keys));
    }

    // ===== t6mp 007ae910: CG_DrawAirburstMarkHint(lcn, rect, font, fontscale, textStyle) =====
    internal void CG_DrawAirburstMarkHint(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ae927, "CG_DrawAirburstMarkHint: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.eFlags & 0x4300) != 0)
            return;
        var memory = engine_.Assets!.Database.Memory;
        uint weapon = LuiCod.VisViewmodelWeapon(cg, ps);
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        if (ps.fWeaponPosFrac != 1.0f || memory.I32(def + L.WeaponDef.weapClass) == 10 || LuiCod.VisOverlayReticle(weapon) == 0)
            return;
        DrawCentredHint(localClientNum, rect, font, fontscale, textStyle,
            ReplaceConversion(Translate("WEAPON_AIRBURST_HINT"u8), BreathKeys(localClientNum)));
    }

    // ===== t6mp 007af470: CG_DrawTurretPlaceHint(lcn, rect, font, fontscale, textStyle) =====
    // weapFlags 0x1000000: a turret is being placed; 0x2000000: the spot is invalid.
    internal void CG_DrawTurretPlaceHint(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007af476, "CG_DrawTurretPlaceHint: cgArray is NULL");
        uint weapFlags = cg.predictedPlayerState.weapFlags;
        if ((weapFlags & 0x1000000) == 0)
            return;
        byte[] text = (weapFlags & 0x2000000) != 0
            ? Translate("MP_INVALID_TURRET_LOCATION"u8)
            : ReplaceConversion(Translate("PLATFORM_PLACE_TURRET_HINT"u8), Terminated(KeyBinding(localClientNum, "+attack"u8, out _)));
        float width = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale);
        float height = (float)R_FontHeightScaled(font, fontscale);
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), text, 0x7fffffff, font, rect.X - (rect.W + width) * 0.5f,
            height * 0.5f + rect.Y, rect.HorzAlign, rect.VertAlign, fontscale, Vector4.One, textStyle);
    }

    // ===== t6mp 006715d0: the player rides a remote (wire-guided, guidedMissileType 2) missile =====
    // eFlags2 0x10000000 with a view-locked entity that is in the snapshot and carries a weapon of that guidance.
    bool CG_IsRemoteMissile(LuiCodCgame cg)
    {
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.eFlags2 & 0x10000000) == 0 || ps.viewlockedEntNum == 0x3ff)
            return false;
        uint? weapon = (engine_.CgameEntityNextWeapon ?? throw new HksTrapException(0x006715d0,
            "the remote missile test: the cgame entity states are not available"))(ps.viewlockedEntNum);
        if (weapon is not { } held || held == 0 || (held & 0xff) == 0)
            return false;
        return engine_.Assets!.Database.Memory.I32(engine_.Weapons.BG_GetWeaponDef(held) + L.WeaponDef.guidedMissileType) == 2;
    }

    // eFlags2 0x40000 with a TV-guided (guidedMissileType 6) view weapon.
    bool GuidedMissileView(LuiCodCgame cg)
    {
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.eFlags2 & 0x40000) == 0)
            return false;
        uint def = engine_.Weapons.BG_GetWeaponDef(LuiCod.VisViewmodelWeapon(cg, ps));
        return engine_.Assets!.Database.Memory.I32(def + L.WeaponDef.guidedMissileType) == 6;
    }

    void DrawHintAtRect(int localClientNum, Rect rect, uint font, float fontscale, int textStyle, byte[] text, Vector4 color) =>
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), text, 0x7fffffff, font, rect.X, rect.Y, rect.HorzAlign,
            rect.VertAlign, fontscale, color, textStyle);

    // ===== CG_OwnerDrawText case 0x16c (t6mp 005c3efc): 007aefe0, then 007aed60 =====
    internal void CG_DrawMissileBoostHints(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007aefe0, "CG_DrawRemoteMissileBoostHint: cgArray is NULL");
        // 007aefe0: CG_DrawRemoteMissileBoostHint.
        if (CG_IsRemoteMissile(cg))
            DrawHintAtRect(localClientNum, rect, font, fontscale, textStyle, ReplaceConversion(Translate("PLATFORM_REMOTE_MISSILE_BOOST"u8),
                Terminated(KeyBinding(localClientNum, "+speed_throw"u8, out _))), Vector4.One);
        // 007aed60: CG_DrawGuidedMissileBoostHint.
        if (DrawBreathHint() && GuidedMissileView(cg))
            DrawHintAtRect(localClientNum, rect, font, fontscale, textStyle, ReplaceConversion(Translate("PLATFORM_GUIDED_MISSILE_BOOST"u8),
                Terminated(KeyBinding(localClientNum, "+smoke"u8, out _))), Vector4.One);
    }

    // ===== CG_OwnerDrawText case 0x16d (t6mp 005c3f42): 007aef30, then 007aee50 =====
    internal void CG_DrawMissileSteerHints(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007aef30, "CG_DrawRemoteMissileSteerHint: cgArray is NULL");
        // 007aef30: CG_DrawRemoteMissileSteerHint: the look stick's name (nothing on the keyboard).
        if (CG_IsRemoteMissile(cg))
        {
            byte[] stick = new byte[0x100];
            if (UI_GetSticksTranslatedString(localClientNum, "+lookstick"u8, stick))
                DrawHintAtRect(localClientNum, rect, font, fontscale, textStyle,
                    ReplaceConversion(Translate("PLATFORM_REMOTE_MISSILE_STEER"u8), Terminated(stick)), Vector4.One);
        }
        // 007aee50: CG_DrawGuidedMissileDetonateHint (no cg_drawBreathHint test here).
        if (GuidedMissileView(cg))
            DrawHintAtRect(localClientNum, rect, font, fontscale, textStyle, ReplaceConversion(Translate("PLATFORM_GUIDED_MISSILE_DETONATE"u8),
                Terminated(KeyBinding(localClientNum, "+attack"u8, out _))), Vector4.One);
    }

    // ===== t6mp 007af1f0: the distance from the view origin to the player (0 for pm_type 10 and up) =====
    internal static float GuidedMissileDistanceFromOwner(LuiCodCgame cg)
    {
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if (ps.pm_type >= 10)
            return 0.0f;
        float x = ps.origin[0] - cg.refdefVieworg[0], y = ps.origin[1] - cg.refdefVieworg[1], z = ps.origin[2] - cg.refdefVieworg[2];
        return MathF.Sqrt(y * y + x * x + z * z);
    }

    // ===== t6mp 007af0a0: the distance from the view origin to the nearest enemy player (0 when there is none) =====
    // The client entities in the snapshot that are players (eType 1) other than the local client, without eFlags
    // 0x40000, and not on the local client's team unless that team is 0 (free). A player entity's clientNum is its
    // entity number.
    internal static float GuidedMissileDistanceToTarget(LuiCodCgame cg)
    {
        int ownTeam = cg.clientinfo[cg.clientNum].team;
        float best = -1.0f;
        for (int i = 0; i < LuiCodCgame.MAX_CLIENTS; ++i)
        {
            LuiCodCEntity entity = cg.clientEntities[i];
            if ((entity.flags378 & 2) == 0 || i == cg.clientNum || entity.nextStateType != 1 || (entity.nextStateLerpEFlags & 0x40000) != 0)
                continue;
            int team = cg.clientinfo[i].team;
            if (team != 0 && team == ownTeam)
                continue;
            float x = entity.poseOrigin.X - cg.refdefVieworg[0], y = entity.poseOrigin.Y - cg.refdefVieworg[1],
                z = entity.poseOrigin.Z - cg.refdefVieworg[2];
            float distance = MathF.Sqrt(y * y + x * x + z * z);
            if (best > distance || best == -1.0f)
                best = distance;
        }
        return best == -1.0f ? 0.0f : best;
    }

    // ===== t6mp 007af260: CG_DrawGuidedMissileInfo(lcn, rect, font, fontscale, textStyle, type) =====
    // While a TV-guided missile is flown (eFlags2 0x40000, or the held weapon is TV-guided and at least 95 % into ADS)
    // with a TV-guided view weapon: type 0 the view position, 1 the distance to the nearest enemy, 2 the distance from
    // the player.
    internal void CG_DrawGuidedMissileInfo(int localClientNum, Rect rect, uint font, float fontscale, int textStyle, int type)
    {
        if (!DrawBreathHint())
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007af284, "CG_DrawGuidedMissileInfo: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        var memory = engine_.Assets!.Database.Memory;
        uint viewDef = engine_.Weapons.BG_GetWeaponDef(LuiCod.VisViewmodelWeapon(cg, ps));
        if ((ps.eFlags2 & 0x40000) == 0)
        {
            if (memory.I32(engine_.Weapons.BG_GetWeaponDef(ps.weapon) + L.WeaponDef.guidedMissileType) != 6)
                return;
            if (0.95 > (double)ps.fWeaponPosFrac)
                return;
        }
        if (memory.I32(viewDef + L.WeaponDef.guidedMissileType) != 6)
            return;
        byte[] buffer = new byte[0x100];
        switch (type)
        {
            case 0:
                LuiCodSeam.Com_sprintf(buffer, 0x100, "VP %.2f/%.2f/%.2f"u8, (double)cg.refdefVieworg[0],
                    (double)cg.refdefVieworg[1], (double)cg.refdefVieworg[2]);
                break;
            case 1:
                LuiCodSeam.Com_sprintf(buffer, 0x100, "DTT %.2f"u8, (double)GuidedMissileDistanceToTarget(cg));
                break;
            case 2:
                LuiCodSeam.Com_sprintf(buffer, 0x100, "DFO %.2f"u8, (double)GuidedMissileDistanceFromOwner(cg));
                break;
            default:
                return;
        }
        DrawCentredHint(localClientNum, rect, font, fontscale, textStyle, Terminated(buffer));
    }

    // ===== t6mp 007aead0: CG_DrawRCBombHints(lcn, rect, font, fontscale, textStyle, ownerDraw) =====
    // In a vehicle (eFlags 0x4000) the view-locked entity's vehicle definition decides: it must be remote controlled
    // (bg_vehicleDefs[...]->remoteControl) and of type 0. The client holds no vehicle definitions (vehicles are not
    // ported), so a player in a vehicle is a trap here; on foot the function returns as retail does.
    internal void CG_DrawRCBombHints(int localClientNum, Rect rect, uint font, float fontscale, int textStyle, int ownerDraw)
    {
        if (!DrawBreathHint())
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007aeaf5, "CG_DrawRCBombHints: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.eFlags & 0x4000) == 0)
            return;
        Vector4 color = new(1.0f, 1.0f, 1.0f, CG_GetWeaponHudFadeAlpha(cg) * 1.0f);
        var vehicle = (engine_.CgameEntityVehicleDef ?? throw new HksTrapException(0x006cf140,
            "CG_DrawRCBombHints: the view-locked entity's vehicle definition (bg_vehicleDefs) needs the client vehicles, which are not ported"))(
            ps.viewlockedEntNum);
        if (!vehicle.RemoteControl || (ps.eFlags2 & 8) != 0 || vehicle.Type != 0)
            return;
        byte[] text;
        switch (ownerDraw)
        {
            case 0x173:
                text = ReplaceConversion(Translate("PLATFORM_RC_BOMB_BOOST"u8), Terminated(KeyBinding(localClientNum, "+vehicleboost"u8, out _)));
                break;
            case 0x174:
                text = ReplaceConversion(Translate("PLATFORM_RC_BOMB_DETONATE"u8), Terminated(KeyBinding(localClientNum, "+attack"u8, out _)));
                break;
            case 0x175: text = Translate("PLATFORM_RC_BOMB_STEERING"u8); break;
            case 0x176: text = Translate("PLATFORM_RC_BOMB_ACCELERATE"u8); break;
            case 0x177:
            {
                byte[] keys = KeyBinding(localClientNum, "+speed_throw"u8, out int count);
                if (count == 0)
                    keys = KeyBinding(localClientNum, "+frag"u8, out _);
                text = ReplaceConversion(Translate("PLATFORM_RC_BOMB_HANDBRAKE"u8), Terminated(keys));
                break;
            }
            default: return;
        }
        DrawHintAtRect(localClientNum, rect, font, fontscale, textStyle, text, color);
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>bg_vehicleDefs[cg_entitiesArray[n].nextState vehicle index] (t6mp 006cf140): remoteControl (+8) and type
    /// (+4) of an entity's vehicle definition. Unassigned until the client vehicles exist.</summary>
    public Func<int, (bool RemoteControl, int Type)>? CgameEntityVehicleDef;
}
