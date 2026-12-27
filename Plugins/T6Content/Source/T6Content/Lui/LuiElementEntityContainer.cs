using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The LUI entity container (UIElement methods 70..73 of t6mp 00c8dba0): an element that sits on a world position (an
// entity's pose origin plus an offset) projected into LUI root space, optionally scaled by distance, clamped to the
// screen edges with the entity_container_clamped / _unclamped events, and faded while aiming down the sights. The
// world-space objective markers of the MP gametypes (ctf / dom) and the waypoints are such containers.
//
// Transcribed from the t6mp disassembly (capstone), every routine whole:
//   00581b90 setupEntityContainer            005d60d0 setEntityContainerClamp (bit 2 of +0xba)
//   006c47c0 setEntityContainerFadeWhenTargeted (bit 3)   005d5420 setEntityContainerStopUpdating (bit 4)
//   0098d5f0 LUIElement_EntityContainerLayout (the layout callback), 0098d210 its placement of one animation state,
//   0098d0d0 the stop-updating alpha refresh, 0098cfe0 the ADS target fade, 0098cb90 / 0098cb20 the waypoint fade
//   clock, 0098cc00 the LUI edge clamp, 0058ad80 WorldPosToLUIPos.
// setEntityContainerScale / ScaleClamp (entries 74 / 75) share the bodies of setTileHorizontally / setTileVertically
// (005fbc30 / 00590f20, LuiElementFrontendExtra.cs): bits 0 / 1 of the same word.
// t6zm twins, byte-identical modulo addresses (capstone diff): 005b99c0 setup, 005e7b30 / 005ddd20 / 00701170 setters,
// 0098a4c0 layout, 0098a0e0 placement, 00989fa0 alpha refresh, 00989eb0 target fade, 00989a60 / 007a3f90 fade clock,
// 00989ad0 edge clamp, 00670990 WorldPosToLUIPos.
//
// The BlackOps2 reconstruction (lui_element_hud.cpp) was a map only; it agrees with t6mp except that it names the
// CG_GetEntity guard a "dedicated build" test: t6mp reads Dvar_GetInt(dedicated) (02562bc0, 00441060).
//
// Element fields the container uses (t6mp offsets): +0xb8 int16 entity number (negative: no entity), +0xba the option
// word (bit 0 scale, 1 scale clamp, 2 edge clamp, 3 fade when targeted, 4 stop updating, 5 currently clamped),
// +0x120 / +0x124 / +0x128 the world offset (the text rectangle's storage; a container has no text).
// ============================================================================
internal static partial class Lui
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupEntityContainer = 0x00581b90;                 // entry 70
    public const uint T6_LUI_LuaCall_LUIElement_SetEntityContainerClamp = 0x005d60d0;              // entry 71
    public const uint T6_LUI_LuaCall_LUIElement_SetEntityContainerFadeWhenTargeted = 0x006c47c0;   // entry 72
    public const uint T6_LUI_LuaCall_LUIElement_SetEntityContainerStopUpdating = 0x005d5420;       // entry 73
    public const uint T6_LUIElement_EntityContainerLayout = 0x0098d5f0;

    const int EntityContainerEntNum = 0xb8;
    const int EntityContainerOptions = 0xba;
    const int EntityContainerOffset = 0x120;

    // 01050a48: a .data float 0.3 (0x3e99999a) whose only reference in the image is the read at 0098d1c1.
    const float EntityContainerTargetedAlpha = 0.3f;

    static int entityContainerNativesRegistered_;

    /// <summary>Registers the entity container methods and its layout callback at their t6mp addresses. Idempotent.</summary>
    public static void LUI_RegisterEntityContainerNatives()
    {
        if (Interlocked.Exchange(ref entityContainerNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupEntityContainer, LUI_LuaCall_LUIElement_SetupEntityContainer,
            nameof(LUI_LuaCall_LUIElement_SetupEntityContainer));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetEntityContainerClamp, LUI_LuaCall_LUIElement_SetEntityContainerClamp,
            nameof(LUI_LuaCall_LUIElement_SetEntityContainerClamp));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetEntityContainerFadeWhenTargeted,
            LUI_LuaCall_LUIElement_SetEntityContainerFadeWhenTargeted, nameof(LUI_LuaCall_LUIElement_SetEntityContainerFadeWhenTargeted));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetEntityContainerStopUpdating,
            LUI_LuaCall_LUIElement_SetEntityContainerStopUpdating, nameof(LUI_LuaCall_LUIElement_SetEntityContainerStopUpdating));
        LUI_RegisterLayoutCallback(T6_LUIElement_EntityContainerLayout, LUIElement_EntityContainerLayout,
            nameof(LUIElement_EntityContainerLayout));
        // The edge pointer the gametype HUDs put on a clamped container (LuiElementEdgePointer.cs).
        LUI_RegisterEdgePointerNatives();
    }

    // =========================================================================================================
    // The methods
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00581b90: setupEntityContainer. Layout 0098d5f0 (+0xdc); argument 2 through tonumber (00438890) and __ftol2_sse
    // (00a74ee0) into the int16 +0xb8 (0 when absent); only with exactly five arguments ((top - base) & ~7 == 0x28),
    // arguments 3..5 (0.0 when absent) into the offset +0x120 / +0x124 / +0x128. No render callback. Returns 0.
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetupEntityContainer(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_EntityContainerLayout);
        uint arg = LUI_ArgObj(L, 2);
        SetU16(e, EntityContainerEntNum, arg != 0 ? unchecked((ushort)hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg)))) : (ushort)0);
        if (((L_top(L) - L_stackBase(L)) & ~7u) == 5u * HL.HksObject.Size)
        {
            SetF(e, EntityContainerOffset, LUI_ArgNumber(L, 3));
            SetF(e, EntityContainerOffset + 4, LUI_ArgNumber(L, 4));
            SetF(e, EntityContainerOffset + 8, LUI_ArgNumber(L, 5));
        }
        return 0;
    }

    // The setters' one shape (005d60d0 / 006c47c0 / 005d5420): the bit set when argument 2 is present and truthy (not nil,
    // not false), else cleared; no argument checks. Returns 0.
    static int LUIX_SetEntityContainerOption(uint L, ushort bit)
    {
        uint e = LUI_ToElement(L, 1);
        ushort options = U16(e, EntityContainerOptions);
        SetU16(e, EntityContainerOptions, LUI_ObjTruthy(LUI_ArgObj(L, 2)) ? (ushort)(options | bit) : (ushort)(options & ~bit));
        return 0;
    }

    // t6mp 005d60d0: setEntityContainerClamp (bit 2: `or word 4` / `and word 0xfffb`).
    public static int LUI_LuaCall_LUIElement_SetEntityContainerClamp(uint L) => LUIX_SetEntityContainerOption(L, 4);

    // t6mp 006c47c0: setEntityContainerFadeWhenTargeted (bit 3).
    public static int LUI_LuaCall_LUIElement_SetEntityContainerFadeWhenTargeted(uint L) => LUIX_SetEntityContainerOption(L, 8);

    // t6mp 005d5420: setEntityContainerStopUpdating (bit 4).
    public static int LUI_LuaCall_LUIElement_SetEntityContainerStopUpdating(uint L) => LUIX_SetEntityContainerOption(L, 0x10);

    // =========================================================================================================
    // The cgame reads
    // =========================================================================================================

    static LuiCodCgame EntityContainerCg(uint address) =>
        LuiCodEngine.Current.cgArray ?? throw new HksTrapException(address, "the entity container reads cgArray (0113f18c), which is NULL");

    static LuiCodCgs EntityContainerCgs(uint address) =>
        LuiCodEngine.Current.cgsArray ?? throw new HksTrapException(address, "the entity container reads cgsArray (0113f168), which is NULL");

    // cgs.viewAspect (+0x10), as CG_SetView (006112a4) leaves it.
    static float EntityContainerViewAspect(uint address)
    {
        var cgs = EntityContainerCgs(address);
        LuiCodEngine.Current.cgArray?.Read("cgs.viewAspect", "the entity container (0058ad80)");
        return cgs.viewAspect;
    }

    // ---------------------------------------------------------------------------------------------------------
    // The container's world position (inline in 0098d210 / 0098d0d0): with a non-negative entity number, CG_GetEntity
    // inlined (Dvar_GetInt(dedicated) != 0 -> Com_Error(ERR_DROP, 00c17ef8); &cg_entitiesArray[lcn][entNum], 01140878,
    // centity 0x380) and its pose.origin (+0x2c); else 0. Plus the offset +0x120.., SSE single adds.
    // ---------------------------------------------------------------------------------------------------------
    static void LUIX_EntityContainerWorldPos(int localClientNum, uint element, Span<float> pos, uint address)
    {
        float ox = 0.0f, oy = 0.0f, oz = 0.0f;
        short entNum = I16(element, EntityContainerEntNum);
        if (entNum >= 0)
        {
            if (Dvars.Dvar_GetInt(LuiDvar("dedicated"u8)) != 0)
                Com_Error(1, "You can't call this on the dedicated server, there is no local client!\n");
            if (entNum >= 0x3ff)
                throw new HksTrapException(address, $"the entity container's entity {entNum} is past the cgame's pose resolver (0..0x3fe)");
            var resolver = LuiCodEngine.Current.CgameEntityPose
                ?? throw new HksTrapException(address, "the entity container reads cg_entitiesArray (01140878): the host has no cgame entity world");
            var pose = resolver(entNum);
            ox = pose.Origin.X;
            oy = pose.Origin.Y;
            oz = pose.Origin.Z;
        }
        pos[0] = F(element, EntityContainerOffset) + ox;
        pos[1] = F(element, EntityContainerOffset + 4) + oy;
        pos[2] = F(element, EntityContainerOffset + 8) + oz;
    }

    // =========================================================================================================
    // t6mp 0058ad80: WorldPosToLUIPos(lcn, world, out). The LUI root width viewAspect * 720 (halved under
    // r_dualPlayActive, 03455aec); the refdef's view transform. In front of the view (fwd >= 0 or NaN): the projected
    // point, true. Behind it: (-side, -up), each pushed to at least 0.001 (00c5693c) in magnitude (both under it: y =
    // 1440, false at once), then multiplied by the width while |x| is under it, then by 720 while |y| is under it; false.
    // =========================================================================================================
    internal static bool LUI_WorldPosToLUIPos(int localClientNum, ReadOnlySpan<float> world, Span<float> outPos)
    {
        float width = EntityContainerViewAspect(0x0058ad8c) * 720.0f;
        if (Dvars.Dvar_GetBool(LuiDvar("r_dualPlayActive"u8)))
            width *= 0.5f;
        var cg = EntityContainerCg(0x0058adbe);
        cg.Read("cg.refdef", "WorldPosToLUIPos (0058ad80)");
        float[] org = cg.refdefVieworg;
        float[] axis = cg.refdefViewaxis;
        float dx = world[0] - org[0];
        float dy = world[1] - org[1];
        float dz = world[2] - org[2];
        float fwd = (axis[1] * dy + axis[0] * dx) + axis[2] * dz;
        float side = (axis[4] * dy + axis[3] * dx) + axis[5] * dz;
        float up = (axis[7] * dy + axis[6] * dx) + axis[8] * dz;
        if (0.0f > fwd)
        {
            const float epsilon = 0.001f;   // 0x3a83126f
            float x = -side, y = -up;
            outPos[0] = x;
            outPos[1] = y;
            if (epsilon > MathF.Abs(x))
            {
                if (epsilon > MathF.Abs(y))
                {
                    outPos[1] = 1440.0f;
                    return false;
                }
                outPos[0] = epsilon;
            }
            if (epsilon > MathF.Abs(y))
                outPos[1] = epsilon;
            if (width > MathF.Abs(outPos[0]))
            {
                float px = outPos[0], py = outPos[1];
                do
                {
                    px *= width;
                    py *= width;
                } while (width > MathF.Abs(px));
                outPos[1] = py;
                outPos[0] = px;
            }
            if (720.0f > MathF.Abs(outPos[1]))
            {
                float py = outPos[1];
                do
                {
                    outPos[0] *= 720.0f;
                    py *= 720.0f;
                } while (720.0f > MathF.Abs(py));
                outPos[1] = py;
            }
            return false;
        }
        float inv = 1.0f / fwd;
        outPos[0] = (1.0f - side / cg.refdefTanHalfFovX * inv) * (width * 0.5f);
        outPos[1] = (1.0f - up / cg.refdefTanHalfFovY * inv) * 360.0f;
        return true;
    }

    // =========================================================================================================
    // t6mp 0098cc00 (eax = lcn, esi = point; padLeft, padRight, padTop, padBottom, resultNormal, resultDist): the LUI
    // edge clamp. The 720-unit point in real pixels (realViewportSize.y * 1/720, 00c627f4) about the viewport centre,
    // pulled onto the tweakable rectangle less the pads (x first, then y), then onto the rounded corner when
    // waypointOffscreenRoundedCorners (010a38b4): radius = waypointOffscreenCornerRadius (010a38dc) * (scaleVirtualToReal
    // .y + .x) * 0.5 on the x87 stack, rounded to float once. Back to LUI units. Returns whether it moved; when it did,
    // the distance moved and the unit direction from the clamped point to the original one (a non-positive length,
    // `comiss -len, 0` not below, divides by 1). The placement is 004c7ef0's (scrPlaceView + UI context * 0x7c).
    // =========================================================================================================
    internal static bool LUIX_ClampScreenPosToEdges(int localClientNum, Span<float> point, float padLeft, float padRight,
                                                    float padTop, float padBottom, Span<float> resultNormal,
                                                    ref float resultDist)
    {
        float origX = point[0], origY = point[1];
        LuiCodScreenPlacement p = LuiCodEngine.Current.hudDraw.ScrPlace_GetView(localClientNum);
        float scale = p.realViewportSize.Y * 0.0013888889f;   // 0x3ab60b61
        point[0] *= scale;
        point[1] *= scale;
        float halfH = p.realViewportSize.Y * 0.5f;
        float halfW = p.realViewportSize.X * 0.5f;
        float leftEdge = (p.realTweakableMin.X + padLeft) - halfW;
        float bottomEdge = halfH - ((p.realViewportSize.Y - p.realTweakableMax.Y) + padBottom);
        float rightEdge = halfW - ((p.realViewportSize.X - p.realTweakableMax.X) + padRight);
        float topEdge = (p.realTweakableMin.Y + padTop) - halfH;
        point[0] -= halfW;
        point[1] -= halfH;
        bool clamped = false;
        float x = point[0];
        if (leftEdge > x)
        {
            float k = leftEdge / x;
            point[0] = x * k;
            point[1] *= k;
            clamped = true;
        }
        else if (x > rightEdge)
        {
            float k = rightEdge / x;
            point[0] = x * k;
            point[1] *= k;
            clamped = true;
        }
        float y = point[1];
        if (topEdge > y)
        {
            float k = topEdge / y;
            point[0] *= k;
            point[1] = y * k;
            clamped = true;
        }
        else if (y > bottomEdge)
        {
            float k = bottomEdge / y;
            point[0] *= k;
            point[1] = y * k;
            clamped = true;
        }
        if (Dvars.Dvar_GetBool(LuiDvar("waypointOffscreenRoundedCorners"u8)))
        {
            float radius = (float)((double)Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenCornerRadius"u8)) *
                                   ((double)p.scaleVirtualToReal.Y + (double)p.scaleVirtualToReal.X) * 0.5);
            bool negX = 0.0f > point[0];
            bool negY = 0.0f > point[1];
            float cx = negX ? radius + leftEdge : rightEdge - radius;
            float cy = negY ? radius + topEdge : bottomEdge - radius;
            float dx = point[0] - cx;
            float dy = point[1] - cy;
            float len = MathF.Sqrt(dy * dy + dx * dx);
            if (-len >= 0.0f)
                len = 1.0f;
            float inv = 1.0f / len;
            float nx = dx * inv;
            float ny = dy * inv;
            bool outX = negX ? 0.0f > nx : nx > 0.0f;
            bool outY = negY ? 0.0f > ny : ny > 0.0f;
            if (outX && outY && MathF.Sqrt(dy * dy + dx * dx) > radius)
            {
                point[0] = nx * radius + cx;
                point[1] = ny * radius + cy;
                clamped = true;
            }
        }
        point[0] += halfW;
        point[1] += halfH;
        float unscale = 1.0f / scale;
        point[0] *= unscale;
        point[1] = unscale * point[1];
        if (clamped)
        {
            float ddx = origX - point[0];
            float ddy = origY - point[1];
            resultDist = MathF.Sqrt(ddy * ddy + ddx * ddx);
            float nx = origX - point[0];
            float ny = origY - point[1];
            resultNormal[1] = ny;
            float len = MathF.Sqrt(nx * nx + ny * ny);
            if (-len >= 0.0f)
                len = 1.0f;
            float inv = 1.0f / len;
            resultNormal[0] = nx * inv;
            resultNormal[1] = inv * resultNormal[1];
        }
        return clamped;
    }

    // =========================================================================================================
    // t6mp 0098cb20 (eax = now; cg): the waypoint time fade. waypointTimeFade (010a38bc, Dvar_GetInt) <= 0: 0. Else f = 1 -
    // (float)(now - cg.waypointFadeTime) / (float)fadeMs; 1 when f - 1 >= 0; 0 when -f >= 0; else f (NaN passes).
    // =========================================================================================================
    static float LUIX_WaypointTimeFade(int now, LuiCodCgame cg)
    {
        int fadeMs = Dvars.Dvar_GetInt(LuiDvar("waypointTimeFade"u8));
        if (fadeMs <= 0)
            return 0.0f;
        float f = 1.0f - (float)(now - cg.waypointFadeTime) / (float)fadeMs;
        float result = 1.0f;
        if (!(f - 1.0f >= 0.0f))
            result = f;
        if (-f >= 0.0f)
            return 0.0f;
        return result;
    }

    // =========================================================================================================
    // t6mp 0098cb90(alpha): starts the waypoint fade clock (cg.waypointFadeTime +0x69884 = cg.time when 0); the time fade
    // while now <= start + fadeMs and start < fadeMs + now, else 0; returns it when it is above alpha (`comiss; ja`),
    // else alpha.
    // =========================================================================================================
    static float LUIX_WaypointFadeAlpha(float alpha)
    {
        var cg = EntityContainerCg(0x0098cb96);
        float fade = 0.0f;
        int now = cg.time;
        if (cg.waypointFadeTime == 0)
            cg.waypointFadeTime = now;
        int fadeMs = Dvars.Dvar_GetInt(LuiDvar("waypointTimeFade"u8));
        int start = cg.waypointFadeTime;
        if (now <= start + fadeMs && start < fadeMs + now)
            fade = LUIX_WaypointTimeFade(now, cg);
        return fade > alpha ? fade : alpha;
    }

    // =========================================================================================================
    // t6mp 0098cfe0 (eax = lcn, esi = element; screen): the ADS target fade. Not aiming (1 > predictedPlayerState
    // .fWeaponPosFrac, CG_GetPredictedPlayerState 005b5f30 ignores lcn): cg.waypointFadeTime = 0, 1. A radius
    // waypointDistFade (010a38e8) with 0 >= radius (fcomip: NaN goes on): 1. Else the squared distance of the element's
    // own centre (its left / top / right / bottom, not the state's) offset by the screen point from the root centre
    // (viewAspect * 720 * 0.5, 360): above radius^2: 1; else 0098cb90(distSq / radiusSq).
    // =========================================================================================================
    static float LUIX_WaypointTargetFade(int localClientNum, uint element, ReadOnlySpan<float> screen)
    {
        var cg = EntityContainerCg(0x0098cfe7);
        cg.Read("predictedPlayerState.fWeaponPosFrac", "the entity container's target fade (0098cfe0)");
        if (1.0f > cg.predictedPlayerState.fWeaponPosFrac)
        {
            cg.waypointFadeTime = 0;
            return 1.0f;
        }
        float radius = Dvars.Dvar_GetFloat(LuiDvar("waypointDistFade"u8));
        if (0.0f >= radius)
            return 1.0f;
        float dx = EntityContainerViewAspect(0x0098d054) * 720.0f * 0.5f -
                   ((F(element, HL.LUIElement.right) + F(element, HL.LUIElement.left)) * 0.5f + screen[0]);
        float dy = 360.0f - ((F(element, HL.LUIElement.bottom) + F(element, HL.LUIElement.top)) * 0.5f + screen[1]);
        float distSq = dy * dy + dx * dx;
        float radiusSq = radius * radius;
        if (distSq > radiusSq)
            return 1.0f;
        return LUIX_WaypointFadeAlpha(distSq / radiusSq);
    }

    // =========================================================================================================
    // t6mp 0098d210 (edi = element; lcn, state, L): places one animation state about the projected world position.
    //   scale: 1, or with bit 0 (1000 / |pos - vieworg|) * (45 / refdef.fov_x), back to 1 with bit 1 when 1 - scale >= 0;
    //   bit 2 and not r_dualPlayActive: the edge clamp with pads from the waypointOffscreen* dvars (PointerHeight 010a3424,
    //     PointerDistance 010a38fc, PadLeft 010a38f8, PadRight 010a38d8, PadTop 010a3428, PadBottom 010a38c0), each * 1.5;
    //     the pointer terms are rounded to float, each pad's sum is one x87 expression rounded to float once. Clamped
    //     (and dist > 0): on the edge into the clamped state the event entity_container_clamped (00bf80a0), bit 5 set.
    //     Not clamped: with bit 3 the target fade into the alpha; on the edge out, entity_container_unclamped
    //     (00bec344), bit 5 cleared.
    //   state global rectangle = rectangle * scale + screen; state alpha; element flags &= ~LAYOUT_CACHED.
    // =========================================================================================================
    internal static void LUIElement_EntityContainerLayout_Internal(int localClientNum, uint element, uint state, uint L)
    {
        var cg = EntityContainerCg(0x0098d22c);
        float alpha = 1.0f;
        Span<float> pos = stackalloc float[3];
        Span<float> screen = stackalloc float[2];
        LUIX_EntityContainerWorldPos(localClientNum, element, pos, 0x0098d261);
        LUI_WorldPosToLUIPos(localClientNum, pos, screen);
        ushort options = U16(element, EntityContainerOptions);
        float scale = 1.0f;
        if ((options & 1) != 0)
        {
            cg.Read("cg.refdef", "the entity container's distance scale (0098d2fd)");
            float dx = pos[0] - cg.refdefVieworg[0];
            float dy = pos[1] - cg.refdefVieworg[1];
            float dz = pos[2] - cg.refdefVieworg[2];
            scale = 1000.0f / MathF.Sqrt((dy * dy + dx * dx) + dz * dz) * (45.0f / cg.refdefFovX);
            if ((options & 2) != 0 && 1.0f - scale >= 0.0f)
                scale = 1.0f;
        }
        if ((options & 4) != 0 && !Dvars.Dvar_GetBool(LuiDvar("r_dualPlayActive"u8)))
        {
            float pointerHeight = Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenPointerHeight"u8)) * 1.5f;
            float pointerDistance = Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenPointerDistance"u8)) * 1.5f;
            float left = F(state, HL.LUIAnimationState.left), top = F(state, HL.LUIAnimationState.top);
            float right = F(state, HL.LUIAnimationState.right), bottom = F(state, HL.LUIAnimationState.bottom);
            float offsetX = (pointerDistance - (right - left) * 0.5f) + pointerHeight * 0.5f;
            float offsetY = (pointerDistance - (bottom - top) * 0.5f) + pointerHeight * 0.5f;
            float padLeft = (float)((double)Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenPadLeft"u8)) * 1.5 + offsetX - left);
            float padRight = (float)((double)Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenPadRight"u8)) * 1.5 + offsetX + right);
            float padTop = (float)((double)Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenPadTop"u8)) * 1.5 + offsetY - top);
            float padBottom = (float)((double)Dvars.Dvar_GetFloat(LuiDvar("waypointOffscreenPadBottom"u8)) * 1.5 + offsetY + bottom);
            Span<float> normal = stackalloc float[2];
            float dist = 0.0f;
            bool clamped = LUIX_ClampScreenPosToEdges(localClientNum, screen, padLeft, padRight, padTop, padBottom, normal, ref dist) &&
                           dist > 0.0f;
            ushort current = U16(element, EntityContainerOptions);
            bool wasClamped = ((current >> 5) & 1) != 0;
            if (clamped)
            {
                if (!wasClamped)
                {
                    if (LUI_BeginEventWithElement(element, "entity_container_clamped"u8, L))
                        LUI_EndEventWithElement(L);
                    SetU16(element, EntityContainerOptions, (ushort)(U16(element, EntityContainerOptions) | 0x20));
                }
            }
            else
            {
                if ((current & 8) != 0)
                    alpha = LUIX_WaypointTargetFade(localClientNum, element, screen);
                if (wasClamped)
                {
                    if (LUI_BeginEventWithElement(element, "entity_container_unclamped"u8, L))
                        LUI_EndEventWithElement(L);
                    SetU16(element, EntityContainerOptions, (ushort)(U16(element, EntityContainerOptions) & 0xffdf));
                }
            }
        }
        SetF(state, HL.LUIAnimationState.globalLeft, F(state, HL.LUIAnimationState.left) * scale + screen[0]);
        SetF(state, HL.LUIAnimationState.globalRight, F(state, HL.LUIAnimationState.right) * scale + screen[0]);
        SetF(state, HL.LUIAnimationState.globalTop, F(state, HL.LUIAnimationState.top) * scale + screen[1]);
        SetF(state, HL.LUIAnimationState.globalBottom, F(state, HL.LUIAnimationState.bottom) * scale + screen[1]);
        SetF(state, HL.LUIAnimationState.alpha, alpha);
        SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
    }

    // =========================================================================================================
    // t6mp 0098d0d0 (esi = element; lcn, state): the stop-updating refresh without an animation to hold. Projects the
    // position (the result is unused), then the state alpha: with bit 3 and fWeaponPosFrac > 0, 0098cb90(1 - (1 - 0.3) *
    // fWeaponPosFrac); else 1. Element flags &= ~LAYOUT_CACHED.
    // =========================================================================================================
    internal static void LUIElement_EntityContainerHoldAlpha(int localClientNum, uint element, uint state)
    {
        Span<float> pos = stackalloc float[3];
        Span<float> screen = stackalloc float[2];
        LUIX_EntityContainerWorldPos(localClientNum, element, pos, 0x0098d11a);
        LUI_WorldPosToLUIPos(localClientNum, pos, screen);
        if ((U16(element, EntityContainerOptions) & 8) != 0)
        {
            var cg = EntityContainerCg(0x0098d199);
            cg.Read("predictedPlayerState.fWeaponPosFrac", "the entity container's held alpha (0098d0d0)");
            float ads = cg.predictedPlayerState.fWeaponPosFrac;
            if (ads > 0.0f)
            {
                SetF(state, HL.LUIAnimationState.alpha, LUIX_WaypointFadeAlpha(1.0f - (1.0f - EntityContainerTargetedAlpha) * ads));
                SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
                return;
            }
        }
        SetF(state, HL.LUIAnimationState.alpha, 1.0f);
        SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
    }

    // =========================================================================================================
    // t6mp 0098d5f0: LUIElement_EntityContainerLayout. LUIElement_UpdateLayout (005b9360, result unused); then with bit 4
    // (stop updating) the animation's start state (prevAnimationState +0xe8) is placed, else its target state
    // (currentAnimationState +0xec); a placed state is followed by LUIElement_CalculateCurrentAnimationState (00573230)
    // and LUIElement_SetDimensions (00527320). Without that state: stop updating refreshes the element's alpha (0098d0d0),
    // otherwise the element itself is placed (0098d210). Last, the children (LUIElement_Layout 004ce840 on +0xd4).
    // =========================================================================================================
    public static void LUIElement_EntityContainerLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                        int realDeltaMs, uint L)
    {
        LUIElement_UpdateLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        if ((U16(element, EntityContainerOptions) & 0x10) != 0)
        {
            uint held = PrevState(element);
            if (held != 0)
            {
                LUIElement_EntityContainerLayout_Internal(localClientNum, element, held, L);
                LUIElement_CalculateCurrentAnimationState(element, gameDeltaMs, realDeltaMs, L);
                LUIElement_SetDimensions(localClientNum, element, root, L);
            }
            else
            {
                LUIElement_EntityContainerHoldAlpha(localClientNum, element, element);
            }
        }
        else
        {
            uint target = CurState(element);
            if (target != 0)
            {
                LUIElement_EntityContainerLayout_Internal(localClientNum, element, target, L);
                LUIElement_CalculateCurrentAnimationState(element, gameDeltaMs, realDeltaMs, L);
                LUIElement_SetDimensions(localClientNum, element, root, L);
            }
            else
            {
                LUIElement_EntityContainerLayout_Internal(localClientNum, element, element, L);
            }
        }
        LUIElement_Layout(localClientNum, FirstChild(element), root, gameDeltaMs, realDeltaMs, L);
    }
}
