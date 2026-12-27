using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The in-game compass custom elements of the UIElement method table (t6mp 00c8dba0; retail LUI_CustomElements.obj /
// the cgame's compass passes): setupCompassUnderlay (entry 86, 0050b220), setupCompassItems (87, 004c5ae0),
// setupCompassOverlay (88, 004108e0) and the render callbacks / passes they install. C# transcription of the BlackOps2
// reconstruction's modules/lui_pc/lui_element_compass.cpp, lui_element_compass_items*.cpp, each checked against the
// t6mp disassembly in its banner (where the two differ the banner says so and t6mp wins).
//
// The cgame state is LuiCodEngine's model (LuiCodCgame.cs, LuiCodCgame.Compass.cs). The compass passes read, besides
// cg_t, the cgame's compass tracking arrays (s_compassDogs / Turrets / GuidedMissiles / Helicopters / Vehicles /
// Actors / FakeFire / Artillery / Obituary, filled by the cgame's entity processing when such entities are in a
// snapshot). The port does not model that processing: every entry is the zeroed .bss entry (entityNum 0, lastUpdate
// 0, handle 0 ...), which each pass skips at the entry test transcribed below; an entry that would pass the test (the
// icon draws) is a loud trap. The client entities' eType (centity_t +0x2b4) is not modelled either (the zeroed value,
// reported once).
//
// Not modelled / not transcribed, and reported: the s_cmdList->check bracket (+0x400 / -0x400 around a command) is a
// debug counter with no rendering effect and is left out; the sinf / cosf of the rotated rectangle are the double
// precision results rounded to float (LUI_sse2_sinf's rule; __libm_sse2_sinf / cosf are not bit-verified here).
// ============================================================================

internal static partial class Lui
{
    // ---- the callbacks (element +0xe0) --------------------------------------------------------------------------
    public const uint T6_LUIElement_CompassRenderUnderlay_desc = 0x0087fd30;
    public const uint T6_LUIElement_CompassRenderItems_desc = 0x0087ff80;
    public const uint T6_LUIElement_CompassRenderOverlay_desc = 0x00880170;

    // ---- the UIElement methods (HavokScript C functions) --------------------------------------------------------
    public const uint T6_LUI_LuaCall_LUIElement_SetupCompassUnderlay_desc = 0x0050b220;   // entry 86
    public const uint T6_LUI_LuaCall_LUIElement_SetupCompassItems_desc = 0x004c5ae0;      // entry 87
    public const uint T6_LUI_LuaCall_LUIElement_SetupCompassOverlay_desc = 0x004108e0;    // entry 88

    // compassType (element +0xb8, a signed short): 0 the partial (rotating) minimap, 1 the full map.
    const int COMPASS_TYPE_PARTIAL = 0, COMPASS_TYPE_FULL = 1;

    static int compassNativesRegistered_;

    /// <summary>Registers the compass element methods and their render callbacks at their t6mp addresses.
    /// Idempotent; the LUI host calls it with the other HUD natives.</summary>
    public static void LUI_RegisterCompassElementNatives()
    {
        if (Interlocked.Exchange(ref compassNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupCompassUnderlay_desc, LUI_LuaCall_LUIElement_SetupCompassUnderlay_desc, nameof(LUI_LuaCall_LUIElement_SetupCompassUnderlay_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupCompassItems_desc, LUI_LuaCall_LUIElement_SetupCompassItems_desc, nameof(LUI_LuaCall_LUIElement_SetupCompassItems_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupCompassOverlay_desc, LUI_LuaCall_LUIElement_SetupCompassOverlay_desc, nameof(LUI_LuaCall_LUIElement_SetupCompassOverlay_desc));
        LUI_RegisterRenderCallback(T6_LUIElement_CompassRenderUnderlay_desc, LUIElement_CompassRenderUnderlay_desc, nameof(LUIElement_CompassRenderUnderlay_desc));
        LUI_RegisterRenderCallback(T6_LUIElement_CompassRenderItems_desc, LUIElement_CompassRenderItems_desc, nameof(LUIElement_CompassRenderItems_desc));
        LUI_RegisterRenderCallback(T6_LUIElement_CompassRenderOverlay_desc, LUIElement_CompassRenderOverlay_desc, nameof(LUIElement_CompassRenderOverlay_desc));
    }

    // =========================================================================================================
    // Shared state helpers
    // =========================================================================================================

    static LuiCodCgame CompassCg(uint address) =>
        LuiCodEngine.Current.cgArray ?? throw new HksTrapException(address, "the compass: cgArray is NULL (retail dereferences it)");

    static LuiCodSnapshot CompassNextSnap(LuiCodCgame cg, uint address) =>
        cg.nextSnap ?? throw new HksTrapException(address, "the compass: cgArray->nextSnap is NULL (retail dereferences it)");

    static float CompassDvarFloat(ReadOnlySpan<byte> name) => Dvars.Dvar_GetFloat(LuiDvar(name));

    // t6mp 0065cd80 (the reference's LUI_CoD_T1Seam_IsSpectatingOrDemoFreeCam_desc): spectating or a shoutcast demo.
    static bool CompassSpectating(int localClientNum) => LuiCod.LuiCod.IsSpectatingOrDemoFreeCam_desc(localClientNum);

    // The inline visibility-bit tests of the compass passes (0087adfb, 0087f240): sharedUiInfo.visibilityBits[lcn]
    // (029862a0, computed every frame by 006ad2f0: LuiCod/LuiCodVisibilityBits.cs) & (1 << bit).
    static bool CompassVisibilityBit(int localClientNum, int bit)
    {
        var engine = LuiCodEngine.Current;
        return (engine.visibilityBits[localClientNum] & (1UL << bit)) != 0;
    }

    // A cgMedia material (CG_RegisterGraphics, 007a9c70..: Material_RegisterHandle(name, 7, 1, -1) 00734000 stores the
    // handle at its cgMedia slot): the database's material of that name (the default material when the zones hold none,
    // as the registration returns).
    static uint CompassMaterial(ReadOnlySpan<byte> name)
    {
        uint material = RequireAssets().FindMaterial(name);
        return material != 0 ? material : RequireAssets().DefaultMaterial;
    }

    // The eType (+0x2b4) of the client entity a zeroed tracking entry names (entityNum 0): not modelled, the zeroed
    // value 0, reported once.
    static int CompassTrackedEntityType(LuiCodCgame cg, string reader)
    {
        cg.Read("cg_entities.eType", reader);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0041d3d0: CG_GetWeaponHudFadeAlpha(lcn, fadeVal, displayStartTime, duration): 0 when hud_enable (011423c8)
    // is off, there is no cgArray or cg->drawHud (+0x695b4) is 0, or 00684540(lcn) (PC: true) says no; 1 for fadeVal
    // 0 (ordered compare); the time fade otherwise (not transcribed: every caller here passes 0).
    // ---------------------------------------------------------------------------------------------------------
    static float CG_GetWeaponHudFadeAlpha(int localClientNum, float fadeVal, int displayStartTime, int duration)
    {
        if (!Dvars.Dvar_GetBool(LuiDvar("hud_enable"u8)))
            return 0.0f;
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.drawHud == 0)
            return 0.0f;
        if (fadeVal == 0.0f)
            return 1.0f;
        throw new HksTrapException(0x0041d41e, "CG_GetWeaponHudFadeAlpha's timed fade (fadeVal != 0) is not transcribed");
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006c2a00: CG_FadeCompass(lcn, compassFadeTime, compassType): 1 for a compass type other than 0 or in the
    // zombies session mode (0064a740(4)); else CG_GetWeaponHudFadeAlpha(lcn, 0.0, compassFadeTime, duration) with
    // duration = fistp(0.0f + 9.313225746154785e-10 (00c085f8)) = 0.
    // ---------------------------------------------------------------------------------------------------------
    static float CG_FadeCompass(int localClientNum, int compassFadeTime, int compassType)
    {
        if (compassType != 0)
            return 1.0f;
        if (LuiCodSeam.LUI_CoD_MPSeam_SessionModeIsMode(4))
            return 1.0f;
        int duration = (int)Math.Round(0.0 + 9.313225746154785e-10, MidpointRounding.ToEven);
        return CG_GetWeaponHudFadeAlpha(localClientNum, 0.0f, compassFadeTime, duration);
    }

    static float LUIX_CompassFade(int localClientNum, int compassType, LuiCodCgame cg)
    {
        cg.Read("cg.compassFadeTime", "CG_FadeCompass (006c2a00)");
        return CG_FadeCompass(localClientNum, cg.compassFadeTime, compassType);
    }

    // t6mp 006a5620: cg->scramblerEnemyAlpha (+0x81e54), returned on the x87 stack.
    static float CG_GetScramblerEnemyAlpha(LuiCodCgame cg)
    {
        cg.Read("cg.scramblerEnemyAlpha", "the compass (006a5620)");
        return cg.scramblerEnemyAlpha;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00625770: BG_GetViewmodelWeaponIndex(ps): (weapFlags & 2) with weaponstate 0x16..0x1d -> ps +0x1a4;
    // weaponstate 0x13..0x15 -> ps +0x1cc unless 005ecac0(weapon) or weaponstate 0x15; else ps->weapon (+0x1b8).
    // ---------------------------------------------------------------------------------------------------------
    static uint BG_GetViewmodelWeaponIndex(LuiCodCgame cg, LuiCodPlayerState ps) => T6.Content.LuiCod.LuiCod.VisViewmodelWeapon(cg, ps);

    // Share the registered variant and leading attachment lookup with HUD visibility.
    static bool BG_WeaponHasPerk(uint weapon, int perk) => T6.Content.LuiCod.LuiCod.VisWeaponHasPerk(weapon, perk);

    // BG_HasPerk(ps, perk) as the compass inlines it (00879cba, 004cff9d): the player state's perk bits (+0x548), else
    // the view weapon's (00625770 -> 00449d90).
    static bool BG_HasPerk(LuiCodCgame cg, LuiCodPlayerState ps, int perk)
    {
        cg.Read("predictedPlayerState.perks", "BG_HasPerk (the compass)");
        if (((ps.perks[perk >> 5] >> (perk & 0x1f)) & 1) != 0)
            return true;
        return BG_WeaponHasPerk(BG_GetViewmodelWeaponIndex(cg, ps), perk);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004cff80: CG_IsRadarJammed(lcn): ps = CG_GetPredictedPlayerState (005b5f30); with cg->globalScramblerActive
    // (+0x81e50) and neither perk 31 (ps +0x548 bit 31) nor the view weapon's perk 31: jammed; otherwise jammed exactly
    // when cg->inKillCam (+0x69928).
    // ---------------------------------------------------------------------------------------------------------
    static bool CG_IsRadarJammed(int localClientNum, LuiCodCgame cg)
    {
        var ps = cg.predictedPlayerState;
        cg.Read("cg.globalScramblerActive", "CG_IsRadarJammed (004cff80)");
        if (cg.globalScramblerActive != 0)
        {
            cg.Read("predictedPlayerState.perks", "CG_IsRadarJammed (004cff80)");
            if ((ps.perks[0] >> 31) == 0 && !BG_WeaponHasPerk(BG_GetViewmodelWeaponIndex(cg, ps), 0x1f))
                return true;
        }
        return cg.inKillCam != 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // The icon fade every compass pass inlines (0087949f..008794f6, 0087e1d9..0087e227, ...): the full map of a
    // spectator / shoutcaster: 1; else 1 - scramblerEnemyAlpha (x87), 0 while the radar is jammed, clamped below at 0.
    // ---------------------------------------------------------------------------------------------------------
    static float LUIX_CompassFadeIcons(int localClientNum, int compassType, LuiCodCgame cg)
    {
        if (compassType == COMPASS_TYPE_FULL && CompassSpectating(localClientNum))
            return 1.0f;
        float fade = (float)(1.0 - CG_GetScramblerEnemyAlpha(cg));
        if (CG_IsRadarJammed(localClientNum, cg))
            return 0.0f;
        return 0.0f > fade ? 0.0f : fade;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 005820b0: LUI_CustomDrawRectRot(element, root, x0, y0, x1, y1, r, g, b, a, material, pivotX, pivotY, angle,
    // L): the rectangle and the pivot projected through the root (00694f40); a premultiplied material (gameFlags &
    // 0x1000) scales r, g, b by a; the four corners (TL, TR, BL, BR) rotated about the pivot by sinf / cosf of the
    // angle (004da5e0), each through the current LUI transform, and one immediate UI quad (st (0,0) (1,0) (0,1) (1,1))
    // with the current stencil value (0059d400).
    // ---------------------------------------------------------------------------------------------------------
    static void LUI_CustomDrawRectRot(uint element, uint root, float x0, float y0, float x1, float y1, float r, float g,
                                      float b, float a, uint material, float pivotX, float pivotY, float angle, uint L)
    {
        LUI_UnitsToProjectedUnits(x0, y0, x1, y1, root, out float px0, out float py0, out float px1, out float py1);
        LUI_UnitsToProjectedUnits(pivotX, pivotY, x1, y1, root, out float cx, out float cy, out _, out _);
        if ((LUI_Material_GameFlags(material) & 0x1000) != 0)
        {
            r = r * a;
            g = g * a;
            b = b * a;
        }
        uint packed = R_ConvertColorToBytes(r, g, b, a);
        Span<float> st = [0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 1.0f, 1.0f, 1.0f];
        float sin = (float)Math.Sin(angle);
        float cos = (float)Math.Cos(angle);
        Span<float> xyz = stackalloc float[12];
        RotateCorner(xyz, 0, px0, py0, cx, cy, sin, cos);
        RotateCorner(xyz, 3, px1, py0, cx, cy, sin, cos);
        RotateCorner(xyz, 6, px0, py1, cx, cy, sin, cos);
        RotateCorner(xyz, 9, px1, py1, cx, cy, sin, cos);
        for (int i = 0; i != 4; ++i)
            LUI_ApplyTransformsToPoint(ref xyz[i * 3], ref xyz[i * 3 + 1], ref xyz[i * 3 + 2]);
        ReadOnlySpan<uint> color = [packed];
        R_AddCmdDrawUIQuads(material, 1, xyz, st, color, LUI_CoD_stencilValue_desc);
    }

    // 004da5e0's per-corner order: x' = (dx * cos - dy * sin) + pivotX, y' = (dy * cos + dx * sin) + pivotY, z = 0.
    static void RotateCorner(Span<float> xyz, int at, float x, float y, float cx, float cy, float sin, float cos)
    {
        float dx = x - cx;
        float dy = y - cy;
        float rx = dx * cos;
        float product = dy * sin;
        rx = rx - product;
        xyz[at] = rx + cx;
        float ry = dy * cos;
        product = dx * sin;
        ry = ry + product;
        xyz[at + 1] = ry + cy;
        xyz[at + 2] = 0.0f;
    }

    // t6mp 005ace00: LUI_CustomDrawRectRot about the rectangle's centre: pivot = ((x1 - x0) * 0.5 + x0,
    // (y1 - y0) * 0.5 + y0), then 005820b0.
    static void LUI_CustomDrawRectRotCentered(uint element, uint root, float x0, float y0, float x1, float y1, float r,
                                              float g, float b, float a, uint material, float angle, uint L)
    {
        float pivotY = (y1 - y0) * 0.5f + y0;
        float pivotX = (x1 - x0) * 0.5f + x0;
        LUI_CustomDrawRectRot(element, root, x0, y0, x1, y1, r, g, b, a, material, pivotX, pivotY, angle, L);
    }

    // =========================================================================================================
    // Underlay (setupCompassUnderlay, entry 86)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00878ff0: LUIElement_Compass_Map (EDI = compassType, [esp+4] lcn, [esp+8] element, ...): spectatingFree =
    // the full map of a spectator (0065cd80); fade = CG_FadeCompass; material = cg->compassMapMaterial (+0x69844);
    // generic param 0 = 0; with cg->globalScramblerActive and not spectatingFree: param.y = 0.15 (00c658c8) and the
    // scrambled material (+0x69848). Radar jammed and not spectatingFree: fade *= the icon fade (1 for a spectating
    // full map, else max(1 - scramblerEnemyAlpha, 0)), param.x = compassType == 0, param.y = 1; otherwise fade *=
    // LUIX_CompassFadeIcons. R_AddCmdSetCustomConstant(CONST_SRC_CODE_GENERIC_PARAM0 (00734330: 0xa9), param). fade 0:
    // nothing more. The partial map: the map's world rectangle placed about the element centre by the view origin
    // (refdef.vieworg +0x4d8c4) against the map's upper-left (+0x6984c) and north (+0x6983c) at height /
    // compassMaxRange, rotated by (refdefViewAngles[YAW] (+0x648f4) - compassNorthYaw (+0x69838)) * pi/180 (00c2a258)
    // about the centre (005820b0) in white at fade * alpha. The full map: the element rectangle (005c9a30).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_Map(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x0087901a);
        bool spectatingFree = compassType == 1 && CompassSpectating(localClientNum);
        float fade = LUIX_CompassFade(localClientNum, compassType, cg);
        cg.Read("cg.compassMapMaterial", "the compass map (00878ff0)");
        uint material = cg.compassMapMaterial;
        var param = Vector4.Zero;
        if (cg.globalScramblerActive != 0 && !spectatingFree)
        {
            param.Y = BitConverter.Int32BitsToSingle(0x3e19999a);
            material = cg.compassMapScrambledMaterial;
        }
        if (CG_IsRadarJammed(localClientNum, cg) && !spectatingFree)
        {
            float iconFade = 1.0f;
            if (!(compassType == 1 && CompassSpectating(localClientNum)))
            {
                iconFade = (float)(1.0 - CG_GetScramblerEnemyAlpha(cg));
                if (0.0f > iconFade)
                    iconFade = 0.0f;
            }
            fade = fade * iconFade;
            param.X = compassType == 0 ? 1.0f : 0.0f;
            param.Y = 1.0f;
        }
        else
        {
            fade = fade * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        }
        R_AddCmdSetCustomConstant(0xa9, param);
        if (fade == 0.0f)
            return;
        if (material == 0)
            throw new HksTrapException(0x0087901a, "the compass map: cg->compassMapMaterial is NULL (the level's minimap configstring is not sourced; retail dereferences it)");
        float left = F(element, HL.LUIElement.globalLeft), top = F(element, HL.LUIElement.globalTop);
        float right = F(element, HL.LUIElement.globalRight), bottom = F(element, HL.LUIElement.globalBottom);
        float width = right - left;
        float height = bottom - top;
        float centerX = width * 0.5f + left;
        float centerY = height * 0.5f + top;
        float range = CompassDvarFloat("compassMaxRange"u8);
        if (compassType != 0)
        {
            LUI_CustomDrawRect(element, root, left, top, left + width, top + height, 1.0f, 1.0f, 1.0f, fade * alpha,
                               material, L);
            return;
        }
        cg.Read("cg.refdef.vieworg", "the compass map (00878ff0)");
        cg.Read("cg.compassMap", "the compass map (00878ff0)");
        float dy = cg.refdefVieworg[1] - cg.compassMapUpperLeft[1];
        float dx = cg.refdefVieworg[0] - cg.compassMapUpperLeft[0];
        float scale = height / range;
        float negNorthX = -cg.compassNorth[0];
        float northY = cg.compassNorth[1];
        float vertical = dy * -northY;
        vertical = vertical + dx * negNorthX;
        vertical = vertical * scale;
        float mapY0 = centerY - vertical;
        float horizontal = dy * negNorthX;
        horizontal = horizontal + dx * northY;
        horizontal = horizontal * scale;
        float mapX0 = centerX - horizontal;
        float angle = (cg.refdefViewAngles[1] - cg.compassNorthYaw) * BitConverter.Int32BitsToSingle(0x3c8efa35);
        float mapY1 = cg.compassMapWorldSize[1] * scale + mapY0;
        float mapX1 = cg.compassMapWorldSize[0] * scale + mapX0;
        LUI_CustomDrawRectRot(element, root, mapX0, mapY0, mapX1, mapY1, 1.0f, 1.0f, 1.0f, fade * alpha, material,
                              centerX, centerY, angle, L);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087adf0: LUIElement_Compass_Objectives: nothing unless visibility bit 45; then the local clientinfo's
    // infoValid, the fades, and the 32 snapshot objectives / 32 client objectives in state 1, each through the
    // objective icon worker 004b4690 (Lui/LuiElementCompassObjectives.cs).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_Objectives(int localClientNum, int compassType, uint element, uint root, float alpha,
                                              uint L, bool stencilToPartialMap)
    {
        if (!CompassVisibilityBit(localClientNum, 45))
            return;
        // 0087ae13..0087aeb4: the local (nextSnap) clientinfo must be valid; fade = CG_FadeCompass(lcn,
        // compassFadeTime, type) (006c2a00); the icon fade 1.0 for a spectating full map, else 1 - the scrambler alpha
        // (006a5620), 0 when the radar is jammed (004cff80), clamped at 0; nothing when fade * icon fade == 0.
        var cg = CompassCg(0x0087ae13);
        var next = CompassNextSnap(cg, 0x0087ae19);
        var clientInfo = cg.clientinfo[next.ps.clientNum];
        if (!clientInfo.infoValid)
            return;
        float fade = CG_FadeCompass(localClientNum, cg.compassFadeTime, compassType);
        float iconFade;
        if (compassType == 1 && CompassSpectating(localClientNum))
        {
            iconFade = 1.0f;
        }
        else
        {
            iconFade = 1.0f - CG_GetScramblerEnemyAlpha(cg);
            if (CG_IsRadarJammed(localClientNum, cg))
                iconFade = 0.0f;
            else if (0.0f > iconFade)
                iconFade = 0.0f;
        }
        if (iconFade * fade == 0.0f)
            return;
        // 0087aec1..0087aefa: the up-yaw vector (0057af10, into a local the loop does not pass on), the shoutcaster
        // colours (00878b20: the worker's map-info slot) and Dvar_GetFloat(compassMaxRange) (01079d78, discarded).
        _ = LUIX_CompassPlayerYawVector(cg);
        int slot = CompassShoutcasterColors(localClientNum, compassType, clientInfo) ? 1 : 0;
        _ = CompassDvarFloat("compassMaxRange"u8);
        // 0087aeff..0087af51: the snapshot's 32 objectives (nextSnap->ps.objective, +0x5fc; the port's
        // cg.predictedObjectives) in state 1, banks 0..31.
        cg.Read("predictedPlayerState.objective", "the compass objectives (0087af01)");
        for (int i = 0; i != 32; ++i)
        {
            if (cg.predictedObjectives[i].state == 1)
                LUIX_DrawCompassObjective(localClientNum, cg, slot, element, root, alpha, L, cg.predictedObjectives[i], i,
                                          compassType, stencilToPartialMap);
        }
        // 0087af53..0087afa1: the cgame's 32 client script objectives (cg +0x68f60) in state 1, banks 32..63.
        for (int i = 0; i != 32; ++i)
        {
            if (cg.clientObjectives[i].state == 1)
                LUIX_DrawCompassObjective(localClientNum, cg, slot, element, root, alpha, L, cg.clientObjectives[i], 32 + i,
                                          compassType, stencilToPartialMap);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00879440: LUIElement_Compass_FriendlyScrambler: passAlpha = CG_FadeCompass * the icon fade; 0: nothing.
    // Then the 16 CompassScrambler entries (cg +0x81e68, handle +0xc): an entry with handle 0 is skipped; a live one
    // draws compass_scrambler_large (not transcribed: a loud trap).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_FriendlyScrambler(int localClientNum, int compassType, uint element, uint root,
                                                     float alpha, uint L)
    {
        var cg = CompassCg(0x00879451);
        var next = CompassNextSnap(cg, 0x00879457);
        float passAlpha = LUIX_CompassFadeIcons(localClientNum, compassType, cg) * LUIX_CompassFade(localClientNum, compassType, cg);
        if (passAlpha == 0.0f)
            return;
        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        float scramblerSize = (height / CompassDvarFloat("compassMaxRange"u8)) * 2000.0f;
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        bool spectating = compassType == 1 && CompassSpectating(localClientNum);
        float elemR = F(element, HL.LUIElement.red), elemG = F(element, HL.LUIElement.green);
        float elemB = F(element, HL.LUIElement.blue), elemA = F(element, HL.LUIElement.alpha);
        uint mat = CompassMaterial("compass_scrambler_large"u8);
        Span<float> unclipped = stackalloc float[2];
        Span<float> worldPos = stackalloc float[2];
        Span<float> color = stackalloc float[4];
        cg.Read("cg.compassScrambler", "the friendly scrambler pass (00879440)");
        for (int i = 0; i != 16; ++i)
        {
            if (cg.compassScramblerHandles[i] == 0)
                continue;
            worldPos[0] = cg.compassScramblerPos[i * 2];
            worldPos[1] = cg.compassScramblerPos[i * 2 + 1];
            LUI_WorldPosToCompass(cg, compassType, width, height, yaw, cg.refdefVieworg, worldPos, Span<float>.Empty, unclipped);
            float left = centerX - scramblerSize * 0.5f + unclipped[0];
            float top = centerY - scramblerSize * 0.5f + unclipped[1];
            color[0] = elemR; color[1] = elemG; color[2] = elemB;
            color[3] = elemA > passAlpha ? passAlpha : elemA;
            if (!spectating)
                color[3] *= 1.0f - CG_GetScramblerEnemyAlpha(cg);
            if (!spectating && cg.colorBlindAssist != 0)
            {
                CompassUnpackedRgb("cg_TeamColor_MyTeamAlt"u8, color);
            }
            else
            {
                color[0] = BitConverter.Int32BitsToSingle(0x3f024dd3);
                color[1] = BitConverter.Int32BitsToSingle(0x3f45a1cb);
                color[2] = BitConverter.Int32BitsToSingle(0x3f0978d5);
            }
            LUI_CustomDrawRect(element, root, left, top, left + scramblerSize, top + scramblerSize,
                               color[0], color[1], color[2], color[3] * alpha, mat, L);
        }
    }

    // t6mp 00879960: LUI_Element_Compass_FriendlyRadar: draws the expanding local-radar ring (cgMedia.compass_radarline).
    static void LUI_Element_Compass_FriendlyRadar(int localClientNum, int compassType, uint element, uint root,
                                                  float alpha, uint L)
    {
        var cg = CompassCg(0x0087996e);
        cg.Read("cg.hasLocalRadar", "the friendly radar pass (00879960)");
        if (cg.hasLocalRadar == 0)
            return;
        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        float range = CompassDvarFloat("compassMaxRange"u8);
        float gateAlpha = F(element, HL.LUIElement.alpha) * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        if (gateAlpha == 0.0f)
            return;
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        Span<float> unclipped = stackalloc float[2];
        LUI_WorldPosToCompass(cg, compassType, width, height, yaw, cg.refdefVieworg, cg.localRadarPos, Span<float>.Empty, unclipped);
        float radius = CompassDvarFloat("compassLocalRadarRadius"u8) * cg.localRadarProgress;
        float scale = compassType == 0 ? height / range : height / cg.compassMapWorldSize[1];
        radius *= scale;
        float radarAlpha = 1.0f - (cg.localRadarProgress - 0.5f) * 2.0f;
        if (radarAlpha < 0.0f)
            radarAlpha = 0.0f;
        radarAlpha *= alpha;
        float left = centerX + unclipped[0] - radius;
        float top = centerY + unclipped[1] - radius;
        float diameter = radius * 2.0f;
        LUI_CustomDrawRect(element, root, left, top, left + diameter, top + diameter,
                           F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                           F(element, HL.LUIElement.blue), radarAlpha, CompassMaterial("compass_radarline"u8), L);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087fd30: LUIElement_CompassRenderUnderlay: nothing unless the createfx dvar string I_stricmp's equal to "".
    // compassType (element +0xb8, signed short) 0: compass_map_color_underlay over the element (element colour, element
    // alpha * alpha), the map, the objectives (stencilled to the partial map), the friendly scrambler and radar, then
    // mp_minimap_overlay the same way. Other types: the map, the friendly scrambler and radar.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_CompassRenderUnderlay_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        if (BgParse.I_stricmp(Dvars.Dvar_GetString(LuiDvar("createfx"u8)), ""u8) != 0)
            return;
        int compassType = I16(element, 0xb8);
        if (compassType == 0)
        {
            float drawAlpha = F(element, HL.LUIElement.alpha) * alpha;
            LUI_CustomDrawRect(element, root, F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                               F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom),
                               F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                               F(element, HL.LUIElement.blue), drawAlpha, CompassMaterial("compass_map_color_underlay"u8), L);
            LUIElement_Compass_Map(localClientNum, 0, element, root, alpha, L);
            LUIElement_Compass_Objectives(localClientNum, 0, element, root, alpha, L, true);
            LUIElement_Compass_FriendlyScrambler(localClientNum, 0, element, root, alpha, L);
            LUI_Element_Compass_FriendlyRadar(localClientNum, 0, element, root, alpha, L);
            LUI_CustomDrawRect(element, root, F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                               F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom),
                               F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                               F(element, HL.LUIElement.blue), drawAlpha, CompassMaterial("mp_minimap_overlay"u8), L);
            return;
        }
        LUIElement_Compass_Map(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_FriendlyScrambler(localClientNum, compassType, element, root, alpha, L);
        LUI_Element_Compass_FriendlyRadar(localClientNum, compassType, element, root, alpha, L);
    }

    // The three setup methods' shared body (0050b220, 004c5ae0, 004108e0): LUI_ToElement(L, 1); the compass type =
    // _ftol2 of tonumber(argument 2) (0 when absent), its low signed word stored at +0xb8; the render callback.
    static int LUIX_SetupCompass(uint L, uint render)
    {
        uint e = LUI_ToElement(L, 1);
        uint arg = LUI_ArgObj(L, 2);
        int compassType = arg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg))) : 0;
        SetU16(e, 0xb8, unchecked((ushort)compassType));
        SetU(e, HL.LUIElement.renderCallback, render);
        return 0;
    }

    // t6mp 0050b220: setupCompassUnderlay (the render 0087fd30). Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupCompassUnderlay_desc(uint L) =>
        LUIX_SetupCompass(L, T6_LUIElement_CompassRenderUnderlay_desc);

    // =========================================================================================================
    // Overlay (setupCompassOverlay, entry 88)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087f920: LUIElement_Compass_RadarEffects (EDI = element; lcn, compassType, root, alpha, L): nothing for a
    // spectating full map (0065cd80). The element rectangle (width, height, centre). The icon fade (1.0 for a spectating
    // full map, else max(1 - scramblerEnemyAlpha, 0), 0 when jammed) times the element alpha; 0 (ordered): nothing.
    // compassMaxRange; nothing without the predicted spy plane (+0x48550). Material cgMedia.compass_radarline
    // (011406f4), the element's colour, the line margin CG_GetRadarLineMargin (00878e20).
    //   Partial map (type 0): scale = height / range; the line's world offset (UL[1] * -N[0] + UL[0] * N[1] +
    //   (margin * 2 + worldSize[0]) * radarProgress) - margin against the view origin's (vieworg[1] * -N[0] +
    //   vieworg[0] * N[1]) gives x0 = (left - (view - line) * scale) + compassRadarLineThickness * 0.5 * scale (the
    //   element's LEFT edge, not its centre), x1 = x0 + width, y0 = centreY - worldSize[1] * scale * 0.5, y1 = y0 +
    //   worldSize[1] * scale; drawn rotated by (viewYaw - northYaw) * pi/180 about the element centre (005820b0) at
    //   drawAlpha * alpha.
    //   Full map: margin / worldSize[0]; nothing unless cg_hudMapRadarLineThickness > 0; the line centre
    //   ((m * 2 + 1) * radarProgress - m) * width + left, half width thickness * width * 0.5, the element's top and
    //   height (005c9a30) at drawAlpha * alpha.
    // The BlackOps2 reconstruction differs from t6mp twice, and t6mp wins: it scales the margin by -2.0 (t6mp: 2.0 at
    // 00d30a00) and starts the partial line at the centre (t6mp: the left edge, 0087fb1f).
    // ---------------------------------------------------------------------------------------------------------
    internal readonly record struct CompassRadarSweep(bool Rotated, float X0, float Y0, float X1, float Y1, float R, float G,
                                                      float B, float A, float PivotX, float PivotY, float Angle);

    internal static CompassRadarSweep? LUIX_CompassRadarSweep(int localClientNum, LuiCodCgame cg, int compassType,
                                                              ReadOnlySpan<float> rect, ReadOnlySpan<float> color, float alpha)
    {
        if (compassType == 1 && CompassSpectating(localClientNum))
            return null;
        float left = rect[0], top = rect[1];
        float width = rect[2] - left;
        float height = rect[3] - top;
        float centerX = width * 0.5f + left;
        float centerY = height * 0.5f + top;
        float drawAlpha = color[3] * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        if (drawAlpha == 0.0f)
            return null;
        float range = CompassDvarFloat("compassMaxRange"u8);
        cg.Read("predictedPlayerState.radarEnabled", "the radar effects pass (0087f920)");
        if (cg.predictedPlayerState.radarEnabled == 0)
            return null;
        if (compassType == 0)
        {
            float thickness = CompassDvarFloat("compassRadarLineThickness"u8);
            float scale = height / range;
            float progress = cg.radarProgress;
            float margin = LuiCod.LuiCod.CG_GetRadarLineMargin(cg);
            float negNorthX = -cg.compassNorth[0];
            float northY = cg.compassNorth[1];
            float line = cg.compassMapUpperLeft[1] * negNorthX;
            line = line + cg.compassMapUpperLeft[0] * northY;
            float sweep = margin * 2.0f;
            sweep = sweep + cg.compassMapWorldSize[0];
            sweep = sweep * progress;
            line = line + sweep;
            line = line - margin;
            cg.Read("cg.refdef.vieworg", "the radar effects pass (0087f920)");
            float view = cg.refdefVieworg[1] * negNorthX;
            view = view + cg.refdefVieworg[0] * northY;
            float angle = (cg.refdefViewAngles[1] - cg.compassNorthYaw) * BitConverter.Int32BitsToSingle(0x3c8efa35);
            view = view - line;
            float half = thickness * 0.5f;
            view = view * scale;
            float x0 = left - view;
            float mapHeight = cg.compassMapWorldSize[1] * scale;
            half = half * scale;
            x0 = x0 + half;
            float y0 = centerY - mapHeight * 0.5f;
            float y1 = mapHeight + y0;
            float x1 = x0 + width;
            return new CompassRadarSweep(true, x0, y0, x1, y1, color[0], color[1], color[2], drawAlpha * alpha, centerX,
                                         centerY, angle);
        }
        float normalized = LuiCod.LuiCod.CG_GetRadarLineMargin(cg) / cg.compassMapWorldSize[0];
        float lineThickness = CompassDvarFloat("cg_hudMapRadarLineThickness"u8);
        if (0.0f >= lineThickness)
            return null;
        float a = drawAlpha * alpha;
        float position = normalized * 2.0f;
        position = position + 1.0f;
        position = position * cg.radarProgress;
        position = position - normalized;
        position = position * width;
        float halfWidth = lineThickness * width;
        halfWidth = halfWidth * 0.5f;
        position = position + left;
        return new CompassRadarSweep(false, position - halfWidth, top, halfWidth + position, top + height, color[0],
                                     color[1], color[2], a, 0.0f, 0.0f, 0.0f);
    }

    static void LUIElement_Compass_RadarEffects(int localClientNum, int compassType, uint element, uint root, float alpha,
                                                uint L)
    {
        var cg = CompassCg(0x0087f9ba);
        Span<float> rect = [F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                            F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom)];
        Span<float> color = [F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                             F(element, HL.LUIElement.blue), F(element, HL.LUIElement.alpha)];
        if (LUIX_CompassRadarSweep(localClientNum, cg, compassType, rect, color, alpha) is not { } d)
            return;
        uint material = CompassMaterial("compass_radarline"u8);
        if (d.Rotated)
            LUI_CustomDrawRectRot(element, root, d.X0, d.Y0, d.X1, d.Y1, d.R, d.G, d.B, d.A, material, d.PivotX, d.PivotY,
                                  d.Angle, L);
        else
            LUI_CustomDrawRect(element, root, d.X0, d.Y0, d.X1, d.Y1, d.R, d.G, d.B, d.A, material, L);
    }

    // t6mp 00880170: LUIElement_CompassRenderOverlay: the createfx test, then the radar effects with the element's
    // compass type.
    public static void LUIElement_CompassRenderOverlay_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        if (BgParse.I_stricmp(Dvars.Dvar_GetString(LuiDvar("createfx"u8)), ""u8) != 0)
            return;
        LUIElement_Compass_RadarEffects(localClientNum, I16(element, 0xb8), element, root, alpha, L);
    }

    // t6mp 004108e0: setupCompassOverlay (the render 00880170). Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupCompassOverlay_desc(uint L) =>
        LUIX_SetupCompass(L, T6_LUIElement_CompassRenderOverlay_desc);

    // =========================================================================================================
    // Items (setupCompassItems, entry 87)
    // =========================================================================================================

    // The entry test of the passes that track entities by type (dogs ET 16, turrets 11, guided missiles 4,
    // helicopters 12): CG_GetEntity(entry.entityNum)->nextState.eType against the type. A zeroed entry names entity 0,
    // whose type is not modelled (0): never that type, the entry is skipped.
    static void LUIX_CompassTrackedEntities(LuiCodCgame cg, int count, int eType, string reader, uint drawAddress)
    {
        for (int i = 0; i != count; ++i)
        {
            if (CompassTrackedEntityType(cg, reader) != eType)
                continue;
            throw new HksTrapException(drawAddress, $"{reader}: the tracked entity's icon draw is not transcribed");
        }
    }

    // t6mp 00879cb0: LUIElement_Compass_Dogs: nothing without perk 51 (BG_HasPerk of the predicted player state); the
    // fades; the 8 tracked dogs (ET_DOG 16).
    static void LUIElement_Compass_Dogs(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x00879cb4);
        if (!BG_HasPerk(cg, cg.predictedPlayerState, 51))
            return;
        if (LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg) == 0.0f)
            return;
        LUIX_CompassTrackedEntities(cg, 8, 16, "the compass dogs pass (00879cb0)", 0x00879cb0);
    }

    // t6mp 0087a1b0: LUIElement_Compass_Turrets: the fades; the 32 tracked turrets (ET_TURRET 11).
    static void LUIElement_Compass_Turrets(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x0087a1b7);
        _ = CompassNextSnap(cg, 0x0087a1b7);
        if (LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg) == 0.0f)
            return;
        LUIX_CompassTrackedEntities(cg, 32, 11, "the compass turrets pass (0087a1b0)", 0x0087a1b0);
    }

    // t6mp 0087a820: LUIElement_Compass_GuidedMissiles: the fades; the 18 tracked missiles (ET_MISSILE 4).
    static void LUIElement_Compass_GuidedMissiles(int localClientNum, int compassType, uint element, uint root, float alpha,
                                                  uint L)
    {
        var cg = CompassCg(0x0087a824);
        _ = CompassNextSnap(cg, 0x0087a824);
        if (LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg) == 0.0f)
            return;
        LUIX_CompassTrackedEntities(cg, 18, 4, "the compass guided-missile pass (0087a820)", 0x0087a820);
    }

    static float LUIX_CompassItemRotation(LuiCodCgame cg, int compassType, float lastYaw)
    {
        float yaw = compassType == COMPASS_TYPE_PARTIAL ? cg.refdefViewAngles[1] : cg.compassNorthYaw;
        return AngleNormalize360(yaw - lastYaw) * BitConverter.Int32BitsToSingle(0x3c8efa35);
    }

    static bool LUIX_CompassEntryFiring(int localClientNum, int compassType, LuiCodCgame cg, LuiCodCompassActor entry)
    {
        int startTime = compassType == COMPASS_TYPE_FULL && CompassSpectating(localClientNum)
            ? entry.beginShoutCasterFadeTime
            : entry.beginFadeTime;
        if (startTime == 0)
            return false;
        float fadeSec = CompassDvarFloat("compassSoundPingFadeTime"u8);
        return (float)cg.time <= (float)startTime + fadeSec * 1000.0f;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087b150: LUIElement_Compass_Friendlies: walks all 18 entries, checks lastUpdate / enemy / local /
    // inVehicle, projects world pos, handles revive blink, colorblind assist, base + yelling + firing layers.
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_Friendlies(int localClientNum, int compassType, uint element, uint root, float alpha,
                                              uint L)
    {
        var cg = CompassCg(0x0087b167);
        if (cg.nextSnap == null)
            return;
        int localClientIndex = cg.nextSnap.ps.clientNum;
        var info = cg.clientinfo[localClientIndex];
        float passFade = LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        if (passFade == 0.0f || !info.infoValid || info.team == 9 || info.team == 0)
            return;
        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        bool clampIcons = Dvars.Dvar_GetBool(LuiDvar("compassClampIcons"u8));
        float soundPingFadeSeconds = CompassDvarFloat("compassSoundPingFadeTime"u8);
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        float elemR = F(element, HL.LUIElement.red), elemG = F(element, HL.LUIElement.green);
        float elemB = F(element, HL.LUIElement.blue), elemA = F(element, HL.LUIElement.alpha);
        if (elemA > passFade)
            elemA = passFade;
        bool colorblindIcons = CompassColorBlind(localClientNum, compassType, cg) &&
                               Dvars.Dvar_GetBool(LuiDvar("compassEnableColorBlindPlayerIcons"u8));
        bool spectating = compassType == COMPASS_TYPE_FULL && CompassSpectating(localClientNum);
        const float iconSize = 24.9375f;
        const float iconHalf = 12.46875f;
        Span<float> color = stackalloc float[4];

        for (int clientNum = 0; clientNum != 18; ++clientNum)
        {
            var entry = cg.compassActors[clientNum];
            if (entry.lastUpdate > cg.time)
            {
                entry.lastUpdate = 0;
                continue;
            }
            if (entry.lastUpdate == 0 || entry.lastUpdate < cg.time - 1500 ||
                (entry.flags & 8) != 0 || clientNum == localClientIndex || (entry.flags & 4) != 0)
                continue;

            bool clipped = LUIX_CompassPlayerWorldPos(cg, compassType, width, height, yaw,
                entry.lastPos[0], entry.lastPos[1], out float offsetX, out float offsetY);
            if (clipped && !clampIcons)
                continue;

            float left = centerX - iconHalf + offsetX;
            float top = centerY - iconHalf + offsetY;
            float rotation = LUIX_CompassItemRotation(cg, compassType, entry.lastYaw);

            int blinkIndex = 0;
            if (entry.beginRadarFadeTime > cg.time)
                blinkIndex = ((entry.beginRadarFadeTime - cg.time) % 500) >= 250 ? 1 : 0;

            color[0] = elemR; color[1] = elemG; color[2] = elemB; color[3] = elemA;
            if (colorblindIcons)
                CompassUnpackedRgb("cg_TeamColor_MyTeamAlt"u8, color);

            uint firingMaterial = 0;
            float firingAlpha = 0.0f;
            if (LUIX_CompassEntryFiring(localClientNum, compassType, cg, entry))
            {
                int firingStart = spectating ? entry.beginShoutCasterFadeTime : entry.beginFadeTime;
                firingAlpha = firingStart < cg.time
                    ? 1.0f - (float)(cg.time - firingStart) / (soundPingFadeSeconds * 1000.0f)
                    : 1.0f;
                firingMaterial = colorblindIcons
                    ? CompassMaterial("compassping_blankfiring_mp"u8)
                    : CompassMaterial("compassping_friendlyfiring_mp"u8);
            }

            uint yellingMaterial = 0;
            float yellingAlpha = 0.0f;
            if (entry.beginStaticImageFadeTime != 0 &&
                (float)cg.time <= (float)entry.beginStaticImageFadeTime + soundPingFadeSeconds * 1000.0f)
            {
                yellingAlpha = entry.beginStaticImageFadeTime < cg.time
                    ? 1.0f - (float)(cg.time - entry.beginStaticImageFadeTime) / (soundPingFadeSeconds * 1000.0f)
                    : 1.0f;
                yellingMaterial = CompassMaterial("compassping_friendlyyelling_mp"u8);
            }

            float baseAlpha = elemA > passFade ? passFade : elemA;
            if (firingAlpha > passFade) firingAlpha = passFade;
            if (yellingAlpha > passFade) yellingAlpha = passFade;

            float overlayR = color[0], overlayG = color[1], overlayB = color[2];
            float iconAlpha = 1.0f;
            if ((entry.flags & 1) != 0)
            {
                overlayR = elemR; overlayG = elemG; overlayB = elemB;
                blinkIndex = 2;
                iconAlpha = baseAlpha;
            }

            uint baseMaterial = colorblindIcons
                ? CompassMaterial("compassping_blank_mp"u8)
                : blinkIndex switch
                {
                    1 => CompassMaterial("objective_friendly_chat"u8),
                    2 => CompassMaterial("compass_waypoint_second_chance"u8),
                    _ => CompassMaterial("compassping_friendly_mp"u8),
                };

            if (blinkIndex == 1)
            {
                LUI_CustomDrawRect(element, root, left, top, left + iconSize, top + iconSize,
                    overlayR, overlayG, overlayB, iconAlpha * alpha, baseMaterial, L);
            }
            else if (blinkIndex == 2)
            {
                LUI_CustomDrawRectRotCentered(element, root, left, top, left + iconSize, top + iconSize,
                    overlayR, overlayG, overlayB, iconAlpha * alpha, baseMaterial,
                    cg.compassNorthYaw * BitConverter.Int32BitsToSingle(0x3c8efa35), L);
            }
            else
            {
                bool opaqueFiring = firingMaterial != 0 && firingAlpha == 1.0f;
                bool opaqueYelling = yellingMaterial != 0 && yellingAlpha == 1.0f;
                if (!opaqueFiring && !opaqueYelling)
                {
                    LUI_CustomDrawRectRotCentered(element, root, left, top, left + iconSize, top + iconSize,
                        color[0], color[1], color[2], baseAlpha * alpha, baseMaterial, rotation, L);
                }
                if (yellingMaterial != 0)
                {
                    LUI_CustomDrawRectRotCentered(element, root, left, top, left + iconSize, top + iconSize,
                        overlayR, overlayG, overlayB, yellingAlpha * alpha, yellingMaterial, rotation, L);
                }
                if (firingMaterial != 0)
                {
                    LUI_CustomDrawRectRotCentered(element, root, left, top, left + iconSize, top + iconSize,
                        overlayR, overlayG, overlayB, firingAlpha * alpha, firingMaterial, rotation, L);
                }
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087bce0: LUIElement_Compass_Enemies: walks all 18 entries; handles constant radar (visibility bit 1),
    // perk 58, GPS jammer (perk 27), sound/radar/satellite/static fades, ping sound, and directional/firing layers.
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_Enemies(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x0087bcff);
        int localClientIndex = CompassNextSnap(cg, 0x0087bcff).ps.clientNum;
        var localInfo = cg.clientinfo[localClientIndex];
        float passFade = LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        if (passFade == 0.0f || !localInfo.infoValid || localInfo.team == 9)
            return;

        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        const float iconSize = 24.9375f;
        const float iconHalf = 12.46875f;
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        bool radarVisible = CompassVisibilityBit(localClientNum, 1);
        bool shoutcasterSpectating = compassType == COMPASS_TYPE_FULL && CompassSpectating(localClientNum);
        bool clampIcons = Dvars.Dvar_GetBool(LuiDvar("compassClampIcons"u8));
        float soundFadeMsec = CompassDvarFloat("compassSoundPingFadeTime"u8) * 1000.0f;
        float radarFadeMsec = CompassDvarFloat("compassRadarPingFadeTime"u8) * 1000.0f;
        float satelliteFadeMsec = CompassDvarFloat("compassSatellitePingFadeTime"u8) * 1000.0f;
        float staticFadeMsec = CompassDvarFloat("compassSatelliteStaticImageFadeTime"u8) * 1000.0f;
        float elemR = F(element, HL.LUIElement.red), elemG = F(element, HL.LUIElement.green);
        float elemB = F(element, HL.LUIElement.blue);
        bool colorblindIcons = CompassColorBlind(localClientNum, compassType, cg) &&
                               Dvars.Dvar_GetBool(LuiDvar("compassEnableColorBlindPlayerIcons"u8));
        Span<float> color = stackalloc float[4];

        for (int clientNum = 0; clientNum != 18; ++clientNum)
        {
            var entry = cg.compassActors[clientNum];
            if ((entry.flags & 8) == 0 || clientNum == localClientIndex)
                continue;
            var enemyInfo = cg.clientinfo[clientNum];
            if (!enemyInfo.infoValid)
                continue;

            int soundStartTime = shoutcasterSpectating ? entry.beginShoutCasterFadeTime : entry.beginFadeTime;
            bool perk58 = CG_ClientHasPerk(localClientNum, cg, clientNum, 58);
            if (radarVisible || perk58 || shoutcasterSpectating)
            {
                if (entry.lastUpdate > cg.time)
                    entry.lastUpdate = 0;
                if (entry.lastUpdate < cg.time - 1500)
                    continue;
            }

            bool soundActive = soundStartTime != 0 && (float)soundStartTime + soundFadeMsec > (float)cg.time;
            bool radarActive = entry.beginRadarFadeTime != 0 && (float)entry.beginRadarFadeTime + radarFadeMsec > (float)cg.time;
            if (radarVisible || perk58)
            {
                if (radarVisible && (entry.perks[0] & (1u << 27)) != 0 && (entry.flags & 2) != 0 && soundActive)
                    continue;
                entry.beginRadarFadeTime = cg.time;
                entry.lastEnemyPos[0] = entry.lastPos[0];
                entry.lastEnemyPos[1] = entry.lastPos[1];
                radarActive = true;
            }

            bool satelliteActive = shoutcasterSpectating ||
                (entry.beginSatelliteFadeTime != 0 && (float)entry.beginSatelliteFadeTime + satelliteFadeMsec > (float)cg.time);
            bool staticActive = entry.beginStaticImageFadeTime != 0 &&
                (float)entry.beginStaticImageFadeTime + staticFadeMsec > (float)cg.time;
            if (!soundActive && !radarActive && !satelliteActive && !staticActive)
                continue;

            float[] mainPos = radarVisible || perk58 || shoutcasterSpectating ? entry.lastPos : entry.lastEnemyPos;
            bool mainClipped = LUIX_CompassPlayerWorldPos(cg, compassType, width, height, yaw,
                mainPos[0], mainPos[1], out float offsetX, out float offsetY);
            if (mainClipped && !clampIcons)
                continue;

            if (!mainClipped && !radarVisible && !shoutcasterSpectating &&
                (cg.time <= entry.beginRadarFadeTime || cg.time <= entry.beginSatelliteFadeTime))
            {
                // lui_element_compass_items.cpp 1537-1542: the volume falls off with the icon's distance from the
                // compass centre over the corner distance.
                float distance = MathF.Sqrt(offsetX * offsetX + offsetY * offsetY);
                float cornerDistance = MathF.Sqrt((width * 0.5f) * (width * 0.5f) + (height * 0.5f) * (height * 0.5f));
                LuiCod.LuiCod.CG_CompassRadarPingSound(localClientNum, cg, 1.0f - distance / cornerDistance);
            }

            float left = centerX - iconHalf + offsetX;
            float top = centerY - iconHalf + offsetY;

            float radarAlpha = 0.0f;
            if (entry.beginRadarFadeTime >= cg.time || radarVisible || perk58)
                radarAlpha = 1.0f;
            else if (entry.beginRadarFadeTime != 0)
                radarAlpha = 1.0f - (float)(cg.time - entry.beginRadarFadeTime) / radarFadeMsec;
            if (shoutcasterSpectating)
                radarAlpha = 0.0f;

            float satelliteAlpha = 0.0f;
            if (entry.beginSatelliteFadeTime >= cg.time)
                satelliteAlpha = 1.0f;
            else if (entry.beginSatelliteFadeTime != 0)
                satelliteAlpha = 1.0f - (float)(cg.time - entry.beginSatelliteFadeTime) / satelliteFadeMsec;
            if (shoutcasterSpectating)
                satelliteAlpha = 1.0f;

            float staticAlpha = 0.0f;
            if (entry.beginStaticImageFadeTime >= cg.time)
                staticAlpha = 1.0f;
            else if (entry.beginStaticImageFadeTime != 0)
                staticAlpha = 1.0f - (float)(cg.time - entry.beginStaticImageFadeTime) / staticFadeMsec;

            float soundAlpha = 0.0f;
            if (soundStartTime >= cg.time)
                soundAlpha = 1.0f;
            else if (soundStartTime != 0)
                soundAlpha = 1.0f - (float)(cg.time - soundStartTime) / soundFadeMsec;

            bool onFoot = enemyInfo.attachedVehEntNum == 0x3ff;
            bool centDrawFlag = (cg.clientEntities[clientNum].nextStateLerpEFlags2 & 0x10000000u) != 0;
            entry.currentFadeTimeAmount = 0.0f;

            if (radarAlpha > 0.0f)
            {
                entry.currentFadeTimeAmount = radarAlpha;
                if (onFoot || centDrawFlag)
                {
                    LUI_CustomDrawRect(element, root, left, top, left + iconSize, top + iconSize,
                        elemR, elemG, elemB, radarAlpha * passFade * alpha, CompassMaterial("compassping_enemy"u8), L);
                }
            }

            if (satelliteAlpha > 0.0f)
            {
                entry.currentFadeTimeAmount += satelliteAlpha;
                if (onFoot || centDrawFlag)
                {
                    color[0] = elemR; color[1] = elemG; color[2] = elemB;
                    uint mat = CompassMaterial("compassping_enemydirectional"u8);
                    if (colorblindIcons)
                    {
                        mat = CompassMaterial("compassping_blank_mp"u8);
                        CompassUnpackedRgb("cg_TeamColor_EnemyTeamAlt"u8, color);
                    }
                    LUI_CustomDrawRectRotCentered(element, root, left, top, left + iconSize, top + iconSize,
                        color[0], color[1], color[2], satelliteAlpha * passFade * alpha, mat,
                        LUIX_CompassItemRotation(cg, compassType, entry.lastYaw), L);
                }
            }

            if (soundAlpha > 0.0f)
            {
                entry.currentFadeTimeAmount += soundAlpha;
                if (onFoot)
                {
                    LUI_CustomDrawRect(element, root, left, top, left + iconSize, top + iconSize,
                        elemR, elemG, elemB, soundAlpha * passFade * alpha, CompassMaterial("compassping_enemyfiring"u8), L);
                }
            }

            if (!mainClipped && staticFadeMsec > 0.0f && staticAlpha > 0.0f && onFoot)
            {
                LUIX_CompassPlayerWorldPos(cg, compassType, width, height, yaw,
                    entry.satelliteEnemyPos[0], entry.satelliteEnemyPos[1], out float staticX, out float staticY);
                float staticLeft = centerX - iconHalf + staticX;
                float staticTop = centerY - iconHalf + staticY;
                LUI_CustomDrawRect(element, root, staticLeft, staticTop, staticLeft + iconSize, staticTop + iconSize,
                    elemR, elemG, elemB, staticAlpha * alpha, CompassMaterial("compassping_enemysatellite"u8), L);
            }
        }
    }

    // t6mp 0087cab0: LUIElement_Compass_FakeFire: the fades and a valid, non-spectator local clientinfo; the 18 x 2
    // fake-fire pings: a zero beginFadeTime is skipped (zeroed pings).
    static void LUIElement_Compass_FakeFire(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x0087cab4);
        var info = cg.clientinfo[CompassNextSnap(cg, 0x0087cab4).ps.clientNum];
        float passFade = LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        if (passFade == 0.0f || !info.infoValid || info.team == 9)
            return;
        cg.Read("s_compassFakeFire", "the compass fake-fire pass (0087cab0)");
    }

    // t6mp 0087cf20: LUIElement_Compass_Helicopters: the fades; the 8 tracked helicopters (ET_HELICOPTER 12).
    static void LUIElement_Compass_Helicopters(int localClientNum, int compassType, uint element, uint root, float alpha,
                                               uint L)
    {
        var cg = CompassCg(0x0087cf25);
        _ = CompassNextSnap(cg, 0x0087cf25);
        if (LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg) == 0.0f)
            return;
        LUIX_CompassTrackedEntities(cg, 8, 12, "the compass helicopters pass (0087cf20)", 0x0087cf20);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087d520: LUIElement_Compass_Vehicles: nothing without nextSnap; the fades; the 16 tracked vehicles: an
    // entity that is neither ET_VEHICLE (14) nor ET_VEHICLE_CORPSE (13) and lacks the +0x378 0x400000 state flag is
    // skipped (the zeroed entries name entity 0: type not modelled, its flags the model's client entity 0).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_Vehicles(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x0087d527);
        if (cg.nextSnap == null)
            return;
        if (LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg) == 0.0f)
            return;
        for (int i = 0; i != 16; ++i)
        {
            int eType = CompassTrackedEntityType(cg, "the compass vehicles pass (0087d520)");
            uint stateFlags = cg.clientEntities[0].flags378;
            if (eType != 14 && eType != 13 && (stateFlags & 0x400000u) == 0)
                continue;
            throw new HksTrapException(0x0087d520, "the compass vehicle icon draw is not transcribed");
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00878b60: LUI_WorldPosToCompass (the player pass's use): partial map: the world position against the view
    // origin (cg +0x4d8c4) at height / compassMaxRange, turned by the yaw vector; full map: against the map's upper
    // left / north / world size. The result is clipped radially to the compass rectangle; returns whether it was.
    // ---------------------------------------------------------------------------------------------------------
    internal static bool LUIX_CompassPlayerWorldPos(LuiCodCgame cg, int compassType, float width, float height, Vector2 yaw,
                                           float worldX, float worldY, out float outX, out float outY)
    {
        float x, y;
        if (compassType == COMPASS_TYPE_PARTIAL)
        {
            float scale = height / CompassDvarFloat("compassMaxRange"u8);
            float dx = (worldX - cg.refdefVieworg[0]) * scale;
            float dy = (worldY - cg.refdefVieworg[1]) * scale;
            x = yaw.Y * dx - yaw.X * dy;
            y = -yaw.Y * dy - yaw.X * dx;
        }
        else
        {
            cg.Read("cg.compassMap", "LUI_WorldPosToCompass (00878b60)");
            float dx = worldX - cg.compassMapUpperLeft[0];
            float dy = worldY - cg.compassMapUpperLeft[1];
            x = ((cg.compassNorth[1] * dx - cg.compassNorth[0] * dy) / cg.compassMapWorldSize[0] - 0.5f) * width;
            y = ((-cg.compassNorth[1] * dy - cg.compassNorth[0] * dx) / cg.compassMapWorldSize[1] - 0.5f) * height;
        }
        outX = x;
        outY = y;
        bool clipped = false;
        float halfWidth = width * 0.5f;
        if (x > halfWidth)
        {
            float factor = halfWidth / x;
            outX = x * factor;
            outY = y * factor;
            clipped = true;
        }
        else if (x < -halfWidth)
        {
            float factor = -(halfWidth / x);
            outX = x * factor;
            outY = y * factor;
            clipped = true;
        }
        float clippedY = outY;
        float halfHeight = height * 0.5f;
        if (clippedY > halfHeight)
        {
            float factor = halfHeight / clippedY;
            outX *= factor;
            outY *= factor;
            clipped = true;
        }
        else if (clippedY < -halfHeight)
        {
            float factor = -(halfHeight / clippedY);
            outX *= factor;
            outY *= factor;
            clipped = true;
        }
        return clipped;
    }

    // t6mp 0057af10 (as 0087e27a calls it): YawVectors (004f4cf0) of cg->refdefViewAngles[YAW] (+0x648f4): angle = yaw *
    // (float)(pi / 180) (00c2a258, mulss); x87 fsincos of that float, each stored as a float: forward = (cos, sin).
    static Vector2 LUIX_CompassPlayerYawVector(LuiCodCgame cg)
    {
        cg.Read("cg.refdefViewAngles", "the compass player pass (0057af10)");
        float angle = cg.refdefViewAngles[1] * BitConverter.Int32BitsToSingle(0x3c8efa35);
        return new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087e090: LUIElement_Compass_Player: the icon cg_hudMapPlayerWidth / Height * 1.33 (00bd7540); the
    // predicted client (cg +0x48248) and its clientinfo; a spectating full map of a TEAM_SPECTATOR client, or a
    // vehicle occupant (eFlags +0x481a4 & 0x4000) that is not a turret user (eFlags2 +0x481a8 & 0x10000000): nothing.
    // passFade = CG_FadeCompass * the icon fade; 0: nothing. The position: the full map uses the view origin (or the
    // player origin +0x480d0 in third person / a free demo camera / linked), the partial map the player origin (after
    // a CG_FadeCompass-only pass fade). The rotation: linked (+0x4852c & 4) / turret: relative yaws, clipped icons
    // hidden unless compassClampIcons; the partial map 0; the full map AngleNormalize360(northYaw - viewYaw). The
    // material: compassping_player (cgMedia 01140680, registered at 007a9c87) unless shoutcaster colours or colour-blind
    // assist (00878fc0: cg +0x686d4, not for a spectating full map): compassping_blank_mp (cgMedia 011406c0, registered
    // at 007a9df8; the reference names the slot compassping_generic_player_shoutcast) in (1, 1, 0). The GPS-jammer fade (perk 27 of the client, CG_ClientHasPerk
    // 0042bd20); the rotated icon about its centre (005ace00). A spectator's highlight / name / firing overlay follow.
    // ---------------------------------------------------------------------------------------------------------
    // Source camera predicates 004b0610 / 006e2cc0 admit only demo playback
    // with an initialized camera owner and camera mode 1 / 2 respectively.
    internal static Vector2 LUIX_CompassFullPlayerOrigin(LuiCodCgame cg, LuiCodEngine engine)
    {
        bool demoCamera = engine.demoPlaying && engine.demoCameraInitialized != 0 &&
            (engine.demoCameraMode == 1 || engine.demoCameraMode == 2);
        float[] origin = (cg.predictedPlayerState.otherFlags & 2) != 0 || demoCamera ||
            (cg.predictedPlayerState.linkFlags & 4) != 0
            ? cg.predictedPlayerState.origin : cg.refdefVieworg;
        return new Vector2(origin[0], origin[1]);
    }

    static void LUIElement_Compass_Player(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        var cg = CompassCg(0x0087e0b0);
        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float iconWidth = CompassDvarFloat("cg_hudMapPlayerWidth"u8) * BitConverter.Int32BitsToSingle(0x3faa3d71);
        float iconHeight = CompassDvarFloat("cg_hudMapPlayerHeight"u8) * BitConverter.Int32BitsToSingle(0x3faa3d71);
        var ps = cg.predictedPlayerState;
        cg.Read("predictedPlayerState.clientNum", "the compass player pass (0087e090)");
        int clientNum = ps.clientNum;
        var info = cg.clientinfo[clientNum];
        bool spectating = compassType == 1 && CompassSpectating(localClientNum);
        bool shoutcasterColors = false;
        if (spectating && info.team != 0)
            throw new HksTrapException(0x0087e16d, "the compass player pass: the shoutcaster map-icon colours (GamerProfile bits 0x61) are not transcribed");
        if (spectating && info.team == 9)
            return;
        if ((ps.eFlags & 0x4000) != 0 && (ps.eFlags2 & 0x10000000) == 0)
            return;
        float passFade = LUIX_CompassFade(localClientNum, compassType, cg) * LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        if (passFade == 0.0f)
            return;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        cg.Read("predictedPlayerState.origin", "the compass player pass (0087e090)");
        cg.Read("cg.refdef.vieworg", "the compass player pass (0087e090)");
        float offsetX, offsetY;
        if (compassType == COMPASS_TYPE_FULL)
        {
            // 0087e28b..0087e31f: full map preserves icon fade and projects
            // the actual view origin, unless third-person / demo camera / linked.
            Vector2 origin = LUIX_CompassFullPlayerOrigin(cg, LuiCodEngine.Current);
            LUIX_CompassPlayerWorldPos(cg, compassType, width, height, yaw,
                origin.X, origin.Y, out offsetX, out offsetY);
        }
        else
        {
            passFade = LUIX_CompassFade(localClientNum, compassType, cg);
            if (passFade == 0.0f)
                return;
            LUIX_CompassPlayerWorldPos(cg, compassType, width, height, yaw,
                ps.origin[0], ps.origin[1], out offsetX, out offsetY);
        }
        float rotationDegrees;
        if ((ps.linkFlags & 4) != 0)
            throw new HksTrapException(0x0087e3a1, "the compass player pass of a linked player (the linked entity's yaw) is not transcribed");
        if ((ps.eFlags2 & 0x10000000) != 0)
        {
            bool clipped = LUIX_CompassPlayerWorldPos(cg, compassType, width, height, yaw, ps.origin[0], ps.origin[1],
                                                      out offsetX, out offsetY);
            if (clipped && !Dvars.Dvar_GetBool(LuiDvar("compassClampIcons"u8)))
                return;
            rotationDegrees = AngleNormalize360((compassType == COMPASS_TYPE_PARTIAL
                ? cg.refdefViewAngles[1] : cg.compassNorthYaw) - cg.playerYaw);
        }
        else
        {
            rotationDegrees = compassType == COMPASS_TYPE_PARTIAL ? 0.0f
                : AngleNormalize360(cg.compassNorthYaw - cg.refdefViewAngles[1]);
        }
        float left = centerX - iconWidth * 0.5f + offsetX;
        float top = centerY - iconHeight * 0.5f + offsetY;
        float right = left + iconWidth;
        float bottom = top + iconHeight;
        float rotation = rotationDegrees * BitConverter.Int32BitsToSingle(0x3c8efa35);
        float r = F(element, HL.LUIElement.red), g = F(element, HL.LUIElement.green);
        float b = F(element, HL.LUIElement.blue), a = F(element, HL.LUIElement.alpha);
        uint material;
        cg.Read("cg.colorBlindAssist", "the compass player pass (00878fc0)");
        if (shoutcasterColors)
        {
            throw new HksTrapException(0x0087e5e1, "unreachable");
        }
        else if (!spectating && cg.colorBlindAssist != 0)
        {
            r = 1.0f;
            g = 1.0f;
            b = 0.0f;
            material = CompassMaterial("compassping_blank_mp"u8);   // cgMedia 011406c0 (registered at 007a9df8)
        }
        else
        {
            material = CompassMaterial("compassping_player"u8);
        }
        float playerAlpha = alpha;
        if (CG_ClientHasPerk(localClientNum, cg, clientNum, 0x1b))
        {
            // 0087e688..0087e711: the GPS jammer perk (27) fades the player's own arrow to perk_gpsjammer_alpha over
            // perk_gpsjammer_fade_time while the jammer is active (predictedPlayerState.eFlags2 & 0x1000); while it is not,
            // the fade start (cg +0x695e8) follows cg.time and the arrow keeps its alpha.
            float jammerAlpha = Dvars.Dvar_GetFloat(LuiDvar("perk_gpsjammer_alpha"u8));
            cg.Read("predictedPlayerState.eFlags2", "the compass player pass (0087e69a)");
            if ((cg.predictedPlayerState.eFlags2 & 0x1000) != 0)
            {
                int fadeTime = Dvars.Dvar_GetInt(LuiDvar("perk_gpsjammer_fade_time"u8));
                int elapsed = unchecked(cg.time - cg.gpsJammerFadeStartTime);
                playerAlpha = elapsed < fadeTime ? playerAlpha - (float)elapsed / (float)fadeTime * jammerAlpha : jammerAlpha;
            }
            else
                cg.gpsJammerFadeStartTime = cg.time;
        }
        LUI_CustomDrawRectRotCentered(element, root, left, top, right, bottom, r, g, b, a * playerAlpha * passFade,
                                      material, rotation, L);
        if (!spectating)
            return;
        throw new HksTrapException(0x0087e7e4, "the compass player pass: the shoutcaster highlight / name / firing overlay is not transcribed");
    }

    // t6mp 0042bd20: received valid clientinfo perks first, then the valid
    // client's received centity weapon through BG_WeaponHasPerk (00449d90).
    static bool CG_ClientHasPerk(int localClientNum, LuiCodCgame cg, int clientNum, int perk)
        => cg.ClientHasPerk(clientNum, perk, BG_WeaponHasPerk);

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087ec60: LUIElement_Compass_Artillery: the six timed pings only when the predicted compass info (cg
    // +0x48680) has 0x30000; then nothing without perk 51 or 0x70000 in that info. Both are unset in the port's model.
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_Compass_Artillery(int localClientNum, int compassType, uint element, uint root, float alpha,
                                             uint L)
    {
        var cg = CompassCg(0x0087ec60);
        cg.Read("predictedPlayerState.compassPlayerInfo", "the compass artillery pass (0087ec60)");
        int info = cg.predictedPlayerState.compassPlayerInfo;
        if ((info & 0x30000) != 0)
            throw new HksTrapException(0x0087ec60, "the compass artillery / mortar pings are not transcribed");
        if (!BG_HasPerk(cg, cg.predictedPlayerState, 51) || (info & 0x70000) == 0)
            return;
        throw new HksTrapException(0x0087efaa, "the compass incoming-artillery marker is not transcribed");
    }

    // t6mp 0087ea60: LUIElement_Compass_Obituary: full map of a spectator draws 20x20 headicon_dead markers for 3000ms.
    static void LUIElement_Compass_Obituary(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        if (compassType != 1 || !CompassSpectating(localClientNum))
            return;
        var cg = CompassCg(0x0087ea8c);
        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        uint mat = CompassMaterial("headicon_dead"u8);
        float r = F(element, HL.LUIElement.red), g = F(element, HL.LUIElement.green);
        float b = F(element, HL.LUIElement.blue), a = F(element, HL.LUIElement.alpha);
        Span<float> worldPos = stackalloc float[2];
        Span<float> unclipped = stackalloc float[2];
        for (int i = 0; i != 18; ++i)
        {
            int updateTime = cg.compassObituaryTimes[i];
            if (updateTime == 0 || cg.time - updateTime > 3000)
                continue;
            worldPos[0] = cg.compassObituaryPositions[i].X;
            worldPos[1] = cg.compassObituaryPositions[i].Y;
            LUI_WorldPosToCompass(cg, 1, width, height, yaw, cg.refdefVieworg, worldPos, Span<float>.Empty, unclipped);
            float left = centerX - 10.0f + unclipped[0];
            float top = centerY - 10.0f + unclipped[1];
            LUI_CustomDrawRect(element, root, left, top, left + 20.0f, top + 20.0f, r, g, b, a, mat, L);
        }
    }

    // t6mp 0087f140: LUIElement_Compass_Flicker: radar-jam flicker overlay (0xa9 = (amount, 0, 0, 0), compass_map_flicker).
    static void LUIElement_Compass_Flicker(int localClientNum, int compassType, uint element, uint root, float alpha, uint L)
    {
        if (compassType == 1 && CompassSpectating(localClientNum))
            return;
        var cg = CompassCg(0x0087f15f);
        float amount = CG_GetScramblerEnemyAlpha(cg);
        uint mat = CompassMaterial("compass_map_flicker"u8);
        if (amount <= 0.0f)
            return;
        R_AddCmdSetCustomConstant(0xa9, new Vector4(amount, 0.0f, 0.0f, 0.0f));
        LUI_CustomDrawRect(element, root, F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                           F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom),
                           F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                           F(element, HL.LUIElement.blue), F(element, HL.LUIElement.alpha) * alpha, mat, L);
    }

    // t6mp 0087f240: partial map's EMP overlay: gated by visibility bit 55, drawn at quarter alpha with compass_emp.
    static void LUIElement_Compass_EMPOverlay(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        if (!CompassVisibilityBit(localClientNum, 55))
            return;
        LUI_CustomDrawRect(element, root, F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                           F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom),
                           F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                           F(element, HL.LUIElement.blue), F(element, HL.LUIElement.alpha) * alpha * 0.25f,
                           CompassMaterial("compass_emp"u8), L);
    }

    // t6mp 0087f2f0: LUIElement_Compass_LocationSelector: gated on locationSelectionInfo != 0 and visibility bit 0
    // (and not spectating/demo free cam on the full map). Draws confirmed mortar markers (type 3), localized prompt
    // text (mortar / comlink), and the live rotated cursor at cg.selectedLocation.
    static void LUIElement_Compass_LocationSelector(int localClientNum, int compassType, uint element, uint root,
                                                    float alpha, uint L)
    {
        var cg = CompassCg(0x0087f307);
        cg.Read("predictedPlayerState.locationSelectionInfo", "the compass location selector (0087f2f0)");
        int selectionInfo = cg.predictedPlayerState.locationSelectionInfo;
        if (selectionInfo == 0 || !CompassVisibilityBit(localClientNum, 0))
            return;
        if (compassType == COMPASS_TYPE_FULL && CompassSpectating(localClientNum))
            return;

        ReadOnlySpan<byte> matName = LuiCodEngine.Current.gameState.Get((selectionInfo & 0xf) + 0x426);
        int matLen = matName.IndexOf((byte)0);
        if (matLen < 0)
            matLen = matName.Length;
        uint material = matLen > 0 ? CompassMaterial(matName[..matLen]) : RequireAssets().DefaultMaterial;

        float left0 = F(element, HL.LUIElement.globalLeft), top0 = F(element, HL.LUIElement.globalTop);
        float width = F(element, HL.LUIElement.globalRight) - left0;
        float height = F(element, HL.LUIElement.globalBottom) - top0;
        float r = F(element, HL.LUIElement.red), g = F(element, HL.LUIElement.green);
        float b = F(element, HL.LUIElement.blue), a = F(element, HL.LUIElement.alpha) * alpha;

        float radiusFrac = (selectionInfo >> 4) * (1.0f / 15.0f) * 1.33f;
        float mapSizeY = cg.compassMapWorldSize[1];
        float worldFallback = mapSizeY > 0.0f ? mapSizeY * 0.04f : 250.0f;
        float defaultFrac = mapSizeY > 0.0f ? worldFallback / mapSizeY : worldFallback / 2500.0f;
        float frac = radiusFrac > 0.0f ? radiusFrac : defaultFrac;
        float iconW = MathF.Max(frac * width, 16.0f);
        float iconH = MathF.Max(frac * height, 16.0f);

        int selType = cg.predictedPlayerState.locationSelectionType;
        if (selType == 3)
        {
            int remaining = 0;
            for (int i = 2; i >= 0; --i)
            {
                Vector2 loc = cg.selectedLocations[i];
                if (loc.X == -1.0f && loc.Y == -1.0f)
                {
                    ++remaining;
                    continue;
                }
                float mx = left0 + loc.X * width;
                float my = top0 + loc.Y * height;
                LUI_CustomDrawRect(element, root, mx - iconW * 0.5f, my - iconH * 0.5f,
                                   mx + iconW * 0.5f, my + iconH * 0.5f, r, g, b, a, material, L);
            }
            var convArgs = new LUI_CoD_ConversionArguments { argCount = 1 };
            convArgs.args[0] = LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(
                remaining.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            byte[] textBuf = new byte[0x400];
            LuiCodSeam.LUI_CoD_T0Seam_UI_ReplaceConversions(
                LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("PLATFORM_PRESS_TO_SET_MORTAR"u8)),
                convArgs, textBuf, textBuf.Length);
            DrawLocationSelectorPrompt(localClientNum, element, root, left0, top0 + height + 4.0f, width, 24.0f,
                                       r, g, b, a, textBuf, L);
        }
        else if (selType == 5)
        {
            LuiCStr prompt = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("PLATFORM_PRESS_TO_SET_COMLINK"u8));
            DrawLocationSelectorPrompt(localClientNum, element, root, left0, top0 + height + 4.0f, width, 24.0f,
                                       r, g, b, a, prompt.Bytes, L);
        }

        float cx = left0 + cg.selectedLocation[0] * width;
        float cy = top0 + cg.selectedLocation[1] * height;
        float angle = MathF.Atan2(cg.selectedYaw.Y, cg.selectedYaw.X);
        LUI_CustomDrawRectRotCentered(element, root, cx - iconW * 0.5f, cy - iconH * 0.5f,
                                      cx + iconW * 0.5f, cy + iconH * 0.5f, r, g, b, a, material, angle, L);
    }

    static void DrawLocationSelectorPrompt(int localClientNum, uint element, uint root, float x, float y, float w,
                                           float h, float r, float g, float b, float a, ReadOnlySpan<byte> text,
                                           uint L)
    {
        uint font = U(element, HL.LUIElement.font);
        if (font == 0)
            font = LUI_CoD_defaultFont_desc;
        if (font == 0 || text.IsEmpty || text[0] == 0)
            return;
        LUI_UnitsToProjectedUnits(x, y, x + w, y + h, root, out float px0, out float py0, out float px1, out float py1);
        LUI_SetRenderImmediately(true);
        LUI_DrawText_desc(localClientNum, element, px0, py0, r, g, b, a, text, font, py1 - py0, px1 - px0, 2, L);
        LUI_SetRenderImmediately(false);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0087ff80: LUIElement_CompassRenderItems: the compass type (+0xb8); the createfx test; dogs, turrets, guided
    // missiles, objectives, friendlies, enemies, fake fire, helicopters, vehicles, the player, artillery, obituary,
    // flicker; then the EMP overlay (type 0) or the location selector (type 1).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_CompassRenderItems_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        int compassType = I16(element, 0xb8);
        if (BgParse.I_stricmp(Dvars.Dvar_GetString(LuiDvar("createfx"u8)), ""u8) != 0)
            return;
        LUIElement_Compass_Dogs(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Turrets(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_GuidedMissiles(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Objectives(localClientNum, compassType, element, root, alpha, L, false);
        LUIElement_Compass_Friendlies(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Enemies(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_FakeFire(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Helicopters(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Vehicles(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Player(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Artillery(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Obituary(localClientNum, compassType, element, root, alpha, L);
        LUIElement_Compass_Flicker(localClientNum, compassType, element, root, alpha, L);
        if (compassType == 0)
            LUIElement_Compass_EMPOverlay(localClientNum, element, root, alpha, L);
        else if (compassType == 1)
            LUIElement_Compass_LocationSelector(localClientNum, 1, element, root, alpha, L);
    }

    // t6mp 004c5ae0: setupCompassItems (the render 0087ff80). Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupCompassItems_desc(uint L) =>
        LUIX_SetupCompass(L, T6_LUIElement_CompassRenderItems_desc);
}
