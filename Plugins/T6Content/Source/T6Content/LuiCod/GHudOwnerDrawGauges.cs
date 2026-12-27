using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// The stance text, the heat / fuel gauges and the airburst read-outs of the legacy HUD menus, from their t6mp bodies:
//
//    20  CG_DrawPlayerStance              t6mp 007ac2a0  (server 0045be70)   CG_OwnerDrawText case 005c3910
//     7  CG_DrawPlayerHeatValue           t6mp 007ab530  (server 0045b150)   CG_OwnerDraw case 006c5438
//    11  CG_DrawPlayerFuelAmmoValue       t6mp 007ab8d0  (server 0045b4a0)   CG_OwnerDraw case 006c5419
//   130  CG_DrawFuelTankPercentage        t6mp 006ccd30  (server 004137b0)   CG_OwnerDrawText case 005c3bb7
//   402  CG_DrawAirburstCurrentDistance   t6mp 007b0fd0  (server 004614d0)   CG_OwnerDraw case 006c59c4
//   403  CG_DrawAirburstMarkDistance      t6mp 007b1030  (server 00461530)   CG_OwnerDraw case 006c59e0
//   405  CG_DrawAirburstMarkTimer         t6mp 007b1120  (server 00461660)   CG_OwnerDraw case 006c59ff
//
//   t6mp 0041d3d0  CG_GetWeaponHudFadeAlpha, whole            t6mp 007b0ea0  the airburst digit strip
//   t6mp 004420e0  the held-weapon record of a weapon         t6mp 004b2340  the weapon is overheating
//
// CG_OwnerDraw (t6mp 006c5350) skips the heat and fuel gauges while the scoreboard-type menu is up: client UI flag 8
// (011c7844) with uiInfoArray.currentMenuType 3 (00589ba0).
// ============================================================================
internal sealed partial class LuiCodCgame
{
    /// <summary>cg +0x69660: until when the prone-blocked text shows; +0x69664: the stance bits (pm_flags &amp; 3) of the
    /// last stance draw; +0x69668: cleared by it.</summary>
    public int proneBlockedEndTime, lastStance, lastStanceFlashTime;

    /// <summary>cg +0x69618: the start of the overheat flash of the heat gauge.</summary>
    public int overheatFlashTime;

    /// <summary>cg.airburstMarkStartTime (+0x695dc), airburstMarkEndTime (+0x695e0), airburstMarkInProgress (+0x695e4).</summary>
    public int airburstMarkStartTime, airburstMarkEndTime, airburstMarkInProgress;
}

internal sealed partial class LuiCodHudDraw
{
    // ===== t6mp 0041d3d0: CG_GetWeaponHudFadeAlpha(lcn, fadeVal, displayStartTime, duration) =====
    // 0 without hud_enable or cg.drawHud; 1 for a fade value of 0; else the alpha of CG_FadeColor(cg.time, start,
    // duration, 700), 0 once the duration has passed.
    float CG_GetWeaponHudFadeAlpha(LuiCodCgame cg, float fadeVal, int displayStartTime, int duration)
    {
        if (CG_GetWeaponHudFadeAlpha(cg) == 0.0f)
            return 0.0f;
        if (fadeVal == 0.0f)
            return 1.0f;
        return CG_FadeColor(cg.time, displayStartTime, duration, 700) is { } fade ? fade.W : 0.0f;
    }

    // ===== t6mp 007ac2a0: CG_DrawPlayerStance(lcn, color [eax], font, fontscale, textStyle) =====
    // The client draws no stance icon: it keeps the stance bits and, for 1500 ms after pm_flags 0x1000 (prone blocked),
    // the blocked text pulsing on |sin|, at a fixed place (x centred on alignment 7, y -160 on alignment 3).
    internal void CG_DrawPlayerStance(int localClientNum, Vector4 color, uint font, float fontscale, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ac2ae, "CG_DrawPlayerStance: cgArray is NULL");
        float fadeStance = HudFloat("hud_fade_stance"u8);
        int duration = (int)Math.Round((double)(float)((double)fadeStance * (double)1000.0f) + 9.313225746154785e-10, MidpointRounding.ToEven);
        if (CG_GetWeaponHudFadeAlpha(cg, fadeStance, cg.stanceFadeTime, duration) == 0.0f)
            return;
        LuiCodPlayerState ps = cg.predictedPlayerState;
        byte[] image = ps.image ?? throw new HksTrapException(0x007ac31e, "CG_DrawPlayerStance: the predicted player state has no image");
        uint pmFlags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0xc));
        cg.lastStanceFlashTime = 0;
        cg.lastStance = (int)(pmFlags & 3);
        if ((pmFlags & 0x1000) != 0 && cg.proneBlockedEndTime < cg.time)
            cg.proneBlockedEndTime = cg.time + 1500;
        if (cg.proneBlockedEndTime <= cg.time)
            return;
        var memory = engine_.Assets!.Database.Memory;
        bool blocks = memory.U8(engine_.Weapons.BG_GetWeaponDef(ps.weapon) + L.WeaponDef.blocksProne) != 0;
        byte[] text = Translate(blocks ? "CGAME_PRONE_BLOCKED_WEAPON"u8 : "CGAME_PRONE_BLOCKED"u8);
        float half = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale) * 0.5f;
        color.W = MathF.Abs(MathF.Sin((float)(cg.proneBlockedEndTime - cg.time) * 0.0006666666595265269f * 540.0f * 0.01745329238474369f));
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), text, 0x7fffffff, font, -half, -160.0f, 7, 3, fontscale, color,
            textStyle);
    }

    /// <summary>The scoreboard-type menu test of CG_OwnerDraw (t6mp 006c538f..006c53c4).</summary>
    internal bool OwnerDrawGaugesHidden() => (engine_.clientUIActiveFlags & 8) != 0 && engine_.currentMenuType == 3;

    // ===== t6mp 004420e0: the playerState's held-weapon record of a weapon (ps +0x248, 0x1c each), -1 for none =====
    static int HeldWeaponRecord(LuiCodPlayerState ps, uint weapon)
    {
        if ((weapon & 0xff) == 0)
            return -1;
        int slot = Array.IndexOf(ps.heldWeapons, weapon);
        return slot < 0 ? -1 : 0x248 + slot * 0x1c;
    }

    // ===== t6mp 007ab530: CG_DrawPlayerHeatValue(lcn, rect [edi], color, vehicleGunner) =====
    // The weapon's hud icon as the gauge: the whole icon in the item's colour, a yellow flash over it while the weapon
    // overheats (800 ms saw tooth) and the heat fraction of it in orange. Only for an overheating weapon
    // (weapDef.overheatWeapon). CG_OwnerDraw asks for the on-foot gauge (vehicleGunner false).
    internal void CG_DrawPlayerHeatValue(int localClientNum, Rect rect, Vector4 color, bool vehicleGunner)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ab53b, "CG_DrawPlayerHeatValue: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        byte[] image = ps.image ?? throw new HksTrapException(0x007ab57f, "CG_DrawPlayerHeatValue: the predicted player state has no image");
        bool gunner = (ps.eFlags & 0x4000) != 0 && BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x478)) == 1;
        if (vehicleGunner != gunner)
            return;
        if ((ps.eFlags & 0x300) != 0)
            throw new HksTrapException(0x007ab5b3, "CG_DrawPlayerHeatValue: a turret's heat (the view-locked centity's weapon and turret heat, +0x240 / +0x244) needs the client turrets, which are not ported");
        if ((ps.eFlags & 0x4000) != 0)
            throw new HksTrapException(0x005b4280, "CG_DrawPlayerHeatValue: the vehicle seat's weapon needs the client vehicles, which are not ported");
        uint weapon = CG_GetSelectedWeapon(cg);
        if ((weapon & 0xff) is 0 or 0xff)
            return;
        var memory = engine_.Assets!.Database.Memory;
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        if (memory.I32(def + L.WeaponDef.overheatWeapon) == 0)          // 004472c0
            return;
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        // BG_PlayerWeaponHeat (00433b80) and the overheating test (004b2340: of ps.weapon's record).
        int record = HeldWeaponRecord(ps, weapon);
        float heat = record < 0 ? 0.0f : BinaryPrimitives.ReadSingleLittleEndian(image.AsSpan(record + 8));
        int current = HeldWeaponRecord(ps, ps.weapon);
        bool overheating = current >= 0 && (image[current + 0x14] != 0 || !(100.0f > BinaryPrimitives.ReadSingleLittleEndian(image.AsSpan(current + 8))));
        uint icon = memory.U32(def + L.WeaponDef.hudIcon);
        CL_DrawStretchPic(p, rect.X, rect.Y, rect.W, rect.H, rect.HorzAlign, rect.VertAlign, 0.0f, 0.0f, 1.0f, 1.0f, color, icon);
        if (overheating)
        {
            if (cg.overheatFlashTime > cg.time || cg.overheatFlashTime + 800 < cg.time)
                cg.overheatFlashTime = cg.time;
            Vector4 flash = new(1.0f, 1.0f, 0.0f, (float)(cg.overheatFlashTime - cg.time + 800) * 0.0012499999720603228f);
            CL_DrawStretchPic(p, rect.X, rect.Y, rect.W * 1.0099999904632568f, rect.H * 1.0099999904632568f, rect.HorzAlign,
                rect.VertAlign, 0.0f, 0.0f, 1.0f, 1.0f, flash, icon);
        }
        if (heat > 0.0f)
            CL_DrawStretchPic(p, rect.X, rect.Y, heat * rect.W * 0.009999999776482582f, rect.H, rect.HorzAlign, rect.VertAlign, 0.0f, 0.0f,
                heat * 0.009999999776482582f, 1.0f, GaugeFill, icon);
    }

    static readonly Vector4 GaugeFill = new(0.8899999856948853f, 0.18000000715255737f, 0.009999999776482582f, 1.0f);

    // ===== t6mp 007ab8d0: CG_DrawPlayerFuelAmmoValue(lcn, rect [esi], color) =====
    // For a fuel tank weapon (weapDef.fuelTankWeapon) with cg_fuelHudVersion 0: the hud icon, and the used part of the
    // tank (fuelTankTime / iTankLifeTime) of it in orange.
    internal void CG_DrawPlayerFuelAmmoValue(int localClientNum, Rect rect, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ab8d4, "CG_DrawPlayerFuelAmmoValue: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        var memory = engine_.Assets!.Database.Memory;
        uint def = engine_.Weapons.BG_GetWeaponDef(ps.weapon);
        if (memory.U8(def + L.WeaponDef.fuelTankWeapon) == 0)
            return;
        byte[] image = ps.image ?? throw new HksTrapException(0x007ab8ff, "CG_DrawPlayerFuelAmmoValue: the predicted player state has no image");
        int record = HeldWeaponRecord(ps, ps.weapon);
        int tankTime = record < 0 ? 0 : BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(record + 0xc));
        float used = (float)tankTime / (float)memory.I32(def + L.WeaponDef.iTankLifeTime);
        if (Dvars.Dvar_GetInt(Dv("cg_fuelHudVersion"u8) ?? throw new InvalidOperationException("cg_fuelHudVersion is not registered")) != 0)
            return;
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        uint icon = memory.U32(def + L.WeaponDef.hudIcon);
        CL_DrawStretchPic(p, rect.X, rect.Y, rect.W, rect.H, rect.HorzAlign, rect.VertAlign, 0.0f, 0.0f, 1.0f, 1.0f, color, icon);
        if (used > 0.0f)
            CL_DrawStretchPic(p, rect.X, rect.Y, used * rect.W, rect.H, rect.HorzAlign, rect.VertAlign, 0.0f, 0.0f, used, 1.0f, GaugeFill,
                icon);
    }

    // ===== t6mp 00795c10: ClipCounterWeapIdx (server 00413280) / GetWeaponAltIndex (t6mp 00795ba0, server 004131c0) =====
    // 0 for no weapon and for a weapon without a clip counter that is no fuel tank weapon; a counter of type 6
    // (AMMO_COUNTER_CLIP_ALTWEAPON) resolves to the alt weapon (GetWeaponAltIndex).
    uint AmmoCounterWeapon(LuiCodCgame cg, uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return 0;
        var memory = engine_.Assets!.Database.Memory;
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        int counter = memory.I32(def + L.WeaponDef.ammoCounterClip);
        if (counter == 0 && memory.U8(def + L.WeaponDef.fuelTankWeapon) == 0)
            return 0;
        if (counter == 6)
        {
            var queries = engine_.HudWeaponQueries;
            if (queries == null)
                return 0;
            if (memory.I32(def + L.WeaponDef.inventoryType) == 3)
            {
                uint altMode = queries.AltWeapon(weapon);
                return (altMode & 0xff) != 0 ? altMode : cg.predictedPlayerState.lastWeaponAltModeSwitch;
            }
            uint alt = queries.AltWeapon(weapon);
            if (alt == 0 || (alt & 0xff) == 0)
                return 0;
            uint altDef = engine_.Weapons.BG_GetWeaponDef(alt);
            return memory.I32(altDef + L.WeaponDef.ammoCounterClip) == 6 ? 0 : alt;
        }
        return weapon;
    }

    // ===== t6mp 006ccd30: CG_DrawFuelTankPercentage(lcn, rect, font, fontscale, color, textStyle, textX, textY) =====
    // With cg_fuelHudVersion 1: the fuel left in per cent ("%03i"), reddish under 30.
    internal void CG_DrawFuelTankPercentage(int localClientNum, Rect rect, uint font, float fontscale, Vector4 color, int textStyle,
        float textX, float textY)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x006ccd34, "CG_DrawFuelTankPercentage: cgArray is NULL");
        LuiCodPlayerState ps = cg.predictedPlayerState;
        if ((ps.eFlags & 0x4000) != 0 && Dvars.Dvar_GetBool(Dv("player_disableWeaponsOnVehicle"u8) ??
                throw new InvalidOperationException("player_disableWeaponsOnVehicle is not registered")))
            return;
        if ((ps.eFlags & 0x300) != 0 && ps.weaponstate is not (0x2c or 0x2d or 0x2e))
            return;
        float fade = (ps.weapFlags & 0x80) != 0 ? 0.0f : CG_GetWeaponHudFadeAlpha(cg, 0.0f, cg.ammoFadeTime, 0);
        color.W *= fade;
        if (color.W == 0.0f)
            return;
        var memory = engine_.Assets!.Database.Memory;
        uint weapon = AmmoCounterWeapon(cg, CG_GetSelectedWeapon(cg));
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        if (weapon == 0 || (weapon & 0xff) == 0)
            return;
        int version = Dvars.Dvar_GetInt(Dv("cg_fuelHudVersion"u8) ?? throw new InvalidOperationException("cg_fuelHudVersion is not registered"));
        if (memory.U8(def + L.WeaponDef.fuelTankWeapon) == 0 || version != 1)
            return;
        if (memory.U8(def + L.WeaponDef.suppressAmmoReserveDisplay) != 0)
            return;
        byte[] image = ps.image ?? throw new HksTrapException(0x0063f550, "CG_DrawFuelTankPercentage: the predicted player state has no image");
        int record = HeldWeaponRecord(ps, weapon);
        int tankTime = record < 0 ? 0 : BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(record + 0xc));
        int left = 100 - (int)((float)tankTime / (float)memory.I32(def + L.WeaponDef.iTankLifeTime) * 100.0f);
        if (left < 30)
        {
            color.X = 1.0f;
            color.Y = 0.30000001192092896f;
            color.Z = 0.30000001192092896f;
        }
        byte[] text = new byte[0x40];
        LuiCodSeam.Com_sprintf(text, 0x40, "%03i"u8, left);
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), Terminated(text), 0x7fffffff, font, textX + rect.X, rect.Y + textY,
            rect.HorzAlign, rect.VertAlign, fontscale, color, textStyle);
    }

    // ===== t6mp 007b0ea0: the airburst digit strip (lcn [eax], value [ecx], rect [esi], color, material) =====
    // The material is a strip of ten digits (0.1 of its width each): the value's decimal digits from the last, each one
    // rect width further left.
    void DrawAirburstNumber(int localClientNum, uint value, Rect rect, Vector4 color, uint material)
    {
        const float digitWidth = 0.10000000149011612f;
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        uint place = 0;
        do
        {
            uint digit = value % 10;
            value /= 10;
            float s0 = digitWidth * (float)digit;
            float x = (float)((double)rect.X - (double)(float)place * (double)rect.W);
            CL_DrawStretchPic(p, x, rect.Y, rect.W, rect.H, rect.HorzAlign, rect.VertAlign, s0, 0.0f, s0 + digitWidth, 1.0f, color, material);
            ++place;
        }
        while (value != 0);
    }

    // The distance in metres, truncated: (unsigned) units * 0.0254 on the x87 stack.
    static uint AirburstMeters(uint units) => (uint)(long)((double)units * (double)0.02539999969303608f);

    // ===== t6mp 007b0fd0: CG_DrawAirburstCurrentDistance(lcn, rect [esi], color, material) =====
    internal void CG_DrawAirburstCurrentDistance(int localClientNum, Rect rect, Vector4 color, uint material)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007b0fd3, "CG_DrawAirburstCurrentDistance: cgArray is NULL");
        DrawAirburstNumber(localClientNum, AirburstMeters(cg.crosshairTraceDistance), rect, color, material);
    }

    // ===== t6mp 007b1030: CG_DrawAirburstMarkDistance(lcn, rect, color, material) =====
    // Green for cg_airburstLaseFlashTime seconds after the mark ended.
    internal void CG_DrawAirburstMarkDistance(int localClientNum, Rect rect, Vector4 color, uint material)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007b1039, "CG_DrawAirburstMarkDistance: cgArray is NULL");
        uint meters = AirburstMeters(cg.airburstMarkDistance);
        float flash = Dvars.Dvar_GetFloat(Dv("cg_airburstLaseFlashTime"u8) ??
            throw new InvalidOperationException("cg_airburstLaseFlashTime is not registered"));
        if ((double)flash * (double)1000.0f + (double)cg.airburstMarkEndTime > (double)cg.time)
            color = new(0.0f, 0.8999999761581421f, 0.0f, 1.0f);
        DrawAirburstNumber(localClientNum, meters, rect, color, material);
    }

    // ===== t6mp 007b1120: CG_DrawAirburstMarkTimer(lcn, rect [esi], material, color) =====
    // While a mark is in progress: the part of cg_airburstLaseTime still to go, as the right part of the rect.
    internal void CG_DrawAirburstMarkTimer(int localClientNum, Rect rect, uint material, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007b1129, "CG_DrawAirburstMarkTimer: cgArray is NULL");
        float laseTime = Dvars.Dvar_GetFloat(Dv("cg_airburstLaseTime"u8) ?? throw new InvalidOperationException("cg_airburstLaseTime is not registered"));
        if (cg.airburstMarkInProgress == 0)
            return;
        float left = 1.0f - (float)(cg.time - cg.airburstMarkStartTime) / (laseTime * 1000.0f);
        if (!(left >= 0.0f) || !(1.0f >= left))
            return;
        float width = left * rect.W;
        CL_DrawStretchPic(ScrPlace_GetView(localClientNum), rect.W - width + rect.X, rect.Y, width, rect.H, rect.HorzAlign, rect.VertAlign,
            0.0f, 0.0f, 1.0f, left, color, material);
    }
}
