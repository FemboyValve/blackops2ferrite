using System.Numerics;
using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// Four owner draws of the legacy HUD menus, each from its t6mp body (the dedicated server image carries the same
// functions with symbols; where the two differ the client is what is ported and the difference is named):
//
//   330  CG_DrawPlayerDirectionalHitIndicator   t6mp 007ad3c0  (server 0045d190)   CG_OwnerDraw     case 006c5895
//   113  CG_DrawInvalidCmdHint                  t6mp 007afa50  (server 0045fc00)   CG_OwnerDrawText case 005c3d8a
//    80  CG_DrawMantleHint                      t6mp 007af5d0  (server 0045f5f0)   CG_OwnerDrawText case 005c38ad
//    90  CG_DrawCenterString                    t6mp 005953a0  (server 004294c0)   CG_OwnerDrawText case 005c3dbe
//
// and the cgame state they read:
//
//   t6mp 007a3740  CG_DirectionalHitIndicator (EV 0x78; server 0043bed0)    cg.directionalHitIndicator (+0x696d0, 4 x 0x10)
//   t6mp 00521190  the hit indicators later than a time are cleared (the cgame time-jump reset 00405e50 calls it)
//   t6mp 007a3f30  CG_SetInvalidCmdHint (server 0043caf0)                    cg.invalidCmdHintType (+0x6961c), Time (+0x69620)
//   t6mp 007a3f50  CG_SetInvalidStanceHint (server 0043cb10)
//   t6mp 0040a5c0  CG_FadeColor
//   t6mp 005d6840  CL_DrawStretchPicRotatedST -> 007101d0 R_AddCmdDrawStretchPicRotateST -> 00741270 RB_StretchPicRotateSTCmd
//   t6mp 005d9310  vectoyaw
//
// s_centerPrint (t6mp 0109bc88, 0x408 per local client: time, text[0x400], priority): the client image holds no writer
// of a non-zero time (CG_CenterPrint is not linked into t6mp; the only store is the reset 004d3fc0), so the centre
// string never draws in multiplayer. The draw is ported whole all the same.
// ============================================================================
internal sealed partial class LuiCodCgame
{
    /// <summary>viewDirectionalHitIndicator_t (0x10): the server time of the hit and the attacker's origin (z cleared).</summary>
    internal struct DirectionalHitIndicator
    {
        public int time;
        public Vector3 entOrigin;
    }

    /// <summary>cg.directionalHitIndicator (+0x696d0).</summary>
    public readonly DirectionalHitIndicator[] directionalHitIndicator = new DirectionalHitIndicator[4];

    /// <summary>cg.invalidCmdHintType (+0x6961c) and invalidCmdHintTime (+0x69620).</summary>
    public int invalidCmdHintType, invalidCmdHintTime;

    /// <summary>cg.refdef.viewaxis (+0x4d8d4, three rows): AnglesToAxis of the frame's refdefViewAngles (the view owner
    /// publishes it with the view).</summary>
    public readonly float[] refdefViewaxis = [1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f];

    // ===== t6mp 007a3f30: CG_SetInvalidCmdHint(cg, hintType) =====
    internal void CG_SetInvalidCmdHint(int hintType)
    {
        if (invalidCmdHintType == hintType)
            return;
        invalidCmdHintType = hintType;
        invalidCmdHintTime = time;
    }

    // ===== t6mp 007a3f50: CG_SetInvalidStanceHint(cg, type) =====
    // The stand / crouch / prone hint (1, 2, 3) is the blocked-stance hint 6 / 7 / 8; anything else changes nothing.
    internal void CG_SetInvalidStanceHint(int type)
    {
        if (type is 1 or 2 or 3)
            CG_SetInvalidCmdHint(type + 5);
    }

    // ===== t6mp 00521190: (localClientNum, time) =====
    internal void ClearDirectionalHitIndicatorsAfter(int time)
    {
        for (int i = 0; i < directionalHitIndicator.Length; ++i)
            if (directionalHitIndicator[i].time > time)
                directionalHitIndicator[i].time = 0;
    }

    // ===== t6mp 007a3740: CG_DirectionalHitIndicator(localClientNum, ent) =====
    // The event's 64-bit parameter (entityState +0xc4 / +0xc8) is a mask of client numbers; each client in it takes the
    // slot with the oldest time (the retail compare chain: 1 when it is older than 0, then 2, then 3 against the pick so
    // far) and writes the snapshot's server time and that client's centity pose origin with z = 0. The centity is read
    // whether or not it is in the snapshot.
    internal void CG_DirectionalHitIndicator(uint eventParmLow, uint eventParmHigh)
    {
        ulong mask = (ulong)eventParmHigh << 32 | eventParmLow;
        for (int client = 0; client < 18; ++client, mask >>= 1)
        {
            if (mask == 0)
                return;
            if ((mask & 1) == 0)
                continue;
            int slot = directionalHitIndicator[1].time < directionalHitIndicator[0].time ? 1 : 0;
            if (directionalHitIndicator[2].time < directionalHitIndicator[slot].time)
                slot = 2;
            if (directionalHitIndicator[3].time < directionalHitIndicator[slot].time)
                slot = 3;
            LuiCodSnapshot current = snap ?? throw new HksTrapException(0x007a37f9, "CG_DirectionalHitIndicator: cg.snap is NULL");
            Vector3 origin = clientEntities[client].poseOrigin;
            directionalHitIndicator[slot].time = current.serverTime;
            directionalHitIndicator[slot].entOrigin = new(origin.X, origin.Y, 0.0f);
        }
    }
}

internal sealed partial class LuiCodHudDraw
{
    /// <summary>s_centerPrint[0] (t6mp 0109bc88): time (+0), text (+4, 0x400 bytes), priority (+0x404).</summary>
    internal int centerPrintTime, centerPrintPriority;
    internal byte[] centerPrintText = [];

    uint mantleHintMaterial_;

    /// <summary>cgMedia.mantleHint (t6mp 0113f630): CG_RegisterGraphics registers "hint_mantle" (007a9c73).</summary>
    uint MantleHintMaterial => mantleHintMaterial_ != 0 ? mantleHintMaterial_ :
        mantleHintMaterial_ = Lui.Lui.LUI_Material_RegisterHandle_desc("hint_mantle"u8);

    // ===== t6mp 006e2cc0: a demo is playing with its camera in mode 2 =====
    bool DemoThirdPersonCamera() =>
        engine_.demoPlaying && engine_.demoCameraInitialized != 0 && engine_.demoCameraMode == 2;

    // ===== t6mp 005d9310: vectoyaw(vec) =====
    // 0 for a vector with x == y == 0; else (float)atan2((double)y, (double)x) * 180 * (1 / pi), plus 360 when negative.
    static float VecToYaw(float x, float y)
    {
        if (y == 0.0f && x == 0.0f)
            return 0.0f;
        float yaw = (float)Math.Atan2((double)y, (double)x) * 180.0f * 0.31830987334251404f;
        return yaw >= 0.0f ? 0.0f + yaw : 360.0f + yaw;
    }

    // The SSE floor idiom t6mp inlines (andps / cmpltss / addss / subss / cmpnless).
    static float SseFloor(float x)
    {
        uint bits = BitConverter.SingleToUInt32Bits(x);
        float sign = BitConverter.UInt32BitsToSingle(bits & 0x80000000u);
        float magnitude = BitConverter.UInt32BitsToSingle(bits & 0x7fffffffu);
        float t = magnitude < 8388608.0f
            ? BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(8388608.0f) | (bits & 0x80000000u))
            : sign;
        float r = x + t - t;
        if (!(r - x <= sign))
            r -= 1.0f;
        return r;
    }

    // ===== t6mp 0062c920: AngleNormalize360 =====
    static float AngleNormalize360(float angle)
    {
        float x = angle * 0.0027777778450399637f;
        float r = (x - SseFloor(x)) * 360.0f;
        float wrapped = r - 360.0f;
        return wrapped >= 0.0f ? wrapped : r;
    }

    // ===== t6mp 00741270: RB_StretchPicRotateSTCmd (server 008ae630) =====
    // The rectangle is not rotated: its texture coordinates are, about (centerS, centerT) with radius radiusST.
    static void RB_StretchPicRotateST(QuadBatch batch, uint material, float x, float y, float w, float h, float centerS, float centerT,
        float radiusST, float scaleFinalS, float scaleFinalT, uint color, float rotation)
    {
        float radians = rotation * 0.0174532924f;
        float sin = (float)Math.Sin((double)radians);
        float cos = (float)Math.Cos((double)radians);
        float radiusCos = radiusST * cos;
        float radiusSin = radiusST * sin;
        float tCos = scaleFinalT * radiusCos;
        float sCos = scaleFinalS * radiusCos;
        float tSin = scaleFinalT * radiusSin;
        float negSSin = -(radiusSin * scaleFinalS);
        float sA = centerS - sCos;
        float sB = centerS + sCos;
        float tA = centerT - tSin;
        float tB = centerT + tSin;
        // Backend vertices 0..3: (x, y), (x + w, y), (x + w, y + h), (x, y + h); the sink takes 0, 1, 3, 2.
        Span<float> xs = [x, x + w, x, x + w];
        Span<float> ys = [y, y, h + y, h + y];
        Span<float> ss = [sA - negSSin, sB - negSSin, sA + negSSin, sB + negSSin];
        Span<float> ts = [tA - tCos, tB - tCos, tA + tCos, tB + tCos];
        batch.Add(material, xs, ys, ss, ts, color);
    }

    // ===== t6mp 007101d0: R_AddCmdDrawStretchPicRotateST (server 008a21a0) =====
    internal void R_AddCmdDrawStretchPicRotateST(float x, float y, float w, float h, float centerS, float centerT, float radiusST,
        float scaleFinalS, float scaleFinalT, float angle, Vector4 color, uint material)
    {
        var batch = new QuadBatch();
        RB_StretchPicRotateST(batch, material, x, y, w, h, centerS, centerT, radiusST, scaleFinalS, scaleFinalT,
            Lui.Lui.R_ConvertColorToBytes(color.X, color.Y, color.Z, color.W), AngleNormalize360(angle));
        batch.Flush();
    }

    // ===== t6mp 005d6840: CL_DrawStretchPicRotatedST(scrPlace, x, y, w, h, horzAlign, vertAlign, centerS, centerT,
    //      radiusST, scaleFinalS, scaleFinalT, angle, color, material) =====
    internal void CL_DrawStretchPicRotatedST(LuiCodScreenPlacement p, float x, float y, float w, float h, int horzAlign, int vertAlign,
        float centerS, float centerT, float radiusST, float scaleFinalS, float scaleFinalT, float angle, Vector4 color, uint material)
    {
        if (color.W == 0.0f)
            return;
        LegacyUiDisplayContext.ScrPlace_ApplyRect(p, ref x, ref y, ref w, ref h, horzAlign, vertAlign);
        R_AddCmdDrawStretchPicRotateST(x, y, w, h, centerS, centerT, radiusST, scaleFinalS, scaleFinalT, angle, color, material);
    }

    // ===== t6mp 007ad3c0: CG_DrawPlayerDirectionalHitIndicator(lcn, rect, material, color) =====
    // Each indicator younger than a second: the angle between the view's yaw and the yaw towards the attacker turns the
    // material's texture inside the rectangle; the alpha falls from 1 to 0 over the second.
    internal void CG_DrawPlayerDirectionalHitIndicator(int localClientNum, Rect rect, uint material, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ad3c4, "CG_DrawPlayerDirectionalHitIndicator: cgArray is NULL");
        if (DemoThirdPersonCamera())
            return;
        float originX = cg.predictedPlayerState.origin[0], originY = cg.predictedPlayerState.origin[1];
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        for (int i = 0; i < 4; ++i)
        {
            ref LuiCodCgame.DirectionalHitIndicator hit = ref cg.directionalHitIndicator[i];
            if (hit.time == 0 || hit.time + 1000 <= cg.time)
                continue;
            float dx = hit.entOrigin.X - originX;
            float dy = hit.entOrigin.Y - originY;
            float dz = hit.entOrigin.Z;
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            if (-length >= 0.0f)
                length = 1.0f;
            float inverse = 1.0f / length;
            float yawToAttacker = VecToYaw(dx * inverse, dy * inverse);
            float forwardX = cg.refdefViewaxis[0], forwardY = cg.refdefViewaxis[1];
            float forwardLength = MathF.Sqrt(forwardY * forwardY + forwardX * forwardX);
            if (-forwardLength >= 0.0f)
                forwardLength = 1.0f;
            float forwardInverse = 1.0f / forwardLength;
            float viewYaw = VecToYaw(forwardX * forwardInverse, forwardY * forwardInverse);
            // x87: (viewYaw - yawToAttacker) * (1 / 360), stored as a float.
            float turn = (float)(((double)viewYaw - (double)yawToAttacker) * (double)0.0027777778450399637f);
            color.W = 1.0f - (float)(cg.time - hit.time) * 0.0010000000474974513f;
            float angle = -((turn - SseFloor(turn + 0.5f)) * 360.0f);
            CL_DrawStretchPicRotatedST(p, rect.X, rect.Y, rect.W, rect.H, rect.HorzAlign, rect.VertAlign, 0.5f, 0.5f, 0.5f, 1.0f, 1.0f,
                angle, color, material);
        }
    }

    // The x87 `fld half; fadd 2^-30; fistp` both hint draws centre their text with: to the nearest integer, ties to even.
    static float RoundHalfWidth(float half) => (float)(int)Math.Round((double)half + 9.313225746154785e-10, MidpointRounding.ToEven);

    // ===== t6mp 007afa50: CG_DrawInvalidCmdHint(lcn, rect, font, fontscale, color, textStyle) =====
    // The hint expires 1800 ms after it was set. Its alpha is a saw tooth over 600 ms. Types 4 and 10 have no text (10
    // is the lock-on hint event 0x7f sets); a turret that cannot be placed says nothing in zombies.
    internal void CG_DrawInvalidCmdHint(int localClientNum, Rect rect, uint font, float fontscale, Vector4 color, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007afa5e, "CG_DrawInvalidCmdHint: cgArray is NULL");
        if (cg.invalidCmdHintTime + 1800 < cg.time)
            cg.invalidCmdHintType = 0;
        byte[] text;
        switch (cg.invalidCmdHintType)
        {
            case 1: text = Translate("WEAPON_NO_AMMO"u8); break;
            case 2: text = Translate("WEAPON_NO_FRAG_GRENADE"u8); break;
            case 3: text = Translate("WEAPON_NO_SPECIAL_GRENADE"u8); break;
            case 5: text = Translate("WEAPON_NO_EQUIPMENT"u8); break;
            case 6: text = Translate("GAME_STAND_BLOCKED"u8); break;
            case 7: text = Translate("GAME_CROUCH_BLOCKED"u8); break;
            case 8:
            {
                // BG_WeaponBlocksProne (t6mp 005ae770) of predictedPlayerState.weapon.
                var memory = engine_.Assets!.Database.Memory;
                bool blocks = memory.U8(engine_.Weapons.BG_GetWeaponDef(cg.predictedPlayerState.weapon) + L.WeaponDef.blocksProne) != 0;
                text = Translate(blocks ? "CGAME_PRONE_BLOCKED_WEAPON"u8 : "CGAME_PRONE_BLOCKED"u8);
                break;
            }
            case 9: text = Translate("WEAPON_TARGET_TOO_CLOSE"u8); break;
            case 11: text = Translate("WEAPON_TARGET_NOT_ENOUGH_CLEARANCE"u8); break;
            case 12: text = (engine_.sessionModeState & 0x10) != 0 ? [] : Translate("WEAPON_CANT_PLACE_TURRET"u8); break;
            case 13: text = Translate("WEAPON_CANT_EQUIP_WHILE_PRONE"u8); break;
            case 14: text = Translate("WEAPON_CANT_PLANT_EQUIPMENT"u8); break;
            default: return;
        }
        color.W = (float)((cg.time - cg.invalidCmdHintTime) % 600) * 0.0016666667070239782f;
        float half = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale) * 0.5f;
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), text, 0x7fffffff, font, rect.X - RoundHalfWidth(half), rect.Y,
            rect.HorzAlign, rect.VertAlign, fontscale, color, textStyle);
    }

    // The mantle hints' key: the first command's binding, the second's when the first has none.
    byte[] HintKeys(int localClientNum, ReadOnlySpan<byte> command, ReadOnlySpan<byte> fallback)
    {
        byte[] keys = KeyBinding(localClientNum, command, out int count);
        if (count == 0)
            keys = KeyBinding(localClientNum, fallback, out _);
        return Terminated(keys);
    }

    // ===== t6mp 007af5d0: CG_DrawMantleHint(lcn, rect, font, fontscale, textStyle) =====
    // predictedPlayerState.mantleState.flags (ps +0x51c): 0x800 the hatch hint, 0x10 the mantle hint with its icon, 0x80
    // the mount hint. All in white. The two position tweaks retail adds (t6mp 01142434 and 01142430) are zeroed data
    // nothing writes. The server image returns from the mantle hint in zombies when the icon is the default material;
    // the client has no such test.
    internal void CG_DrawMantleHint(int localClientNum, Rect rect, uint font, float fontscale, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007af5d7, "CG_DrawMantleHint: cgArray is NULL");
        uint Flags() => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian((cg.predictedPlayerState.image ??
            throw new HksTrapException(0x007af5dd, "CG_DrawMantleHint: the predicted player state has no image")).AsSpan(MantleFlagsOffset));
        if ((Flags() & 0x890) == 0)
            return;
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        Vector4 white = Vector4.One;
        if ((Flags() & 0x800) != 0)
        {
            byte[] keys = HintKeys(localClientNum, "+gostand"u8, "+moveup"u8);
            byte[] text = ReplaceConversion(Translate("PLATFORM_HATCH_UP"u8), keys);
            float width = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale);
            float height = (float)R_FontHeightScaled(font, fontscale);
            UI_DrawText(localClientNum, p, text, 0x7fffffff, font, rect.X - (rect.W + width) * 0.5f, rect.Y + 0.0f + height * 0.5f,
                rect.HorzAlign, rect.VertAlign, fontscale, white, textStyle);
        }
        if ((Flags() & 0x10) != 0)
        {
            byte[] format = Translate("PLATFORM_MANTLE"u8);
            byte[] keys = HintKeys(localClientNum, "+gostand"u8, "+moveup"u8);
            byte[] text = ReplaceConversion(format, keys);
            float width = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale);
            float height = (float)R_FontHeightScaled(font, fontscale);
            float lift = (Flags() & 0x80) != 0 ? -35.0f : 0.0f;
            float x = rect.X - (rect.W + width) * 0.5f;
            float y = rect.Y + lift + height * 0.5f;
            UI_DrawText(localClientNum, p, text, 0x7fffffff, font, x, y, rect.HorzAlign, rect.VertAlign, fontscale, white, textStyle);
            float h = rect.H;
            if (Dvars.Dvar_GetBool(Dv("r_dualPlayActive"u8) ?? throw new InvalidOperationException("r_dualPlayActive is not registered")))
                h *= 0.5f;
            new LegacyUiDisplayContextDraw(this, p).HandlePic(x + width, y - (h * 0.25f + height), rect.W, h, rect.HorzAlign,
                rect.VertAlign, white, MantleHintMaterial);
        }
        if ((Flags() & 0x80) != 0)
        {
            byte[] keys = HintKeys(localClientNum, "+usereload"u8, "+activate"u8);
            byte[] text = ReplaceConversion(Translate("PLATFORM_MOUNT"u8), keys);
            float width = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale);
            float height = (float)R_FontHeightScaled(font, fontscale);
            UI_DrawText(localClientNum, p, text, 0x7fffffff, font, rect.X - (rect.W + width) * 0.5f, rect.Y + 0.0f + height * 0.5f,
                rect.HorzAlign, rect.VertAlign, fontscale, white, textStyle);
        }
    }

    /// <summary>playerState_s.mantleState.flags: cg +0x485c4 = predictedPlayerState (+0x480a8) + 0x51c.</summary>
    internal const int MantleFlagsOffset = 0x51c;

    // ===== t6mp 0040a5c0: CG_FadeColor(time, startTime, totalMs, fadeMs) =====
    // Null when there is no start time or the total has passed; else white with the alpha falling over the last fadeMs.
    internal static Vector4? CG_FadeColor(int time, int startTime, int totalMs, int fadeMs)
    {
        if (startTime == 0)
            return null;
        int elapsed = time - startTime;
        if (elapsed >= totalMs)
            return null;
        float alpha = 1.0f;
        if (fadeMs > 0)
        {
            int left = totalMs - elapsed;
            if (left < fadeMs)
                alpha = (float)left / (float)fadeMs;
        }
        return new(1.0f, 1.0f, 1.0f, alpha);
    }

    // ===== t6mp 005953a0: CG_DrawCenterString(lcn, rect, font, fontscale, color, textStyle) =====
    internal void CG_DrawCenterString(int localClientNum, Rect rect, uint font, float fontscale, Vector4 color, int textStyle)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x005953a0, "CG_DrawCenterString: cgArray is NULL");
        if (localClientNum != 0)
            throw new HksTrapException(0x005953b7, $"CG_DrawCenterString: local client {localClientNum} (PC has one local client)");
        if (centerPrintTime > cg.time)
        {
            centerPrintTime = 0;
            return;
        }
        if (centerPrintTime == 0)
            return;
        // (int)(cg_centertime * 1000), truncated (_ftol2).
        int total = (int)((double)Dvars.Dvar_GetFloat(Dv("cg_centertime"u8) ??
            throw new InvalidOperationException("cg_centertime is not registered")) * (double)1000.0f);
        if (CG_FadeColor(cg.time, centerPrintTime, total, 100) is not { } fade)
        {
            centerPrintTime = 0;
            centerPrintPriority = 0;
            return;
        }
        color *= fade;
        float half = (float)UI_TextWidthScaled(localClientNum, centerPrintText, 0, font, fontscale) * 0.5f;
        UI_DrawText(localClientNum, ScrPlace_GetView(localClientNum), centerPrintText, 0x7fffffff, font, rect.X - RoundHalfWidth(half),
            rect.Y, rect.HorzAlign, rect.VertAlign, fontscale, color, textStyle);
    }
}
