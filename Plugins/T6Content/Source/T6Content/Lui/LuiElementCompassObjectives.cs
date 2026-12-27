using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The compass objective icon: t6mp 004b4690 (the worker LUIElement_Compass_Objectives 0087adf0 calls for each objective
// in state 1, at 0087af40 for the snapshot's 32 and at 0087af92 for the cgame's 32 client script objectives) and the
// helpers it reaches: the objectiveMapInfo accessors (006e8860 icon, 004dc4a0 / 006fdc30 / 006100b0 / 00587e00 /
// 0043d4f0 / 0057a7a0 flag bits 5 / 0 / 1 / 2 / 3 / 4, 00579310 / 004228a0 icon size), LUI_WorldPosToCompass 00878b60,
// the objective size 00878d50, the shoutcaster test 00878b20, the colour-blind test 00878fc0.
//
// Transcribed from the t6mp disassembly (capstone), not from the BlackOps2 reconstruction's LUIX_DrawObjective_desc,
// which differs from t6mp in five places, all taken from t6mp here:
//   - the objectiveMapInfo slot is the shoutcaster flag (argument 2: 00878b20's result, or 1 after the spectator
//     fallback), not the compass type;
//   - the colour's alpha is replaced by a distance fade (004b4990..004b4a17) that always evaluates to 1.0 (its weight is
//     the constant 0), NaN only for a NaN distance or range;
//   - a stencilled objective leaves the clipped position at (0, 0) (the stencilled draw uses the projected one);
//   - the rotation of a rotateWithEntity objective on the partial map, or of a custom-sized one, is the view yaw
//     (cg +0x648f4), and the entity's yaw is subtracted for every rotateWithEntity objective whose centity is valid;
//   - the colour-blind supply-drop swap tests the slot (edi), not the compass type.
// ============================================================================
internal static partial class Lui
{
    // cgMedia.objectiveMaterials[0] (cgMedia_t +0x478, t6mp 0113f610): no registration writes it (CG_RegisterGraphics
    // 007a9c70.. stores compassping_friendly_mp in the next slot, 0113f614), so the .bss zero, NULL, is the default icon.
    const uint CgMediaObjectiveMaterial0 = 0;

    // The objective's bank index (006e8860 and the accessors: (objective - bank) / 0x30, the client bank + 32) and
    // objectiveMapInfo[index][slot] (cg +0x68960 + (index * 2 + slot) * 12; not range-checked in retail).
    static LuiCodObjectiveMapInfo CompassObjectiveMapInfo(LuiCodCgame cg, int index, int slot, uint address)
    {
        int i = index * 2 + slot;
        if ((uint)i >= (uint)cg.objectiveMapInfo.Length)
            throw new HksTrapException(address, $"objectiveMapInfo[{index}][{slot}] is past cg->objectiveMapInfo[64][2]");
        return cg.objectiveMapInfo[i];
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006e8860(lcn, objective, defaultIcon, slot, clientObjective): the map info's icon when set; else the material
    // of the objective's icon configstring (00424610: icon 1..255 -> CS 0x82a + icon, non-empty and under 64 characters;
    // Material_RegisterHandle(name, 7, 1, -1) 00734000); else cgMedia.objectiveMaterials[defaultIcon] (0113f610).
    // ---------------------------------------------------------------------------------------------------------
    static uint CompassObjectiveIcon(LuiCodCgame cg, LuiCodObjective objective, int index, int slot)
    {
        var info = CompassObjectiveMapInfo(cg, index, slot, 0x006e88b4);
        if (info.icon != 0)
            return info.icon;
        int icon = objective.icon;
        if ((uint)(icon - 1) <= 0xfe)
        {
            ReadOnlySpan<byte> name = LuiCodEngine.Current.gameState.Get(0x82a + icon);
            int length = name.IndexOf((byte)0);
            if (length < 0)
                length = name.Length;
            if (length != 0 && (uint)length < 0x40)
                return CompassMaterial(name[..length]);
        }
        return CgMediaObjectiveMaterial0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00878b20 (esi = lcn): the shoutcaster map-icon colours: the full map (type 1) of a spectator (0065cd80) whose
    // clientinfo team (+0x2c) is set and whose profile has PROFILE_SHOUTCASTER_MAP_ICON_COLORS (GamerProfile setting
    // 0x61 of Com_LocalClient_GetControllerIndex(lcn): 00535ca0 -> 00521080, != 0).
    // ---------------------------------------------------------------------------------------------------------
    static bool CompassShoutcasterColors(int localClientNum, int compassType, LuiCodClientInfo clientInfo)
    {
        if (compassType != 1 || !CompassSpectating(localClientNum))
            return false;
        if (clientInfo.team == 0)
            return false;
        return CompassProfileShoutcasterColors(localClientNum);
    }

    static bool CompassProfileShoutcasterColors(int localClientNum) =>
        LuiCodEngine.Current.GamerProfile.GamerProfile_GetInt(0x61, LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum)) != 0;

    // t6mp 0040aa70(team, color): s_factionData's colour of the team (01068380 + team * 12; alpha 1.0). The table is
    // filled at run time (006d3d00 clears it, the faction table load fills it) and is not modelled.
    static void CompassFactionColor(int team, Span<float> color, uint address) =>
        throw new HksTrapException(address, $"the faction colour of team {team} (s_factionData 01068380, 0040aa70) is not modelled");

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00878b60 (eax = cg, edi = world, esi = clipped or NULL; compassType, width, height, yaw, origin, unclipped or
    // NULL): partial map: ((world - origin) * (height / compassMaxRange)) turned by the yaw vector; full map: against
    // the map's upper left / north / world size, less 0.5, times width / height. With a clipped output and width >= 0
    // and height >= 0 (comiss), the point is scaled back onto the rectangle edge, x first then y; returns whether it was.
    // ---------------------------------------------------------------------------------------------------------
    static bool LUI_WorldPosToCompass(LuiCodCgame cg, int compassType, float width, float height, Vector2 yaw,
                                      ReadOnlySpan<float> origin, ReadOnlySpan<float> world, Span<float> clipped,
                                      Span<float> unclipped)
    {
        float x, y;
        if (compassType == 0)
        {
            float scale = height / CompassDvarFloat("compassMaxRange"u8);
            float dx = (world[0] - origin[0]) * scale;
            float dy = (world[1] - origin[1]) * scale;
            x = yaw.Y * dx - yaw.X * dy;
            y = -(yaw.Y * dy) - yaw.X * dx;
        }
        else
        {
            cg.Read("cg.compassMap", "LUI_WorldPosToCompass (00878b60)");
            float dx = world[0] - cg.compassMapUpperLeft[0];
            float dy = world[1] - cg.compassMapUpperLeft[1];
            x = (cg.compassNorth[1] * dx - cg.compassNorth[0] * dy) / cg.compassMapWorldSize[0];
            y = (-(cg.compassNorth[1] * dy) - cg.compassNorth[0] * dx) / cg.compassMapWorldSize[1];
            x = (x - 0.5f) * width;
            y = (y - 0.5f) * height;
        }
        bool clippedAny = false;
        if (!clipped.IsEmpty && width >= 0.0f && height >= 0.0f)
        {
            float halfWidth = width * 0.5f;
            clipped[0] = x;
            clipped[1] = y;
            if (x > halfWidth)
            {
                float factor = halfWidth / x;
                clipped[0] = x * factor;
                clipped[1] = y * factor;
                clippedAny = true;
            }
            else if (width * -0.5f > x)
            {
                float factor = -(halfWidth / x);
                clipped[0] = x * factor;
                clipped[1] = y * factor;
                clippedAny = true;
            }
            float cy = clipped[1];
            float halfHeight = height * 0.5f;
            if (cy > halfHeight)
            {
                float factor = halfHeight / cy;
                clipped[0] *= factor;
                clipped[1] *= factor;
                clippedAny = true;
            }
            else if (height * -0.5f > cy)
            {
                float factor = -(halfHeight / cy);
                clipped[0] *= factor;
                clipped[1] *= factor;
                clippedAny = true;
            }
        }
        if (!unclipped.IsEmpty)
        {
            unclipped[0] = x;
            unclipped[1] = y;
        }
        return clippedAny;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00878d50 (esi = width, edi = height; compassType, size, compassHeight): partial map: compassObjectiveWidth /
    // Height (01079dec / 01079dfc), each replaced by the objective's size (objective_setsize) * (compassHeight /
    // compassMaxRange) when that component is not 0 (ucomiss: NaN counts as set); returns whether one was. Full map: 16
    // (zombies session mode, 0064a740(4)) or 18, both * 1.33 (00bd7540); returns false.
    // ---------------------------------------------------------------------------------------------------------
    static bool CompassObjectiveSize(int compassType, float[] size, float compassHeight, out float width, out float height)
    {
        if (compassType == 0)
        {
            bool custom = false;
            width = CompassDvarFloat("compassObjectiveWidth"u8);
            height = CompassDvarFloat("compassObjectiveHeight"u8);
            float scale = compassHeight / CompassDvarFloat("compassMaxRange"u8);
            if (size[0] != 0.0f)
            {
                width = size[0] * scale;
                custom = true;
            }
            if (size[1] != 0.0f)
            {
                height = size[1] * scale;
                return true;
            }
            return custom;
        }
        float baseSize = LuiCodSeam.LUI_CoD_MPSeam_SessionModeIsMode(4) ? 16.0f : 18.0f;
        width = baseSize;
        height = baseSize;
        width = width * BitConverter.Int32BitsToSingle(0x3faa3d71);
        height = height * BitConverter.Int32BitsToSingle(0x3faa3d71);
        return false;
    }

    // t6mp 00878fc0(compassType) (eax = lcn): colour-blind assist: not on a spectator's full map; else cg +0x686d4.
    static bool CompassColorBlind(int localClientNum, int compassType, LuiCodCgame cg)
    {
        if (compassType == 1 && CompassSpectating(localClientNum))
            return false;
        cg.Read("cg.colorBlindAssist", "the compass objective icon (00878fc0)");
        return cg.colorBlindAssist != 0;
    }

    // Dvar_GetUnpackedColor (006d7850) into a scratch colour; the caller keeps r, g, b.
    static void CompassUnpackedRgb(ReadOnlySpan<byte> dvar, Span<float> color)
    {
        Span<float> rgba = stackalloc float[4];
        Dvars.Dvar_GetUnpackedColor(LuiDvar(dvar), rgba);
        color[0] = rgba[0];
        color[1] = rgba[1];
        color[2] = rgba[2];
    }

    // CG_GetEntity (0069d870) through the host's cgame world.
    static LuiCodCEntityPose CompassObjectiveEntity(int entNum, uint address)
    {
        if ((uint)entNum >= 0x3ff)
            throw new HksTrapException(address, $"the compass objective's entNum {entNum} indexes cg_entitiesArray out of range");
        var resolver = LuiCodEngine.Current.CgameEntityPose
            ?? throw new HksTrapException(address, "CG_GetEntity (0069d870): the host has no cgame entity world");
        return resolver(entNum);
    }

    /// <summary>One compass objective icon as 004b4690 hands it to 005ace00: the rectangle (left, top, right, bottom),
    /// the colour (its alpha before the pass alpha multiplies it), the material and the angle in radians.</summary>
    internal readonly record struct CompassObjectiveDraw(float Left, float Top, float Right, float Bottom, float R, float G,
                                                         float B, float A, uint Material, float Angle);

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004b4690(lcn, cg, slot, element, root, alpha, L, objective, compassType, stencilToPartialMap,
    // clientObjective): one objective's compass icon, drawn about its centre (005ace00) with the colour's alpha * alpha.
    // index: the objective's bank index (0..31 snapshot, 32..63 client).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIX_DrawCompassObjective(int localClientNum, LuiCodCgame cg, int slot, uint element, uint root,
                                          float alpha, uint L, LuiCodObjective objective, int index, int compassType,
                                          bool stencilToPartialMap)
    {
        Span<float> rect = [F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                            F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom)];
        Span<float> elementColor = [F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                                    F(element, HL.LUIElement.blue), F(element, HL.LUIElement.alpha)];
        if (LUIX_CompassObjective(localClientNum, cg, slot, rect, elementColor, objective, index, compassType,
                                  stencilToPartialMap) is not { } draw)
            return;
        LUI_CustomDrawRectRotCentered(element, root, draw.Left, draw.Top, draw.Right, draw.Bottom, draw.R, draw.G, draw.B,
                                      draw.A * alpha, draw.Material, draw.Angle, L);
    }

    /// <summary>004b4690's computation: null where retail returns without drawing. rect: the element's global left, top,
    /// right, bottom; elementColor: its red, green, blue, alpha.</summary>
    internal static CompassObjectiveDraw? LUIX_CompassObjective(int localClientNum, LuiCodCgame cg, int slot,
                                                                ReadOnlySpan<float> rect, ReadOnlySpan<float> elementColor,
                                                                LuiCodObjective objective, int index, int compassType,
                                                                bool stencilToPartialMap)
    {
        // 004b46b4..004b4701: the compass rectangle and its centre.
        float left0 = rect[0], top0 = rect[1];
        float width = rect[2] - left0;
        float height = rect[3] - top0;
        float centerX = width * 0.5f + left0;
        float centerY = height * 0.5f + top0;
        // 004b4707..004b47c6: the icon of this slot; none: only a spectator's full map retries slot 1 (and then uses
        // the shoutcaster colours); else the shoutcaster flag of the local clientinfo.
        uint material = CompassObjectiveIcon(cg, objective, index, slot);
        bool shoutcaster;
        if (material == 0)
        {
            if (compassType != 1 || !CompassSpectating(localClientNum))
                return null;
            material = CompassObjectiveIcon(cg, objective, index, 1);
            if (material == 0)
                return null;
            shoutcaster = true;
            slot = 1;
        }
        else
        {
            var info0 = cg.clientinfo[CompassNextSnap(cg, 0x004b476a).ps.clientNum];
            if (compassType != 1 || !CompassSpectating(localClientNum) || info0.team == 0)
                shoutcaster = false;
            else
                shoutcaster = CompassProfileShoutcasterColors(localClientNum);
        }
        var info = CompassObjectiveMapInfo(cg, index, slot, 0x004dc4ee);
        // 004b47cb..004b47e5: only the pass of the objective's stencil flag (bit 5) draws it.
        if (((info.flags >> 5) & 1) != (stencilToPartialMap ? 1 : 0))
            return null;
        // 004b47eb..004b4850: the world position: the entity's pose origin unless ignoreEntity (bit 0) or no entity.
        Span<float> world = stackalloc float[3];
        if ((info.flags & 1) == 0 && objective.entNum != 0x3ff)
        {
            Vector3 origin = CompassObjectiveEntity(objective.entNum, 0x004b4815).Origin;
            world[0] = origin.X; world[1] = origin.Y; world[2] = origin.Z;
        }
        else
        {
            world[0] = objective.origin[0]; world[1] = objective.origin[1]; world[2] = objective.origin[2];
        }
        // 004b4855..004b48b2: the yaw vector (0057af10) and the 2D distance to the view origin.
        Vector2 yaw = LUIX_CompassPlayerYawVector(cg);
        cg.Read("cg.refdef.vieworg", "the compass objective icon (004b486d)");
        float dx = world[0] - cg.refdefVieworg[0];
        float dy = world[1] - cg.refdefVieworg[1];
        float distance = MathF.Sqrt(dy * dy + dx * dx);
        // 004b48c1..004b48e2: the colour starts as the element's.
        Span<float> color = stackalloc float[4];
        elementColor[..4].CopyTo(color);
        // 004b48e8..004b4958: passFade = the icon fade * CG_FadeCompass.
        float fade = LUIX_CompassFade(localClientNum, compassType, cg);
        float iconFade = LUIX_CompassFadeIcons(localClientNum, compassType, cg);
        float passFade = iconFade * fade;
        // 004b495e..004b498a: shoutcaster colours: the faction colour of the objective's team (alpha kept).
        if (shoutcaster && objective.teamNum != 0)
            CompassFactionColor(objective.teamNum, color, 0x004b497c);
        // 004b4990..004b4a17: the distance fade, which replaces the alpha: 1.0 within compassMaxRange or from 2048 on;
        // between them 1 - t * 0 (t = (distance - range) / (2048 - range), 0 when 2048 == range).
        float range = CompassDvarFloat("compassMaxRange"u8);
        float distanceFade;
        if (!(range < distance) && !float.IsNaN(range) && !float.IsNaN(distance))
        {
            distanceFade = 1.0f;
        }
        else if (!(distance < 2048.0f) && !float.IsNaN(distance))
        {
            distanceFade = 1.0f;
        }
        else
        {
            float span = 2048.0f - range;
            float t = 0.0f;
            if (span != 0.0f || float.IsNaN(span))
                t = (distance - range) / span;
            distanceFade = 1.0f - t * 0.0f;
        }
        color[3] = distanceFade;
        // 004b4a09..004b4b96: the projected (unclipped) and clipped positions.
        Span<float> projected = stackalloc float[2];
        Span<float> clipped = stackalloc float[2];
        bool outside = false;
        if (!stencilToPartialMap)
        {
            cg.Read("cg.refdef.vieworg", "the compass objective icon (004b4a65)");
            outside = LUI_WorldPosToCompass(cg, compassType, width, height, yaw, cg.refdefVieworg, world, clipped, projected);
        }
        else if (compassType == 0)
        {
            float scale = height / range;
            float sx = (world[0] - cg.refdefVieworg[0]) * scale;
            float sy = (world[1] - cg.refdefVieworg[1]) * scale;
            projected[0] = yaw.Y * sx - yaw.X * sy;
            projected[1] = -(yaw.Y * sy) - yaw.X * sx;
        }
        else
        {
            cg.Read("cg.compassMap", "the compass objective icon (004b4b18)");
            float mx = world[0] - cg.compassMapUpperLeft[0];
            float my = world[1] - cg.compassMapUpperLeft[1];
            projected[0] = ((cg.compassNorth[1] * mx - cg.compassNorth[0] * my) / cg.compassMapWorldSize[0] - 0.5f) * width;
            projected[1] = ((-(cg.compassNorth[1] * my) - cg.compassNorth[0] * mx) / cg.compassMapWorldSize[1] - 0.5f) * height;
        }
        projected[0] = projected[0] + centerX;
        clipped[0] = clipped[0] + centerX;
        projected[1] = projected[1] + centerY;
        clipped[1] = clipped[1] + centerY;
        // 004b4bd3..004b4bf2: an objective outside the compass is dropped when it clips to the map (bit 3).
        if (outside && ((info.flags >> 3) & 1) != 0)
            return null;
        // 004b4bf8..004b4c8e: the icon size; the alpha capped at passFade; the map info's icon size (when not 0) * 1.33.
        bool customSize = CompassObjectiveSize(compassType, objective.size, height, out float iconWidth, out float iconHeight);
        if (color[3] > passFade)
            color[3] = passFade;
        if (info.iconSize != 0.0f)
        {
            iconHeight = info.iconSize * BitConverter.Int32BitsToSingle(0x3faa3d71);
            iconWidth = iconHeight;
        }
        // 004b4c94..004b4cf3: the top left corner: the clipped position, or the projected one when stencilled.
        float left = (stencilToPartialMap ? projected[0] : clipped[0]) - iconWidth * 0.5f;
        float top = (stencilToPartialMap ? projected[1] : clipped[1]) - iconHeight * 0.5f;
        // 004b4cf3..004b4d4f: the rotation: 180 for a flipped icon (bit 2), else 0; the view yaw (cg +0x648f4) for a
        // rotateWithEntity (bit 1) objective on the partial map or a custom-sized one.
        bool rotateWithEntity = ((info.flags >> 1) & 1) != 0;
        bool flipIcon = ((info.flags >> 2) & 1) != 0;
        float rotation = flipIcon ? 180.0f : 0.0f;
        if ((compassType == 0 && rotateWithEntity) || customSize)
        {
            cg.Read("cg.refdefViewAngles", "the compass objective icon (004b4d47)");
            rotation = cg.refdefViewAngles[1];
        }
        // 004b4d55..004b4f34: the colour.
        if (((info.flags >> 4) & 1) != 0)
        {
            // colorMaterialInCode: nothing without a valid local clientinfo; friendly = the objective's team is ours
            // (or, teamless, we own it); shoutcaster: the faction colour; friendly: g_TeamColor_MyTeamAlt (colour-blind)
            // or (0.509, 0.772, 0.537); enemy: g_TeamColor_EnemyTeamAlt or (0.894, 0.501, 0.537), the alpha * passFade.
            var local = cg.clientinfo[CompassNextSnap(cg, 0x004b4d70).ps.clientNum];
            if (!local.infoValid)
                return null;
            bool enemy = local.team == 0 ? cg.clientNum != objective.ownerNum : local.team != objective.teamNum;
            if (shoutcaster)
            {
                CompassFactionColor(objective.teamNum, color, 0x004b4dc9);
            }
            else if (!enemy)
            {
                if (CompassColorBlind(localClientNum, compassType, cg))
                {
                    CompassUnpackedRgb("g_TeamColor_MyTeamAlt"u8, color);   // dvar 01140a0c
                }
                else
                {
                    color[0] = BitConverter.Int32BitsToSingle(0x3f024dd3);
                    color[1] = BitConverter.Int32BitsToSingle(0x3f45a1cb);
                    color[2] = BitConverter.Int32BitsToSingle(0x3f0978d5);
                }
            }
            else
            {
                if (CompassColorBlind(localClientNum, compassType, cg))
                {
                    CompassUnpackedRgb("g_TeamColor_EnemyTeamAlt"u8, color);   // dvar 010ac1a4
                }
                else
                {
                    color[0] = BitConverter.Int32BitsToSingle(0x3f64dd2f);
                    color[1] = BitConverter.Int32BitsToSingle(0x3f004189);
                    color[2] = BitConverter.Int32BitsToSingle(0x3f0978d5);
                }
                color[3] = color[3] * passFade;
            }
        }
        else if (!(compassType == 1 && CompassSpectating(localClientNum)))
        {
            // 004b4ec9..004b4f2e: colour-blind assist (cgArray +0x686d4) on slot 0: the green / red supply drop icons
            // (cgMedia 0114071c / 01140720) become compass_supply_drop_white (01140718) in the team colour.
            cg.Read("cg.colorBlindAssist", "the compass objective icon (004b4ece)");
            if (cg.colorBlindAssist != 0 && slot == 0)
            {
                if (material == CompassMaterial("compass_supply_drop_green"u8))
                {
                    material = CompassMaterial("compass_supply_drop_white"u8);
                    CompassUnpackedRgb("g_TeamColor_MyTeamAlt"u8, color);
                }
                else if (material == CompassMaterial("compass_supply_drop_red"u8))
                {
                    material = CompassMaterial("compass_supply_drop_white"u8);
                    CompassUnpackedRgb("g_TeamColor_EnemyTeamAlt"u8, color);
                }
            }
        }
        // 004b4f37..004b4f7f: a rotateWithEntity objective with an entity turns by the entity's yaw while its centity is
        // valid (+0x378 & 2).
        if (rotateWithEntity && objective.entNum != 0x3ff)
        {
            var cent = CompassObjectiveEntity(objective.entNum, 0x004b4f54);
            if (cent.Valid)
                rotation = AngleNormalize360(rotation - cent.Angles.Y);
        }
        // 004b4f82..004b5032: the rectangle (right = left + width, bottom = top + height) and the angle for 005ace00.
        float angle = rotation * BitConverter.Int32BitsToSingle(0x3c8efa35);
        return new CompassObjectiveDraw(left, top, left + iconWidth, top + iconHeight, color[0], color[1], color[2], color[3],
                                        material, angle);
    }
}
