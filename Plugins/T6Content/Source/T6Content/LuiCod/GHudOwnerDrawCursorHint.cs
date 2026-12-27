using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// Owner draw 72 of the legacy HUD menus (menu "cursorhints"): the cursor hint. CG_OwnerDrawText's case 0x48.
//
//   t6mp 007ad9c0  CG_DrawCursorhint        (server 0045d8f0)
//   t6mp 007ad6a0  CG_UpdateCursorHints     (server 0045d5f0)
//   t6mp 007ad910  CG_GetUseString          (server 0045d820)
//   t6mp 007ad700  CG_GetWeaponUseString    (server 0045d650)
//   t6mp 006eb040  the fade fraction (time, start, total, fade)
//   t6mp 00512f50  SEH_TranslateMessage     (server 006a1590) with SEH_ReplaceDirective 008977f0 and
//   t6mp 008976a0  SEH_GetBindingForDirective
//   t6mp 00550a60  UI_DrawText              (server 006aff40 -> UI_DrawTextPadding 006afd40)
//
// cgMedia.hintMaterials (t6mp 0113f1f0): the client registers no material for the hint icons 0..5 (the six slots
// stay NULL; nothing in t6mp writes them), so every hint but the activate hint (3), the spectator hint (5), the use
// strings (1, 2) and the weapon hint (7, whose slot is the weapon's hud icon) returns without drawing.
// ============================================================================
internal sealed partial class LuiCodHudDraw
{
    /// <summary>A rectDef_s as the owner draws take it.</summary>
    internal readonly record struct Rect(float X, float Y, float W, float H, int HorzAlign, int VertAlign);

    // ===== t6mp 006eb040 =====
    internal static float FadeFraction(int time, int start, int total, int fade)
    {
        int elapsed = time - start;
        if (fade > 0)
        {
            int left = total - elapsed;
            if (left < fade)
                return (float)((double)left / (double)fade);
        }
        return 1.0f;
    }

    // ===== t6mp 007ad6a0: CG_UpdateCursorHints =====
    static void CG_UpdateCursorHints(LuiCodCgame cg)
    {
        if (cg.renderingThirdPersonMode == 1 || (cg.predictedPlayerState.otherFlags & 2) != 0)
            return;
        var (hint, hintString, _, _) = PredictedCursorHint(cg);
        if (hint != 0)
        {
            cg.cursorHintTime = cg.time;
            cg.cursorHintFade = 100;
            cg.cursorHintIcon = hint;
            cg.cursorHintString = hintString;
        }
        if (hint == 2)
            cg.cursorHintFade = 2000;
    }

    // predictedPlayerState.cursorHint (+0x494), cursorHintString (+0x498), cursorHintEntIndex (+0x49c), cursorHintWeapon
    // (+0x4a0, a byte).
    static (int Hint, int HintString, int EntIndex, uint Weapon) PredictedCursorHint(LuiCodCgame cg)
    {
        byte[] image = cg.predictedPlayerState.image ?? throw new HksTrapException(0x007ad6a0,
            "CG_UpdateCursorHints: the predicted player state has no image");
        return (BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x494)), BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x498)),
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x49c)), image[0x4a0]);
    }

    // ===== t6mp 008976a0: SEH_GetBindingForDirective(lcn, directive, result[0x100]) =====
    internal byte[] SEH_GetBindingForDirective(int localClientNum, ReadOnlySpan<byte> directive)
    {
        byte[] result = new byte[0x100];
        int Binding(ReadOnlySpan<byte> command) => LuiCodSeam.UI_GetKeyBindingLocalizedString_t6(localClientNum,
            LuiCStr.Copy(command), result, 0, false, false, false, true, false, true);
        byte[] Filtered()
        {
            LuiCodSeam.UI_FilterStringForButtonAnimation(result, 0x100);
            return Terminated(result);
        }
        if (Binding(directive) != 0)
            return Filtered();
        ParseDirective(directive, out byte[] name, out _);
        if (UI_GetSticksTranslatedString(localClientNum, directive, result))
            return Filtered();
        if (LuiCodSeam.I_stricmp(name, "gocrouch"u8) == 0)
        {
            if (Binding("togglecrouch"u8) != 0 || Binding("+movedown"u8) != 0 || Binding("+stance"u8) != 0)
                return Filtered();
        }
        else if (LuiCodSeam.I_stricmp(name, "primary"u8) == 0)
        {
            bool gamepad = LuiCodSeam.Com_LocalClient_LastInput_Get(localClientNum) == 0;
            LuiCodSeam.I_strncpyz(result, LuiCStr.Copy(gamepad ? "^BBUTTON_SELECTCHOICE^"u8 : "^BBUTTON_MOUSE_LEFT^"u8), 0x100);
            return Filtered();
        }
        LuiCodSeam.Com_sprintf(result, 0x100, "%s(%s)"u8,
            HksPrintfArg.Str(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("KEY_UNBOUND"u8)).Bytes), HksPrintfArg.Str(directive));
        return Terminated(result);
    }

    // The "[{directive}]" replacement loop both SEH_ReplaceDirective (t6mp 008977f0) and the cgame's ReplaceDirective run
    // over a buffer: each directive becomes its text while the string stays within the buffer.
    static void ReplaceDirectives(List<byte> work, int bufferSize, Func<byte[], byte[]> replace)
    {
        int searchFrom = 0;
        while (true)
        {
            int start = IndexOf(work, "[{"u8, searchFrom);
            if (start < 0)
                return;
            int end = IndexOf(work, "}]"u8, start);
            if (end < 0)
                return;
            int directiveLength = end - start - 2;
            if (directiveLength == 0)
                return;
            byte[] replacement = replace(work.GetRange(start + 2, directiveLength).ToArray());
            int total = work.Count - directiveLength - 4 + replacement.Length;
            if (total + 1 > bufferSize)
                return;
            work.RemoveRange(start, directiveLength + 4);
            work.InsertRange(start, replacement);
            searchFrom = start + replacement.Length;
        }
    }

    // ===== t6mp 00512f50: SEH_TranslateMessage(lcn, message, messageType, out, outSize) =====
    // SEH_LocalizeTextMessage (0047a240, errType 0); a result that does not fit leaves the output untouched (empty here:
    // the callers pass a zeroed buffer... retail's is uninitialised stack, which CG_GetUseString then tests).
    byte[] SEH_TranslateMessage(int localClientNum, ReadOnlySpan<byte> message, ReadOnlySpan<byte> messageType, int outSize)
    {
        LuiCStr localized = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(message), messageType, 0);
        if (localized.IsNull)
            throw new HksTrapException(0x00512f64, "SEH_TranslateMessage: SEH_LocalizeTextMessage returned NULL (retail reads it)");
        if (localized.Bytes.Length + 1 > outSize)
            throw new HksTrapException(0x00512f88, "SEH_TranslateMessage: the localized message does not fit (retail leaves the caller's stack buffer as it was)");
        var work = new List<byte>(localized.Bytes.ToArray());
        ReplaceDirectives(work, outSize, directive => SEH_GetBindingForDirective(localClientNum, directive));
        return work.ToArray();
    }

    // The translated "&&1" replacement of a use string (UI_ReplaceConversionString, t6mp 00619530).
    static byte[] ReplaceConversion(ReadOnlySpan<byte> text, ReadOnlySpan<byte> argument) =>
        LuiCodUiExpr.UI_ReplaceConversionString_desc(LuiCStr.Copy(text), LuiCStr.Copy(argument)).Bytes.ToArray();

    byte[] KeyBinding(int localClientNum, ReadOnlySpan<byte> command, out int count)
    {
        byte[] keys = new byte[0x100];
        count = LuiCodSeam.UI_GetKeyBindingLocalizedString_t6(localClientNum, LuiCStr.Copy(command), keys, 0, false, false, false,
            true, false, true);
        return keys;
    }

    static byte[] Translate(ReadOnlySpan<byte> reference) =>
        LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(reference)).Bytes.ToArray();

    // ===== t6mp 007ad910: CG_GetUseString(lcn) =====
    // The hint string configstring (0x188 + cg.cursorHintString) translated; NULL (null here) for an empty result; else
    // its "&&1" replaced by the +activate binding (KEY_UNBOUND translated when nothing is bound).
    byte[]? CG_GetUseString(int localClientNum, LuiCodCgame cg)
    {
        byte[] text = SEH_TranslateMessage(localClientNum, engine_.gameState.Get(0x188 + cg.cursorHintString), "Hint String"u8, 0x400);
        if (text.Length == 0)
            return null;
        byte[] keys = KeyBinding(localClientNum, "+activate"u8, out int count);
        if (count == 0)
            LuiCodSeam.I_strncpyz(keys, LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("KEY_UNBOUND"u8)), 0x100);
        return ReplaceConversion(text, Terminated(keys));
    }

    // cg_weaponsArray[index].translatedDisplayName (CG_RegisterWeapon, server 004c7550): the variant's szDisplayName
    // through SEH_StringEd_GetString, the reference itself when it has no translation.
    byte[]? WeaponDisplayName(uint weapon)
    {
        var memory = engine_.Assets!.Database.Memory;
        uint reference = memory.U32(engine_.Weapons.BG_GetWeaponVariantDef(weapon) + L.WeaponVariantDef.szDisplayName);
        if (reference == 0)
            return null;
        byte[] text = Encoding.Latin1.GetBytes(memory.CString(reference));
        LuiCStr translated = LuiCodSeam.LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.Copy(text));
        return translated.IsNull ? text : translated.Bytes.ToArray();
    }

    // BG_PlayerWeaponCountPrimaryTypes (server 0086eb50): the held weapons of inventory type primary that are not
    // carried killstreak weapons.
    int PlayerWeaponCountPrimaryTypes(LuiCodPlayerState ps)
    {
        var memory = engine_.Assets!.Database.Memory;
        int count = 0;
        foreach (uint held in ps.heldWeapons)
        {
            if ((held & 0xff) == 0)
                continue;
            uint def = engine_.Weapons.BG_GetWeaponDef(held);
            if (memory.I32(def + L.WeaponDef.inventoryType) == 0 && memory.U8(def + L.WeaponDef.bIsCarriedKillstreakWeapon) == 0)
                ++count;
        }
        return count;
    }

    // ===== t6mp 007ad700: CG_GetWeaponUseString(lcn, &secondaryString, fullWeaponName[0x400]) =====
    byte[] CG_GetWeaponUseString(int localClientNum, LuiCodCgame cg, out byte[]? secondaryString)
    {
        var memory = engine_.Assets!.Database.Memory;
        int entity = PredictedCursorHint(cg).EntIndex;
        // cg_entitiesArray[cursorHintEntIndex].nextState.weapon: retail reads the centity whether or not it is in the
        // snapshot, so an entity that left it still answers with the weapon it last carried (0 for a centity never used).
        uint weapon = (engine_.CgameEntityRetainedWeapon ?? throw new HksTrapException(0x007ad700,
            "CG_GetWeaponUseString: the cgame entity states are not available"))(entity);
        uint def = engine_.Weapons.BG_GetWeaponDef(weapon);
        byte[] format, keys;
        secondaryString = null;
        if (memory.I32(def + L.WeaponDef.inventoryType) == 0)
        {
            keys = KeyBinding(localClientNum, "+activate"u8, out _);
            format = Translate(PlayerWeaponCountPrimaryTypes(cg.predictedPlayerState) >= 2 ? "PLATFORM_SWAPWEAPONS"u8 : "PLATFORM_PICKUPNEWWEAPON"u8);
            byte[]? display = WeaponDisplayName(weapon);
            if (display is { Length: > 0 })
            {
                // The weapon's name followed by each attachment's (cg_attachmentsArray[attachmentType].translatedDisplayName:
                // the attachment's szDisplayName through SEH_StringEd_GetString), kept under 0x3ff bytes.
                var full = new List<byte>();
                foreach (byte c in display)
                {
                    if (full.Count >= 0x3ff) break;
                    full.Add(c);
                }
                foreach (uint attachment in engine_.Weapons.BG_GetWeaponAttachments_desc(weapon))
                {
                    if (attachment == 0)
                        break;
                    if (memory.I32(attachment + L.WeaponAttachment.attachmentType) == 0)
                        continue;                       // cg_attachmentsArray[0] is ""
                    uint reference = memory.U32(attachment + L.WeaponAttachment.szDisplayName);
                    if (reference == 0)
                        continue;
                    LuiCStr translated = LuiCodSeam.LUI_CoD_T0Seam_SEH_StringEdGetString(
                        LuiCStr.Copy(Encoding.Latin1.GetBytes(memory.CString(reference))));
                    if (translated.IsNull || translated.Bytes.Length == 0)
                        continue;
                    if (full.Count < 0x400) full.Add((byte)' ');
                    foreach (byte c in translated.Bytes)
                    {
                        if (full.Count >= 0x3ff) break;
                        full.Add(c);
                    }
                }
                secondaryString = full.ToArray();
            }
        }
        else if (memory.I32(def + L.WeaponDef.offhandClass) == 1)       // OFFHAND_CLASS_FRAG_GRENADE
        {
            format = Translate("PLATFORM_THROWBACKGRENADE"u8);
            keys = KeyBinding(localClientNum, "+frag"u8, out _);
        }
        else
        {
            format = Translate("PLATFORM_PICKUPNEWWEAPON"u8);
            keys = KeyBinding(localClientNum, "+activate"u8, out _);
            secondaryString = WeaponDisplayName(weapon);
        }
        return ReplaceConversion(format, Terminated(keys));
    }

    // ===== t6mp 00550a60: UI_DrawText(scrPlace, text, maxChars, font, x, y, horzAlign, vertAlign, scale, color, style) =====
    // UI_DrawTextPadding (server 006afd40) with padding 0: the text's directives replaced (the cgame's ReplaceDirective,
    // t6mp GetHudelemDirective), the button animation filter, the scale (scale * 48 / pixelHeight on both axes) and
    // the position through ScrPlace_ApplyRect, the position rounded to a pixel, then the text command with width 1.
    internal void UI_DrawText(int localClientNum, LuiCodScreenPlacement p, ReadOnlySpan<byte> text, int maxChars, uint font, float x,
        float y, int horzAlign, int vertAlign, float scale, Vector4 color, int style)
    {
        var work = new List<byte>(text.Length > 0x3ff ? text[..0x3ff].ToArray() : text.ToArray());
        ReplaceDirectives(work, 0x400, directive => GetHudelemDirective(localClientNum, directive));
        byte[] buffer = new byte[0x400];
        work.CopyTo(buffer);
        LuiCodSeam.UI_FilterStringForButtonAnimation(buffer, 0x400);
        float xScale = FontPixelScale(font, scale), yScale = xScale;
        LegacyUiDisplayContext.ScrPlace_ApplyRect(p, ref x, ref y, ref xScale, ref yScale, horzAlign, vertAlign);
        x = MathF.Floor(x + 0.5f);
        y = MathF.Floor(y + 0.5f);
        R_AddCmdDrawTextWithEffects(Terminated(buffer), maxChars, font, x, y, 1.0f, xScale, yScale, 0.0f, color, style, default, 0, 0, 0, 0);
    }

    // ===== t6mp 007ad9c0: CG_DrawCursorhint(lcn, rect, font, fontscale, color, textStyle) =====
    internal void CG_DrawCursorhint(int localClientNum, Rect rect, uint font, float fontscale, Vector4 color, int textStyle)
    {
        int cursorHints = Dvars.Dvar_GetInt(Dv("cg_cursorHints"u8) ?? throw new InvalidOperationException("cg_cursorHints is not registered"));
        if (cursorHints == 0)
            return;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007ad9f9, "CG_DrawCursorhint: cgArray is NULL");
        CG_UpdateCursorHints(cg);
        // 0048c430: hardcore (cg +0x68958 bit 9) shows the activate hint only.
        if ((cg.serverVisibilityBits & 0x200) != 0 && cg.cursorHintIcon != 3)
            return;
        color.W = FadeFraction(cg.time, cg.cursorHintTime, cg.cursorHintFade, 100) * color.W;
        if (color.W == 0.0f)
        {
            cg.cursorHintIcon = 0;
            return;
        }
        LuiCodScreenPlacement p = ScrPlace_GetView(localClientNum);
        float widthScale = 1.0f, xOffset = 0.0f, heightScale = 1.0f, grow, half;
        byte[]? secondary = null;
        bool useStringForWeapon = false;
        if (cursorHints == 3)
        {
            color.W = (MathF.Sin((float)cg.time * 0.0066666668f) + 1.0f) * 0.5f * color.W;
            grow = 0.0f; half = 0.0f;
        }
        else if (cursorHints < 3)
        {
            if (cursorHints == 2)
                grow = (float)(cg.cursorHintTime % 1000) * 0.01f;
            else
                grow = (MathF.Sin((float)cg.time * 0.0066666668f) + 1.0f) * 0.5f * 10.0f;
            half = grow * 0.5f;
        }
        else
        {
            grow = 0.0f; half = 0.0f;
        }
        int icon = cg.cursorHintIcon;
        byte[]? text = null;
        uint material = 0;
        if (icon is 1 or 2)
        {
            if (cg.cursorHintString < 0)
                return;
            text = CG_GetUseString(localClientNum, cg);
            if (text is null || text.Length == 0)
                return;
            DrawCentered(text);
            return;
        }
        if (icon == 5)
        {
            text = Translate("CGAME_SPECTATOR"u8);
            if (text.Length == 0)
                return;
            DrawCentered(text);
            return;
        }
        if ((cg.nextSnap!.ps.otherFlags & 0x18) != 0)
            return;
        var memory = engine_.Assets!.Database.Memory;
        uint weapon = 0, weaponDef = 0;
        if (icon == 7)
        {
            var (_, _, entity, hintWeapon) = PredictedCursorHint(cg);
            // The entity's weapon while it is in the snapshot, else the playerState's cursorHintWeapon index.
            weapon = (engine_.CgameEntityNextWeapon ?? throw new HksTrapException(0x007adbd5,
                "CG_DrawCursorhint: the cgame entity states are not available"))(entity) ?? hintWeapon;
            weaponDef = engine_.Weapons.BG_GetWeaponDef(weapon);
            // cgMedia.hintMaterials[6 + index]: the weapon's hud icon, else hintMaterials[3] (NULL).
            material = memory.U32(weaponDef + L.WeaponDef.hudIcon);
            if (material == 0)
                return;
            int ratio = memory.I32(weaponDef + L.WeaponDef.hudIconRatio);
            if (ratio != 0)
            {
                widthScale = 2.0f;
                xOffset = rect.W * -0.5f;
                heightScale = ratio == 1 ? 1.0f : 0.5f;
            }
            if (cg.cursorHintString < 0)
            {
                if (memory.I32(weaponDef + L.WeaponDef.weapClass) == 7)         // WEAPCLASS_TURRET
                    secondary = WeaponDisplayName(weapon);
                else
                    text = CG_GetWeaponUseString(localClientNum, cg, out secondary);
            }
            else
            {
                text = CG_GetUseString(localClientNum, cg);
                useStringForWeapon = true;
            }
        }
        else
        {
            // cgMedia.hintMaterials[icon] is NULL for every icon: only the activate hint goes on.
            if (icon != 3)
                return;
            if (cg.cursorHintString >= 0)
                text = CG_GetUseString(localClientNum, cg);
        }
        if (material != 0 && (Lui.Lui.LUI_Material_GameFlags(material) & 0x1000) != 0)
        {
            color.X = color.W * color.X;
            color.Y = color.W * color.Y;
            color.Z = color.W * color.Z;
        }
        if (cg.cursorHintIcon == 3)
        {
            if (text is null || (text.Length != 0 && text[0] == (byte)'0'))
                text = "MISSING_ACTIVATE_TRIGGER_TEXT"u8.ToArray();
            float width = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale);
            float height = (float)R_FontHeightScaled(font, fontscale);
            UI_DrawText(localClientNum, p, text, 0x7fffffff, font, (rect.W + grow + width) * -0.5f - rect.X, height * 0.5f + rect.Y,
                rect.HorzAlign, rect.VertAlign, fontscale, color, textStyle);
            return;
        }
        var view = new LegacyUiDisplayContextDraw(this, p);
        if (text is null || text.Length == 0)
        {
            view.HandlePic(rect.X - (rect.W + half + xOffset) * 0.5f, rect.Y - half * heightScale, rect.W * widthScale + grow,
                rect.H * heightScale + grow, rect.HorzAlign, rect.VertAlign, color, material);
            return;
        }
        float textWidth = (float)UI_TextWidthScaled(localClientNum, text, 0, font, fontscale);
        float textHeight = (float)R_FontHeightScaled(font, fontscale);
        float picX, picY, picW, picH;
        bool cod1Style = secondary is not null && Dvars.Dvar_GetBool(Dv("cg_weaponHintsCoD1Style"u8) ??
            throw new InvalidOperationException("cg_weaponHintsCoD1Style is not registered"));
        if (!cod1Style)
        {
            bool centre = Dvars.Dvar_GetBool(Dv("tu12_zm_force_center_cg_cursorhint"u8) ??
                throw new InvalidOperationException("tu12_zm_force_center_cg_cursorhint is not registered"));
            float textX = centre ? textWidth : rect.W * widthScale + grow + textWidth * 0.5f;
            textX *= -0.5f;
            float top = rect.Y - rect.H * 0.5f * heightScale;
            UI_DrawText(localClientNum, p, text, 0x7fffffff, font, textX, textHeight * 0.5f + rect.Y, rect.HorzAlign, rect.VertAlign,
                fontscale, color, textStyle);
            picW = rect.W * widthScale + grow;
            picH = rect.H * heightScale + grow;
            if (useStringForWeapon)
            {
                picY = textHeight * 2.0f + top;
                picX = picW * -0.5f;
            }
            else
            {
                picY = top;
                picX = textX + textWidth;
            }
        }
        else
        {
            float secondaryWidth = (float)UI_TextWidthScaled(localClientNum, secondary!, 0, font, fontscale);
            float top = rect.Y - rect.H * 0.5f * heightScale;
            float textY = textHeight * 0.5f;
            float textX = (secondaryWidth + textWidth) * -0.5f;
            UI_DrawText(localClientNum, p, text, 0x7fffffff, font, textX, rect.Y + textY, rect.HorzAlign, rect.VertAlign, fontscale,
                color, textStyle);
            byte[] spaced = [(byte)' ', .. secondary!];
            UI_DrawText(localClientNum, p, spaced, 0x7fffffff, font, textX + textWidth, textY + rect.Y, rect.HorzAlign, rect.VertAlign,
                fontscale, color, textStyle);
            picW = rect.W * widthScale + grow;
            picX = picW * -0.5f;
            if (weaponDef != 0 && (engine_.HudWeaponQueries ?? throw new HksTrapException(0x006625b0,
                    "CG_DrawCursorhint: BG_IsDualWield needs the HUD weapon queries")).IsDualWield(weapon))
            {
                // A dual-wield weapon shows its icon twice, the second mirrored.
                float y = textHeight * 2.0f + top, halfWidth = picW * 0.5f;
                view.HandlePic(picX - halfWidth, y, picW, rect.H * heightScale + grow, rect.HorzAlign, rect.VertAlign, color, material);
                view.HandlePic(halfWidth + picX, y, -picW, rect.H * heightScale + grow, rect.HorzAlign, rect.VertAlign, color, material);
                return;
            }
            picY = textHeight * 2.0f + top;
            picH = rect.H * heightScale + grow;
        }
        view.HandlePic(picX, picY, picW, picH, rect.HorzAlign, rect.VertAlign, color, material);

        // The use string / spectator text alone: centred on the alignment, half a line below the rect's top.
        void DrawCentered(byte[] line)
        {
            float width = (float)UI_TextWidthScaled(localClientNum, line, 0, font, fontscale);
            float height = (float)R_FontHeightScaled(font, fontscale);
            UI_DrawText(localClientNum, p, line, 0x7fffffff, font, (width + grow) * -0.5f, height * 0.5f + rect.Y, rect.HorzAlign,
                rect.VertAlign, fontscale, color, textStyle);
        }
    }

    // UI_DrawHandlePic (server 006a3cd0) over a placement.
    readonly struct LegacyUiDisplayContextDraw(LuiCodHudDraw draw, LuiCodScreenPlacement p)
    {
        internal void HandlePic(float x, float y, float w, float h, int horzAlign, int vertAlign, Vector4 color, uint material)
        {
            float s1 = 0.0f, s2 = 1.0f, t1 = 0.0f, t2 = 1.0f;
            if (!(0.0f <= w)) { w = -w; s1 = 1.0f; s2 = 0.0f; }
            if (!(0.0f <= h)) { h = -h; t1 = 1.0f; t2 = 0.0f; }
            if (color.W == 0.0f)
                return;
            LegacyUiDisplayContext.ScrPlace_ApplyRect(p, ref x, ref y, ref w, ref h, horzAlign, vertAlign);
            draw.R_AddCmdDrawStretchPic(x, y, w, h, s1, t1, s2, t2, color, material);
        }
    }
}

internal sealed partial class LuiCodCgame
{
    /// <summary>cg.cursorHintIcon (+0x695f8), cursorHintTime (+0x695fc), cursorHintFade (+0x69600), cursorHintString
    /// (+0x69604): CG_UpdateCursorHints.</summary>
    public int cursorHintIcon, cursorHintTime, cursorHintFade, cursorHintString;

    /// <summary>cg.renderingThirdPerson (+0x480a0): TP_OFF 0, TP_FOR_MODEL 1 (the view owner publishes it).</summary>
    public int renderingThirdPersonMode;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>cg_entitiesArray[n].nextState.weapon of an entity the newest snapshot holds, else null (the cgame entity
    /// states are the game's).</summary>
    public Func<int, uint?>? CgameEntityNextWeapon;

    /// <summary>cg_entitiesArray[n].nextState.weapon as the centity retains it: the weapon of the last state received for
    /// the entity number, also after the entity left the snapshot; 0 for a centity never used.</summary>
    public Func<int, uint>? CgameEntityRetainedWeapon;
}
