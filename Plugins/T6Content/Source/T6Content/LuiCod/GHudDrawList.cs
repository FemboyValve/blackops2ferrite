using System.Numerics;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// G4 client: the cgame's native 2D hud elem pass (t6mp CG_Draw2dHudElems 006ff2f0 -> GetSortedHudElems 007a6fc0 ->
// CG_Draw2dHudElemList 007a7030 -> DrawSingleHudElem2d 007a6ce0 -> DrawHudElemString 007a5150 / DrawHudElemMaterial
// 007a5760). Retail runs the pass from CG_DrawActive (0079b910: 0079b9c4 / 0079ba23 with foreground 0, 007ee549 with
// foreground 1), before the frame's LUI render; the LUI "setupHudElems" is a stub, so these elements are drawn only here.
// Emission goes through the text and picture commands of GHudDrawText.cs.
//
// Not ported (loud traps at the t6mp address): the weapon-dependent gates when no weapon agent is bound (overlay reticle
// 00646700, CG_IsTvguided 006b8460, see ILuiCodHudGates), the UI3D windows (ui3dWindow >= 0 is filtered by the list; a
// negative window is the only case that reaches the painter), waypoints (007a5e70), the redact text effect of
// DrawHudElemString (elem flag 0x80) and the dual-play material arm. The sound hooks of DrawHudElemString (the typewriter
// pulse sound 0050ef90 and the decode loop) are the sound lane's: omitted.
// ============================================================================

/// <summary>The cgame facts the hud elem list gates read that belong to the weapon system (G5): the overlay reticle test
/// (t6mp 00646700) and CG_IsTvguided (006b8460). The default answers with loud traps.</summary>
internal interface ILuiCodHudGates
{
    /// <summary>t6mp 00646700(&amp;cg.predictedPlayerState): BG_GetOverlayReticle(ps.weapon) != 0 and ps.zoom >= the threshold.</summary>
    bool OverlayReticleActive(LuiCodCgame cg);

    /// <summary>t6mp 006b8460(lcn, 0): CG_IsTvguided (the weapon half: 0043f390, 005b4760, 005846f0).</summary>
    bool IsTvguided(LuiCodCgame cg);
}

internal sealed class UntranscribedHudGates : ILuiCodHudGates
{
    public bool OverlayReticleActive(LuiCodCgame cg) =>
        throw new HksTrapException(0x00646700, "hud elem scope gate: BG_GetOverlayReticle / zoom (weapon agent) is not ported");

    public bool IsTvguided(LuiCodCgame cg) =>
        throw new HksTrapException(0x006b8460, "hud elem list: CG_IsTvguided (the weapon half) is not ported");
}

internal sealed partial class LuiCodHudDraw
{
    /// <summary>The weapon-dependent gates (G5 supplies the real ones).</summary>
    public ILuiCodHudGates Gates { get; set; } = new UntranscribedHudGates();

    // ===== t6mp 007a6f90: the qsort comparator over the hud elem pointers: the sign of (a.sort - b.sort) =====
    static int CompareHudElems(LuiCodHudElem a, LuiCodHudElem b)
    {
        float diff = a.sort - b.sort;
        if (0.0f > diff)
            return -1;
        return diff > 0.0f ? 1 : 0;
    }

    // ===== t6mp 007a6fc0: GetSortedHudElems(out list): ps.hud current then archival (type != 0 each, up to 31 per bank),
    //      sorted by .sort with the CRT qsort (00a730f0; the tie order is its) =====
    public List<LuiCodHudElem> GetSortedHudElems(LuiCodCgame cg)
    {
        var list = new List<LuiCodHudElem>();
        LuiCodSnapshot? snap = cg.nextSnap;
        if (snap == null)
            return list;
        foreach (LuiCodHudElem[] bank in new[] { snap.ps.hudCurrent, snap.ps.hudArchival })
        {
            for (int i = 0; i < 31; ++i)
            {
                if (bank[i].type != 0)
                    list.Add(bank[i]);
            }
        }
        var mem = new byte[list.Count * 4];
        for (int i = 0; i < list.Count; ++i)
            BitConverter.TryWriteBytes(mem.AsSpan(i * 4), i);
        BgParse.qsort(mem, 0, list.Count, 4, (a, b) => CompareHudElems(list[BitConverter.ToInt32(mem, a)], list[BitConverter.ToInt32(mem, b)]));
        var sorted = new List<LuiCodHudElem>(list.Count);
        for (int i = 0; i < list.Count; ++i)
            sorted.Add(list[BitConverter.ToInt32(mem, i * 4)]);
        return sorted;
    }

    // ===== t6mp 006ff2f0: CG_Draw2dHudElems(localClientNum, foreground) =====
    public void CG_Draw2dHudElems(int localClientNum, bool foreground)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x006ff2f5, "CG_Draw2dHudElems: cgArray is NULL");
        List<LuiCodHudElem> list = GetSortedHudElems(cg);
        LuiCodSnapshot? snap = cg.nextSnap;
        if (snap == null || list.Count == 0)
            return;
        LuiCodPlayerState ps = snap.ps;
        bool drawWhenDead = ps.pm_type < 10;
        bool killCam = cg.inKillCam != 0 || ps.pm_type == 5;
        if ((ps.eFlags2 & 0x10000000) != 0)
            drawWhenDead = true;
        CG_Draw2dHudElemList(cg, list, localClientNum, foreground, drawWhenDead, killCam);
    }

    // The byte 034263b9 + controller * 0x24 (SetUIActive's, t6mp 00499a70): the controller's UI is up.
    static bool UiActive(int localClientNum) =>
        M.U8(unchecked(LuiCod.T6_LUI_CoD_block_034263b8 + (uint)(localClientNum * 0x24) + 1)) != 0;

    // t6mp 00510790 (demo.state == DEMO_STATE_PLAYING): the demo filter 0042fa50 answers false outside a demo.
    bool DemoFiltersHudElem(LuiCodHudElem he)
    {
        if (!engine_.demoPlaying)
            return false;
        throw new HksTrapException(0x0042fa50, "Demo_ShouldFilterHudElement: demo playback is not transcribed");
    }

    // ===== t6mp 007a7030: CG_Draw2dHudElemList(count; edi = list, localClientNum, foreground, drawWhenDead, killCam) =====
    internal void CG_Draw2dHudElemList(LuiCodCgame cg, List<LuiCodHudElem> list, int localClientNum, bool foreground,
        bool drawWhenDead, bool killCam)
    {
        foreach (LuiCodHudElem he in list)
        {
            if ((sbyte)he.ui3dWindow >= 0)
                continue;
            if (!drawWhenDead && (he.flags & 2) != 0)
                continue;
            if (foreground ? (he.flags & 1) == 0 : (he.flags & 1) != 0)
                continue;
            if ((he.flags & 4) != 0 && UiActive(localClientNum))
                continue;
            if ((he.flags & 0x2000) != 0 && Gates.OverlayReticleActive(cg))
                continue;
            if (killCam && (he.flags & 0x40) != 0)
                continue;
            if ((Gates.IsTvguided(cg) || (cg.nextSnap!.ps.eFlags2 & 0x10000000) != 0) && (he.flags & 0x400) != 0)
                continue;
            if (DemoFiltersHudElem(he))
                continue;
            DrawSingleHudElem2d(localClientNum, he);
        }
    }

    // ===== t6mp 007a6ce0: DrawSingleHudElem2d(eax = elem, localClientNum) =====
    internal void DrawSingleHudElem2d(int localClientNum, LuiCodHudElem he)
    {
        if (he.type == 0)
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007a6dc2, "DrawSingleHudElem2d: cgArray is NULL");
        if ((sbyte)he.ui3dWindow >= 0)
            throw new HksTrapException(0x007a6d12, "hud elem inside a UI3D window (g_ui3dStack push / pop) is not ported");
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        if (he.type == 0xf)
        {
            if ((he.flags & 0x1000) == 0)
                DrawOffscreenViewableWaypoint(localClientNum, he);
            return;
        }
        int timeNow = cg.time;
        uint color = LuiCodBgHudElem.BG_LerpHudColors(he, timeNow);
        if (LuiCod.IsSpectatingOrDemoFreeCam_desc(localClientNum) && he.type == 0x10)
        {
            // 007a6df6: a shoutcaster's perk elem follows PROFILE_SHOUTCASTER_PERKS (setting 0x57, 00521080): 0 hides it,
            // 2 draws it opaque, any other value draws it as authored.
            int perks = engine_.GamerProfile.GamerProfile_GetInt(0x57, LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum));
            if (perks == 0)
                return;
            if (perks == 2)
                color |= 0xff000000;
            else if ((color >> 24) == 0)
                return;
        }
        else if ((color >> 24) == 0)
            return;
        var cghe = new LuiCodCgHudElem { timeNow = timeNow };
        cghe.color = HudElemColorToVec4(color);
        GetHudElemInfo(localClientNum, he, cghe);
        if (cghe.label[0] != 0)
        {
            DrawHudElemString(cghe, localClientNum, p, he, cghe.label);
            cghe.x = cghe.x + cghe.labelWidth;
        }
        switch (he.type)
        {
            case 1: case 2: case 3: case 4: case 5: case 7: case 9: case 10: case 11: case 12:
                if (cghe.text[0] != 0)
                    DrawHudElemString(cghe, localClientNum, p, he, cghe.text);
                break;
            case 8:
                DrawHudElemMaterial(localClientNum, cghe, he);
                break;
            case 13: case 14:
                DrawHudElemClock(localClientNum, he, cghe);
                break;
            case 16:
                DrawHudElemPerks(localClientNum, p, he, cghe);
                break;
        }
    }

    // t6mp 007a6b50 (server 00445bb0): collections are tested against both predicted perk words,
    // grouped by specialty slot 21..23, with at most two icons/names in each category.
    internal void DrawHudElemPerks(int localClientNum, LuiCodScreenPlacement p, LuiCodHudElem he, LuiCodCgHudElem cghe)
    {
        var u = engine_.Unlockables;
        var ps = engine_.cgArray!.predictedPlayerState;
        int[] counts = new int[3];
        int[] selected = new int[6];
        int total = u.I32(BgUnlockables.numSpecialtyCollectionOffset);
        for (int i = 0; i < total; ++i)
        {
            int coll = BgUnlockables.specialtyCollectionOffset + i * 12;
            int index = u.I32(coll);
            int item = BgUnlockables.ItemOffset(index);
            if ((sbyte)u.U8(item + BgUnlockables.item_allocationCost) < 0) continue;
            uint a = unchecked((uint)u.I32(coll + 4)), b = unchecked((uint)u.I32(coll + 8));
            if ((a | b) == 0 || (ps.perks[0] & a) != a || (ps.perks[1] & b) != b) continue;
            int category = u.I32(item + BgUnlockables.item_loadoutSlot) - 21;
            if ((uint)category >= 3 || counts[category] >= 2) continue;
            selected[category * 2 + counts[category]++] = index;
        }
        int active = 0;
        for (int category = 0; category < 3; ++category)
        {
            int count = counts[category];
            if (count == 0) continue;
            float width = HudElemMaterialWidth(p, he, cghe), height = HudElemMaterialHeight(p, he, cghe);
            float offset = (3 - active) * height;
            float y = OffsetHudElemY(he, cghe, offset - (cghe.height - height));
            float x = cghe.x, spacing = 1.0f;
            if (DvarBoolOrFalse("r_dualPlayEnable"u8))
            {
                x += width * 0.5f;
                y += 32.0f; // t6mp 00bfcf68
                spacing = 2.0f;
            }
            var names = new LUI_CoD_ConversionArguments { argCount = count };
            for (int j = 0; j < count; ++j)
            {
                int index = selected[category * 2 + j];
                byte[] image = u.BG_UnlockablesGetColStringForItemIndex(index, 6) ?? [];
                uint material = image.Length == 0 || image[0] == 0 ? Lui.Lui.Assets!.DefaultMaterial : Lui.Lui.LUI_Material_RegisterHandle_desc(image);
                DrawPerkPhysicalPicture(x - j * spacing * width, y, width, height, cghe.color, material);
                byte[] nameCol = u.BG_UnlockablesGetColStringForItemIndex(index, 3) ?? [];
                names.args[j] = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(nameCol), "hudelem string"u8, 0);
            }
            LuiCStr text = names.args[0];
            if (count == 2)
            {
                byte[] converted = new byte[0x400];
                LuiCodSeam.LUI_CoD_T0Seam_UI_ReplaceConversions(
                    LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("MPUI_X_SLASH_Y"u8)), names, converted, converted.Length);
                text = LuiCStr.At(converted);
            }
            float textX = cghe.x - 10.0f - HudElemStringWidth(localClientNum, he, cghe, text.Bytes) - width * (count - 1);
            float textY = OffsetHudElemY(he, cghe, offset - (cghe.height - cghe.fontHeight) + 10.0f);
            if (DvarBoolOrFalse("r_dualPlayEnable"u8)) textY += 32.0f;
            HudStringCommand c = HudElemStringCommand(cghe, p, he);
            float k = FontPixelScale(cghe.font, cghe.fontScale);
            float sx = (k / cg_hudSplitscreenScale) * p.scaleRealToVirtual.Y * cg_hudSplitscreenScale * p.scaleVirtualToReal.X;
            R_AddCmdDrawTextWithEffects(text.Bytes, int.MaxValue, c.font, textX, textY + cghe.fontHeight,
                1, sx, k, 0, c.color, 0, c.glow, c.fxBirthTime, c.fxLetterTime, c.fxDecayStart, c.fxDecayDuration);
            ++active;
        }
    }

    // t6mp 004af040: CL_DrawStretchPicPhysicalDPx2Internal, reached by the perk icon painter.
    // Active dual-play doubles physical width around the original center; enable controls the row placement separately.
    internal void DrawPerkPhysicalPicture(float x, float y, float width, float height, Vector4 color, uint material)
    {
        if (DvarBoolOrFalse("r_dualPlayActive"u8))
        {
            float oldWidth = width;
            width = width * 2.0f; // t6mp 00d30a00
            x = (oldWidth * 0.5f + x) - width * 0.5f;
        }
        UI_DrawStretchPic(x, y, width, height, 0, 0, 1, 1, color, material);
    }

    // ===== t6mp 007a5150: DrawHudElemString(eax = cghe, localClientNum, scrPlace, text; edi = elem) =====
    // The pen: x = cghe.x, y = OffsetHudElemY(-(height - fontHeight)) + fontHeight; the scale: the font's pixel scale k
    // (007332c0), yScale = k, xScale = ui3dX * ((k / hudSplitscreenScale) / ui3dY * realToVirtual.y * hudSplitscreenScale)
    // * virtualToReal.x (x87, 53-bit mantissa, rounded to float where the binary stores). Style 3 (shadow), the glow colour
    // is the elem's glowColor bytes, dimmed while paused, the effect times are the elem's (the effect letter time traps in
    // R_AddCmdDrawTextWithEffects).
    internal void DrawHudElemString(LuiCodCgHudElem cghe, int localClientNum, LuiCodScreenPlacement p, LuiCodHudElem he,
        byte[] text)
    {
        HudStringCommand c = HudElemStringCommand(cghe, p, he);
        PlayHudElemPulseSounds(localClientNum, cghe, he, text, c.fxBirthTime);   // GHudPulseTextSounds.cs
        // 007a52f9: the redact effect (elem flag 0x80, setredactfx) goes to R_AddCmdDrawTextWithRedactEffects (server 008a3100:
        // command flag 0x4000 with the two redact times), whose rectangles DrawText2D cannot draw yet.
        if ((he.flags & 0x80) != 0)
            throw new HksTrapException(0x007a52f9,
                "hud text redact effect (flag 0x80): the redaction rectangles (rgp.redactMaterial1..3) are not ported");
        // 0x800 (setcod7decodefx) is the COD7 decode, else 0x4000 (settypewriterfx) the COD7 typewriter, else the effect
        // times alone (setpulsefx).
        TextEffect effect = (he.flags & 0x800) != 0 ? TextEffect.Cod7Decode
            : (he.flags & 0x4000) != 0 ? TextEffect.Cod7TypeWriter : TextEffect.Effects;
        R_AddCmdDrawTextWithEffects(text, 0x7fffffff, c.font, c.x, c.y, c.w, c.xScale, c.yScale, 0.0f, c.color, c.style, c.glow,
            c.fxBirthTime, c.fxLetterTime, c.fxDecayStart, c.fxDecayDuration, effect: effect);
    }

    /// <summary>The arguments DrawHudElemString hands UI_DrawTextWithEffects (t6mp 00497ea0).</summary>
    internal readonly record struct HudStringCommand(uint font, float x, float y, float w, float xScale, float yScale, Vector4 color,
        int style, Vector4 glow, int fxBirthTime, int fxLetterTime, int fxDecayStart, int fxDecayDuration);

    internal HudStringCommand HudElemStringCommand(LuiCodCgHudElem cghe, LuiCodScreenPlacement p, LuiCodHudElem he)
    {
        float y = OffsetHudElemY(he, cghe, -(cghe.height - cghe.fontHeight));
        float k = FontPixelScale(cghe.font, cghe.fontScale);
        float t1 = (float)((double)k / (double)cg_hudSplitscreenScale);
        float t2 = (float)((double)t1 / (double)Ui3dScaleY() * (double)p.scaleRealToVirtual.Y * (double)cg_hudSplitscreenScale);
        float xScale = (float)((double)Ui3dScaleX() * (double)t2 * (double)p.scaleVirtualToReal.X);
        int fxBirth = he.fxBirthTime;
        if (fxBirth != 0 && fxBirth > cghe.timeNow)
            fxBirth = cghe.timeNow;
        const float inv255 = 0.003921568859368563f;
        var glow = new Vector4((float)(he.glowColor & 0xff) * inv255, (float)(he.glowColor >> 8 & 0xff) * inv255,
            (float)(he.glowColor >> 16 & 0xff) * inv255, (float)(he.glowColor >> 24 & 0xff) * inv255);
        if (Dvars.Dvar_GetInt(Dv("cl_paused"u8) ?? throw new InvalidOperationException("cl_paused is not registered")) != 0)
        {
            float b = DvarFloat("hudElemPausedBrightness"u8);
            glow.X = glow.X * b;
            glow.Y = glow.Y * b;
            glow.Z = glow.Z * b;
        }
        return new HudStringCommand(cghe.font, cghe.x, y + cghe.fontHeight, 1.0f, xScale, k, cghe.color, 3, glow, fxBirth,
            he.fxLetterTime, he.fxDecayStartTime, he.fxDecayDuration);
    }

    // ===== t6mp 007a5760: DrawHudElemMaterial(ecx = localClientNum, eax = cghe, elem) =====
    // The material named by configstring 0x82a + materialIndex (1..255, 00424610); picture at cghe.x with the material
    // width and height, bottom aligned (OffsetHudElemY(-(height - materialHeight))), texture rect (0, 0, 1, 1).
    internal void DrawHudElemMaterial(int localClientNum, LuiCodCgHudElem cghe, LuiCodHudElem he)
    {
        int index = he.materialIndex;
        if ((uint)(index - 1) > 0xfe)
            return;
        ReadOnlySpan<byte> name = engine_.gameState.Get(0x82a + index);
        if (name.Length == 0 || name[0] == 0)
            return;
        if (name.Length >= 0x40)
            throw new HksTrapException(0x00424632, "hud elem material name longer than 63 characters (00424610 copy bound)");
        uint material = Lui.Lui.LUI_Material_RegisterHandle_desc(name);
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        float width = HudElemMaterialWidth(p, he, cghe);
        float height = HudElemMaterialHeight(p, he, cghe);
        float y = OffsetHudElemY(he, cghe, -(cghe.height - height));
        if (DvarBoolOrFalse("r_dualPlayActive"u8))
            throw new HksTrapException(0x007a5812, "hud elem material with r_dualPlayActive (the split-screen arms) is not ported");
        UI_DrawStretchPic(cghe.x, y, width, height, 0.0f, 0.0f, 1.0f, 1.0f, cghe.color, material);
    }
    // ===== t6mp 00424610: the material name of configstring 0x82a + index (1..255), when it is not empty and shorter than
    //      size =====
    bool HudElemMaterialName(int index, int size, out ReadOnlySpan<byte> name)
    {
        name = default;
        if ((uint)(index - 1) > 0xfe)
            return false;
        name = engine_.gameState.Get(0x82a + index);
        return name.Length != 0 && name[0] != 0 && name.Length < size;
    }

    // ===== t6mp 007a5e70: DrawOffscreenViewableWaypoint(eax = localClientNum, elem) (server 00444fa0) =====
    // The 2D half of a waypoint elem (type 15 without flag 0x1000): projects the world/target-entity position to screen
    // space, clamps offscreen waypoints to the padded viewport edges with a rotated pointer arrow, applies target ADS
    // fade and distance scale, and draws the icon plus optional label / distance text.
    internal void DrawOffscreenViewableWaypoint(int localClientNum, LuiCodHudElem he)
    {
        if (!HudElemMaterialName(he.offscreenMaterialIdx, 0x40, out ReadOnlySpan<byte> matName))
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007a5e75, "DrawOffscreenViewableWaypoint: cgArray is NULL");
        if (LuiCod.CG_IsFlashed_desc(cg) || LuiCod.CG_IsFlashedByTactical_desc(cg))
            return;
        uint lerpedColor = LuiCodBgHudElem.BG_LerpHudColors(he, cg.time);
        if ((lerpedColor >> 24) == 0)
            return;
        uint material = matName.Length == 0 || matName[0] == 0
            ? Lui.Lui.Assets!.DefaultMaterial
            : Lui.Lui.LUI_Material_RegisterHandle_desc(matName);
        Vector4 color = HudElemColorToVec4(lerpedColor);
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        float avgScale = (p.scaleVirtualToReal.X + p.scaleVirtualToReal.Y) * 0.5f;
        float iconW = DvarFloat("waypointIconWidth"u8) * p.scaleVirtualToReal.X;
        float iconH = DvarFloat("waypointIconHeight"u8) * p.scaleVirtualToReal.Y;
        float ptrW = DvarFloat("waypointOffscreenPointerWidth"u8) * p.scaleVirtualToReal.X;
        float ptrH = DvarFloat("waypointOffscreenPointerHeight"u8) * p.scaleVirtualToReal.Y;
        float ptrDist = DvarFloat("waypointOffscreenPointerDistance"u8) * avgScale;
        float distThreshAlpha = DvarFloat("waypointOffscreenDistanceThresholdAlpha"u8) * avgScale;
        if (distThreshAlpha < 0.1f)
            distThreshAlpha = 0.1f;
        float halfPtrH = ptrH * 0.5f;
        float padBase = halfPtrH + ptrDist;
        float padLeft = DvarFloat("waypointOffscreenPadLeft"u8) * p.scaleVirtualToReal.X + padBase;
        float padRight = DvarFloat("waypointOffscreenPadRight"u8) * p.scaleVirtualToReal.X + padBase;
        float padTop = DvarFloat("waypointOffscreenPadTop"u8) * p.scaleVirtualToReal.Y + padBase;
        float padBottom = DvarFloat("waypointOffscreenPadBottom"u8) * p.scaleVirtualToReal.Y + padBase;
        float tweakY = DvarFloat("waypointTweakY"u8) * p.scaleVirtualToReal.Y;

        Vector3 worldPos;
        if (he.targetEntNum == 0x3ff)
        {
            worldPos = new Vector3(he.x, he.y, he.z);
        }
        else
        {
            if (he.targetEntNum == cg.predictedPlayerState.clientNum)
                return;
            if ((uint)he.targetEntNum >= (uint)cg.clientEntities.Length)
                return;
            var cent = cg.clientEntities[he.targetEntNum];
            if ((cent.flags378 & 2) == 0)
                return;
            worldPos = cent.poseOrigin;
            if (cent.nextStateType == 1)
            {
                ReadOnlySpan<byte> offsetDvar;
                if (cg.clientinfo[he.targetEntNum].lastStandStartTime != 0)
                    offsetDvar = "waypointPlayerOffsetRevive"u8;
                else if ((cent.nextStateLerpEFlags & 8) != 0)
                    offsetDvar = "waypointPlayerOffsetProne"u8;
                else if ((cent.nextStateLerpEFlags & 4) != 0)
                    offsetDvar = "waypointPlayerOffsetCrouch"u8;
                else
                    offsetDvar = "waypointPlayerOffsetStand"u8;
                worldPos.Z += DvarFloat(offsetDvar);
            }
        }

        WorldPosToScreenPos(localClientNum, cg, p, worldPos, out Vector2 screenPos);
        screenPos.Y += tweakY;
        bool clamped = ClampScreenPosToEdges(p, ref screenPos, padLeft, padRight, padTop, padBottom,
            out Vector2 edgeNormal, out float edgeDist);
        bool offscreen;
        if (!clamped || edgeDist <= 0.0f)
        {
            offscreen = false;
            if ((he.flags & 0x100) != 0)
                WaypointTargetFade(cg, p, he, screenPos, ref color);
        }
        else
        {
            offscreen = true;
            Vector4 ptrColor = color;
            if (edgeDist < distThreshAlpha)
                ptrColor.W = (edgeDist / distThreshAlpha) * color.W;
            float scaleLen = DvarFloat("waypointOffscreenScaleLength"u8) * avgScale;
            float smallest = DvarFloat("waypointOffscreenScaleSmallest"u8);
            float offScale = edgeDist >= scaleLen
                ? smallest
                : (1.0f - edgeDist / scaleLen) + smallest * (edgeDist / scaleLen);
            iconW *= offScale;
            iconH *= offScale;
            float ptrX = edgeNormal.X * ptrDist + screenPos.X;
            float ptrY = edgeNormal.Y * ptrDist + screenPos.Y;
            uint ptrMat = Lui.Lui.LUI_Material_RegisterHandle_desc("hud_offscreenobjectivepointer"u8);
            float angleDeg = (float)Math.Atan2(edgeNormal.X, -edgeNormal.Y) * 57.2957795f;
            CL_DrawStretchPicPhysicalRotateXY(ptrX - ptrW * 0.5f, ptrY - halfPtrH, ptrW, ptrH,
                0.0f, 0.0f, 1.0f, 1.0f, angleDeg, ptrColor, ptrMat);
        }

        bool showDist = he.time == 1;
        bool hideIcon = showDist && offscreen;
        float distScale = GetScaleForDistance(cg, worldPos);
        if (!hideIcon)
        {
            float w = distScale * iconW;
            float h = distScale * iconH;
            UI_DrawStretchPic(screenPos.X - w * 0.5f, screenPos.Y - h * 0.5f, w, h,
                0.0f, 0.0f, 1.0f, 1.0f, color, material);
        }

        var cghe = new LuiCodCgHudElem { timeNow = cg.time };
        GetHudElemInfo(localClientNum, he, cghe);
        if (showDist && !hideIcon)
        {
            float dx = worldPos.X - cg.refdefVieworg[0];
            float dy = worldPos.Y - cg.refdefVieworg[1];
            int meters = (int)(MathF.Sqrt(dx * dx + dy * dy) * 0.0254f);
            byte[] distText = new byte[256];
            if (cghe.label[0] == 0)
                LuiCodSeam.Com_sprintf(distText, 256, "%im"u8, meters);
            else
                LuiCodSeam.Com_sprintf(distText, 256, "%s %im"u8, HksPrintfArg.Str(Terminated(cghe.label)), meters);
            Array.Copy(distText, cghe.label, 256);
            cghe.labelWidth = HudElemStringWidth(localClientNum, he, cghe, CStr(cghe.label)) * 1.5f;
            distScale *= 1.5f;
        }
        if (cghe.label[0] != 0 && !hideIcon)
        {
            float labelY = screenPos.Y - 15.0f;
            int style = (he.flags & 8) != 0 ? 3 : (he.flags & 0x10) != 0 ? 6 : 0;
            Vector4 textColor = (he.flags & 0x20) != 0 ? HudElemColorToVec4(he.glowColor) : color;
            float xScale = (distScale / cg_hudSplitscreenScale) * p.scaleRealToVirtual.Y *
                cg_hudSplitscreenScale * p.scaleVirtualToReal.X * cghe.fontScale;
            float yScale = cghe.fontScale * distScale;
            R_AddCmdDrawTextWithEffects(Terminated(cghe.label), 0x20, cghe.font,
                screenPos.X - cghe.labelWidth * 0.5f, labelY, 1.0f, xScale, yScale, 0.0f,
                textColor, style, Vector4.Zero, 0, 0, 0, 0);
        }
    }

    // ===== server 00444100: WorldPosToScreenPos(localClientNum, worldPos, outScreenPos) =====
    static bool WorldPosToScreenPos(int localClientNum, LuiCodCgame cg, LuiCodScreenPlacement p, Vector3 worldPos,
        out Vector2 outScreenPos)
    {
        cg.Read("cg.refdef", "WorldPosToScreenPos (00444100)");
        float dx = worldPos.X - cg.refdefVieworg[0];
        float dy = worldPos.Y - cg.refdefVieworg[1];
        float dz = worldPos.Z - cg.refdefVieworg[2];
        float[] axis = cg.refdefViewaxis;
        float fwd = axis[0] * dx + axis[1] * dy + axis[2] * dz;
        float side = axis[3] * dx + axis[4] * dy + axis[5] * dz;
        float up = axis[6] * dx + axis[7] * dy + axis[8] * dz;
        if (fwd >= 0.0f)
        {
            float inv = 1.0f / fwd;
            outScreenPos = new Vector2(
                (1.0f - (side / cg.refdefTanHalfFovX) * inv) * p.realViewportSize.X * 0.5f + p.realViewportBase.X,
                (1.0f - (up / cg.refdefTanHalfFovY) * inv) * p.realViewportSize.Y * 0.5f + p.realViewportBase.Y);
            return true;
        }
        const float deltaMin = 0.001f;
        float x = -side, y = -up;
        if (MathF.Abs(x) < deltaMin && MathF.Abs(y) < deltaMin)
        {
            outScreenPos = new Vector2(x, p.realViewportSize.Y * 2.0f);
            return false;
        }
        if (MathF.Abs(x) < deltaMin) x = deltaMin;
        if (MathF.Abs(y) < deltaMin) y = deltaMin;
        float vw = p.realViewportSize.X, vh = p.realViewportSize.Y;
        while (vw > 0.0f && MathF.Abs(x) < vw) { x *= vw; y *= vw; }
        while (vh > 0.0f && MathF.Abs(y) < vh) { x *= vh; y *= vh; }
        outScreenPos = new Vector2(x, y);
        return false;
    }

    // ===== server 00444700: ClampScreenPosToEdges(localClientNum, point, padLeft..padBottom, resultNormal, resultDist) =====
    bool ClampScreenPosToEdges(LuiCodScreenPlacement p, ref Vector2 point, float padLeft, float padRight,
        float padTop, float padBottom, out Vector2 resultNormal, out float resultDist)
    {
        float origX = point.X, origY = point.Y;
        float halfW = p.realViewportSize.X * 0.5f;
        float halfH = p.realViewportSize.Y * 0.5f;
        float leftEdge = (p.realTweakableMin.X + padLeft) - halfW;
        float rightEdge = halfW - ((p.realViewportSize.X - p.realTweakableMax.X) + padRight);
        float topEdge = (p.realTweakableMin.Y + padTop) - halfH;
        float bottomEdge = halfH - ((p.realViewportSize.Y - p.realTweakableMax.Y) + padBottom);
        point.X -= halfW;
        point.Y -= halfH;
        bool clamped = false;
        if (point.X < leftEdge)
        {
            float k = leftEdge / point.X;
            point.Y *= k;
            point.X *= k;
            clamped = true;
        }
        else if (point.X > rightEdge)
        {
            float k = rightEdge / point.X;
            point.Y *= k;
            point.X *= k;
            clamped = true;
        }
        if (point.Y < topEdge)
        {
            float k = topEdge / point.Y;
            point.X *= k;
            point.Y *= k;
            clamped = true;
        }
        else if (point.Y > bottomEdge)
        {
            float k = bottomEdge / point.Y;
            point.X *= k;
            point.Y *= k;
            clamped = true;
        }
        if (DvarBoolOrFalse("waypointOffscreenRoundedCorners"u8))
        {
            float radius = (p.scaleVirtualToReal.Y + p.scaleVirtualToReal.X) *
                DvarFloat("waypointOffscreenCornerRadius"u8) * 0.5f;
            float cx = point.X >= 0.0f ? rightEdge - radius : leftEdge + radius;
            float cy = point.Y >= 0.0f ? bottomEdge - radius : topEdge + radius;
            float dx = point.X - cx, dy = point.Y - cy;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            float inv = 1.0f / (len <= 0.0f ? 1.0f : len);
            float nx = dx * inv, ny = dy * inv;
            bool outX = point.X >= 0.0f ? nx > 0.0f : nx < 0.0f;
            bool outY = point.Y >= 0.0f ? ny > 0.0f : ny < 0.0f;
            if (outX && outY && len > radius)
            {
                point.X = nx * radius + cx;
                point.Y = ny * radius + cy;
                clamped = true;
            }
        }
        point.X += halfW;
        point.Y += halfH;
        if (clamped)
        {
            float rx = origX - point.X, ry = origY - point.Y;
            resultDist = MathF.Sqrt(rx * rx + ry * ry);
            float inv = 1.0f / (resultDist <= 0.0f ? 1.0f : resultDist);
            resultNormal = new Vector2(rx * inv, ry * inv);
        }
        else
        {
            resultNormal = Vector2.Zero;
            resultDist = 0.0f;
        }
        return clamped;
    }

    // ===== server 00444d60 / 00444e10: WaypointFadeGetTimeFrac & WaypointTargetFade =====
    void WaypointTargetFade(LuiCodCgame cg, LuiCodScreenPlacement p, LuiCodHudElem he, Vector2 screenPos, ref Vector4 color)
    {
        if (cg.predictedPlayerState.fWeaponPosFrac < 1.0f)
        {
            cg.waypointFadeTime = 0;
            return;
        }
        float distFade = DvarFloat("waypointDistFade"u8);
        if (distFade <= 0.0f)
            return;
        float dx = p.realViewportSize.X * 0.5f - screenPos.X;
        float dy = p.realViewportSize.Y * 0.5f - screenPos.Y;
        float distSq = dx * dx + dy * dy;
        if (distSq > distFade * distFade)
            return;
        int now = cg.time;
        if (cg.waypointFadeTime == 0)
            cg.waypointFadeTime = now;
        float distFrac = distSq / (distFade * distFade);
        int timeFade = Dvars.Dvar_GetInt(Dv("waypointTimeFade"u8)
            ?? throw new InvalidOperationException("waypointTimeFade is not registered"));
        float timeFrac = 0.0f;
        if (timeFade > 0 && cg.waypointFadeTime + timeFade >= now && timeFade + now > cg.waypointFadeTime)
        {
            float f = 1.0f - (float)(now - cg.waypointFadeTime) / (float)timeFade;
            timeFrac = f <= 0.0f ? 0.0f : f >= 1.0f ? 1.0f : f;
        }
        float frac = distFrac < timeFrac ? timeFrac : distFrac;
        color.W = ((he.color >> 24) & 0xff) * 0.003921568859368563f * frac;
    }

    // ===== server 00444bc0: GetScaleForDistance(worldPos) =====
    float GetScaleForDistance(LuiCodCgame cg, Vector3 worldPos)
    {
        float dx = worldPos.X - cg.refdefVieworg[0];
        float dy = worldPos.Y - cg.refdefVieworg[1];
        float dz = worldPos.Z - cg.refdefVieworg[2];
        float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        float minDist = DvarFloat("waypointDistScaleRangeMin"u8);
        float maxDist = DvarFloat("waypointDistScaleRangeMax"u8);
        float smallest = DvarFloat("waypointDistScaleSmallest"u8);
        if (dist <= minDist)
            return 1.0f;
        if (dist >= maxDist)
            return smallest;
        float range = maxDist - minDist;
        if (range <= 0.0f)
            range = 1.0f;
        float t = (dist - minDist) / range;
        return t * smallest + (1.0f - t);
    }

    // ===== server 004cfe10 / 008ade30: CL_DrawStretchPicPhysicalRotateXYInternal -> RB_StretchPicRotateXYCmd =====
    void CL_DrawStretchPicPhysicalRotateXY(float x, float y, float w, float h, float s0, float t0, float s1, float t1,
        float angleDeg, Vector4 color, uint material)
    {
        if (color.W == 0.0f)
            return;
        float halfW = w * 0.5f, halfH = h * 0.5f;
        float centerX = x + halfW, centerY = y + halfH;
        float radians = angleDeg * 0.0174532924f;
        float sinA = MathF.Sin(radians), cosA = MathF.Cos(radians);
        float sinW = sinA * halfW, cosW = cosA * halfW;
        float negSinH = -(sinA * halfH), cosH = cosA * halfH;
        float leftX = centerX - cosW, topY = centerY - sinW;
        float rightX = centerX + cosW, bottomY = centerY + sinW;
        var batch = new QuadBatch();
        AddBackendQuad(batch, material,
            leftX - negSinH, topY - cosH,
            rightX - negSinH, bottomY - cosH,
            rightX + negSinH, bottomY + cosH,
            leftX + negSinH, topY + cosH,
            s0, t0, s1, t1,
            Lui.Lui.R_ConvertColorToBytes(color.X, color.Y, color.Z, color.W));
        batch.Flush();
    }

    // ===== t6mp 007a5540: DrawHudElemClock(localClientNum, elem, cghe) (server 00443840) =====
    // The face is the material of configstring 0x82a + materialIndex (a name of at most 57 characters), the needle the
    // material "<name>needle". The time is elem.time - timeNow for a clock that counts down (type 13) and timeNow - elem.time
    // for one that counts up (14), never negative; without a duration the needle turns once a minute (0.006 degrees per ms),
    // else once per duration. Both are drawn bottom aligned at the material size, the needle rotated about its centre.
    internal void DrawHudElemClock(int localClientNum, LuiCodHudElem he, LuiCodCgHudElem cghe)
    {
        int index = he.materialIndex;
        if ((uint)(index - 1) > 0xfe)
            return;
        ReadOnlySpan<byte> name = engine_.gameState.Get(0x82a + index);
        if (name.Length == 0 || name[0] == 0 || name.Length > 0x39)
            return;
        uint face = Lui.Lui.LUI_Material_RegisterHandle_desc(name);
        byte[] needleName = new byte[name.Length + 6];
        name.CopyTo(needleName);
        "needle"u8.CopyTo(needleName.AsSpan(name.Length));
        uint needle = Lui.Lui.LUI_Material_RegisterHandle_desc(needleName);
        int time = he.type == 13 ? unchecked(he.time - cghe.timeNow) : unchecked(cghe.timeNow - he.time);
        if (time < 0)
            time = 0;
        float turn = he.duration == 0 ? (float)time * 0.006000000052154064f : (float)time * 360.0f / (float)he.duration;
        turn = turn * 0.002777777845039964f;
        float angle = (turn - MathF.Floor(turn)) * 360.0f;
        if (0.0f <= angle - 360.0f)
            angle = angle - 360.0f;
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        float width = HudElemMaterialWidth(p, he, cghe);
        float height = HudElemMaterialHeight(p, he, cghe);
        float y = OffsetHudElemY(he, cghe, -(cghe.height - height));
        UI_DrawStretchPic(cghe.x, y, width, height, 0.0f, 0.0f, 1.0f, 1.0f, cghe.color, face);
        CG_DrawRotatedPicPhysicalW(p, cghe.x, y, width, height, angle, cghe.color, needle);
    }

    // ===== CG_DrawRotatedPicPhysicalW(scrPlace, x, y, w, width, height, angle, color, material) (server 00431a70) =====
    // The picture rotated by angle degrees about its centre: the half extents are taken in virtual units (divided by
    // cg_hudSplitscreenScale, times scaleRealToVirtual), rotated (x87 fsincos of the float angle in radians), and each
    // corner brought back to real units. One R_AddCmdDrawQuadPicW quad (server 008a39d0), texture (0, 0)..(1, 1).
    internal void CG_DrawRotatedPicPhysicalW(LuiCodScreenPlacement p, float x, float y, float width, float height, float angle,
        Vector4 color, uint material)
    {
        float radians = angle * 0.01745329238474369f;
        float cos = (float)Math.Cos((double)radians);
        float sin = (float)Math.Sin((double)radians);
        float inverse = 1.0f / cg_hudSplitscreenScale;
        float halfHeight = height * 0.5f * inverse * p.scaleRealToVirtual.Y;
        float halfWidth = width * 0.5f * inverse * p.scaleRealToVirtual.X;
        float centreY = inverse * y * p.scaleRealToVirtual.Y + halfHeight;
        float heightCos = halfHeight * cos;
        float heightSin = halfHeight * sin;
        float centreX = inverse * x * p.scaleRealToVirtual.X + halfWidth;
        float widthCos = halfWidth * cos;
        float widthSin = halfWidth * sin;
        float left = centreX - widthCos * 1.0f;
        float lower = widthSin + centreY;
        float upper = centreY - widthSin * 1.0f;
        float negHeightCos = heightCos * -1.0f;
        float right = widthCos + centreX;
        float toRealX = p.scaleVirtualToReal.X, toRealY = p.scaleVirtualToReal.Y;
        float x0 = (left - heightSin * -1.0f) * cg_hudSplitscreenScale * toRealX;
        float y0 = (negHeightCos + upper) * cg_hudSplitscreenScale * toRealY;
        float x1 = (right - heightSin * -1.0f) * cg_hudSplitscreenScale * toRealX;
        float y1 = (lower + negHeightCos) * cg_hudSplitscreenScale * toRealY;
        float x2 = (right - heightSin) * cg_hudSplitscreenScale * toRealX;
        float y2 = (heightCos + lower) * cg_hudSplitscreenScale * toRealY;
        float y3 = (heightCos + upper) * cg_hudSplitscreenScale * toRealY;
        float x3 = (left - heightSin) * cg_hudSplitscreenScale * toRealX;
        var batch = new QuadBatch();
        AddBackendQuad(batch, material, x0, y0, x1, y1, x2, y2, x3, y3, 0.0f, 0.0f, 1.0f, 1.0f,
            Lui.Lui.R_ConvertColorToBytes(color.X, color.Y, color.Z, color.W));
        batch.Flush();
    }
}
